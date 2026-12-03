using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Simulacrum.AI.Storage.Sqlite.Internal;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

internal static class StoreTransactionTestSupport
{
    public static async Task<SqliteConversationStore> CreateAsync(string path, TimeProvider time, params IInterceptor[] interceptors)
    {
        DbContextOptions<ConversationDbContext> options = new DbContextOptionsBuilder<ConversationDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString())
            .AddInterceptors(interceptors).Options;
        SqliteConversationStore store = new(new OptionsDbContextFactory(options), time);
        await store.InitializeAsync();
        return store;
    }

    // Hold the first writer after it acquired its transaction, start a second writer on a
    // separate connection, then release the first. Both operations overlap, and their mutable
    // reads/writes must serialize under SQLite's write lock. No sleeps or timing guesses.
    public static async Task<(Exception? First, Exception? Second)> RunOverlappingAsync(
        WriteGate firstGate, ConnectionSignal secondConnection, Func<Task> first, Func<Task> second,
        Func<Task>? observeWhileHeld = null)
    {
        firstGate.Arm();
        Task<Exception?> firstTask = Task.Run(() => CaptureAsync(first));
        Task<Exception?>? secondTask = null;
        try
        {
            await firstGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (observeWhileHeld is not null)
            {
                await observeWhileHeld();
            }

            secondConnection.Armed = true;
            secondTask = Task.Run(() => CaptureAsync(second));
            await secondConnection.Opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(firstTask.IsCompleted, "The first writer must still hold its transaction.");
        }
        finally
        {
            firstGate.Release.TrySetResult();

            // Drain writers even if an observation or coordination assertion failed.
            await firstTask.WaitAsync(TimeSpan.FromSeconds(10));
            if (secondTask is not null)
            {
                await secondTask.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        Exception? firstError = await firstTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsNotNull(secondTask);
        return (firstError, await secondTask.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}

internal sealed class WriteGate(Func<DbCommand, bool>? match = null) : DbCommandInterceptor
{
    private int armed;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Arm() => Interlocked.Exchange(ref this.armed, 1);

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await this.PauseAsync(command, cancellationToken);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await this.PauseAsync(command, cancellationToken);
        return result;
    }

    private async Task PauseAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (command.Transaction is not null && (match?.Invoke(command) ?? true) && Interlocked.Exchange(ref this.armed, 0) == 1)
        {
            this.Entered.TrySetResult();
            await this.Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
    }
}

internal sealed class ConnectionSignal : DbConnectionInterceptor
{
    public bool Armed { get; set; }
    public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (this.Armed)
        {
            this.Opened.TrySetResult();
        }

        return Task.CompletedTask;
    }
}