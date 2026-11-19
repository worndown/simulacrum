using System.Data.Common;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite;
using Simulacrum.AI.Storage.Sqlite.Entities;
using Simulacrum.AI.Storage.Sqlite.Internal;
using Simulacrum.AI.Storage.Sqlite.Tests;

if (args[0] == "inspect")
{
    Console.WriteLine(JsonSerializer.Serialize(await InspectAsync(args[1])));
    return;
}

string databasePath = args[1];
CrashBoundary boundary = Enum.Parse<CrashBoundary>(args[2]);
bool append = bool.Parse(args[4]);
await using NamedPipeClientStream pipe = new(".", args[3], PipeDirection.InOut, PipeOptions.Asynchronous);
using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(45));
await pipe.ConnectAsync(deadline.Token);
using StreamReader reader = new(pipe, Encoding.UTF8, leaveOpen: true);
using StreamWriter writer = new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
async Task Gate()
{
    await writer.WriteLineAsync(boundary.ToString());
    if (await reader.ReadLineAsync(deadline.Token) != "release") throw new IOException("Supervisor disconnected.");
}

TimeProvider time = new OldTimeProvider();
CrashSaveGate interceptor = new(boundary, Gate);
DbContextOptions<ConversationDbContext> dbOptions = new DbContextOptionsBuilder<ConversationDbContext>()
    .UseSqlite(new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString())
    .AddInterceptors(interceptor).Options;
using SqliteConversationStore store = new(new OptionsDbContextFactory(dbOptions), time);
await store.InitializeAsync(deadline.Token);
JournalConversationFaultStore fault = new(store);
if (boundary == CrashBoundary.AfterCheckpointCommit) fault.Ledger.AfterCheckpoint = Gate;
if (boundary == CrashBoundary.BeforeOutcomeCommit) fault.Ledger.BeforeOutcome = Gate;
if (boundary == CrashBoundary.AfterOutcomeCommit) fault.Ledger.AfterOutcome = Gate;
if (boundary == CrashBoundary.AfterAtomicCommit) fault.AfterAtomicCommit = Gate;
ServiceCollection services = new();
services.AddLogging();
services.AddSingleton(time);
services.AddSingleton<IConversationStore>(fault);
services.AddSingleton(new ToolExecutionJournalOptions { Enabled = true, OwnerId = "old-live-child-owner" });
services.AddConversations();
await using ServiceProvider provider = services.BuildServiceProvider();
IConversationService conversations = provider.GetRequiredService<IConversationService>();
using CrashClient client = new(boundary == CrashBoundary.DuringStream ? Gate : null);
Guid? conversationId = append ? await conversations.CreateConversationAsync(null, null, path: "/crash/existing", cancellationToken: deadline.Token) : null;
ChatOptions options = new() { Tools = [new JournalConversationFunction(async _ =>
{
    // This file is separate from SQLite and is flushed before announcing the effect boundary.
    using (FileStream log = new(databasePath + ".effects", FileMode.Append, FileAccess.Write, FileShare.Read))
    {
        log.Write(Encoding.UTF8.GetBytes("effect\n"));
        log.Flush(flushToDisk: true);
    }
    if (boundary == CrashBoundary.AfterExternalEffect) await Gate();
    return "durable-result";
})] };
interceptor.Armed = true;
if (boundary == CrashBoundary.DuringStream)
{
    await using IConversationTurn turn = await conversations.BeginTurnAsync(new(conversationId,
        new ChatMessage(ChatRole.User, "journalcrashneedle"), options, "/crash/new"), client, deadline.Token);
    await turn.GenerateResponseAsync(cancellationToken: deadline.Token);
    await turn.InvokeToolAsync(turn.PendingToolCalls.Single(), cancellationToken: deadline.Token);
    await foreach (ChatResponseUpdate _ in turn.GenerateStreamingResponseAsync(cancellationToken: deadline.Token)) { }
    await turn.CommitAsync(deadline.Token);
}
else if (conversationId is { } id)
    await conversations.CompleteAsync(id, client, new(ChatRole.User, "journalcrashneedle"), options, deadline.Token);
else
    await conversations.CreateConversationAsync(client, new(ChatRole.User, "journalcrashneedle"), options, "/crash/new", deadline.Token);
await writer.WriteLineAsync("completed");

static async Task<CrashInspection> InspectAsync(string path)
{
    using SqliteConversationStore store = await SqliteConversationStoreFactory.CreateAsync(path);
    // Query twice in the supervisor, each in an independently started process.
    ExecutionReviewRecord review = (await store.Journal.QueryReviewsAsync(new())).Records
        .Concat((await store.Journal.QueryReviewsAsync(new(Status: ExecutionTurnStatus.Completed))).Records).Single();
    await using ConversationDbContext db = new(new DbContextOptionsBuilder<ConversationDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString()).Options);
    string[] tables = ["Folders", "Conversations", "Messages", "ContentParts", "ConversationFts", "UsageRecords", "ExecutionTurns", "ToolExecutions"];
    Dictionary<string, string> rows = [];
    foreach (string table in tables)
    {
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        await db.Database.OpenConnectionAsync();
        command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
        await using DbDataReader records = await command.ExecuteReaderAsync();
        List<object[]> values = [];
        while (await records.ReadAsync())
        {
            object[] row = new object[records.FieldCount];
            records.GetValues(row);
            values.Add(row);
        }
        rows[table] = JsonSerializer.Serialize(values);
    }
    return new(review.TurnId, review.ConversationId, review.OwnerId, review.Status.ToString(), review.ExecutionVersion,
        review.Attempts.Select(a => a.Observation.ToString()).ToArray(), review.Attempts.Select(a => a.Advisory).ToArray(),
        review.Attempts.Select(a => a.ResultCaptured ? ((JsonElement?)a.Result)?.GetString() : null).ToArray(),
        review.Snapshots.Select(s => string.Join("\n", s.Messages.Select(m => m.Text))).ToArray(),
        review.Snapshots.Select(s => s.PartialUpdates.Count).ToArray(), review.Snapshots.Select(s => s.StreamCompleted).ToArray(),
        await db.Folders.CountAsync(), await db.Conversations.CountAsync(), await db.Messages.CountAsync(),
        (await store.SearchAsync("journalcrashneedle", new())).Count, (await store.SearchRawAsync("journalcrashneedle", new())).Count,
        (await store.GetUsageAsync(new())).Count, File.Exists(path + ".effects") ? await File.ReadAllLinesAsync(path + ".effects") : [],
        JsonSerializer.Serialize(rows));
}

sealed class OldTimeProvider : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
}

sealed class CrashSaveGate(CrashBoundary boundary, Func<Task> gate) : SaveChangesInterceptor
{
    public bool Armed { get; set; }
    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (!this.Armed) return result;
        bool matches = boundary switch
        {
            CrashBoundary.BeforeCheckpointCommit => eventData.Context!.ChangeTracker.Entries<ToolExecutionEntity>().Any(),
            CrashBoundary.BeforeAtomicCommit => eventData.Context!.ChangeTracker.Entries<MessageEntity>().Any(),
            _ => false,
        };
        if (matches)
        {
            if (result == 0 || eventData.Context!.Database.CurrentTransaction is null)
                throw new InvalidOperationException("The crash gate requires actual writes inside the uncommitted transaction.");
            this.Armed = false;
            await gate();
        }
        return result;
    }
}

sealed class CrashClient(Func<Task>? streamGate) : IChatClient
{
    private int requests;
    public ChatClientMetadata Metadata { get; } = new("crash-fake");
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ChatMessage response = this.requests++ == 0
            ? new(ChatRole.Assistant, [new FunctionCallContent("same-provider-id", "echo")])
            : new(ChatRole.Assistant, "final");
        return Task.FromResult(new ChatResponse(response));
    }
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new(ChatRole.Assistant, "lostafterboundaryneedle");
        yield return new() { Role = ChatRole.Assistant, Contents = [new FunctionCallContent("same-provider-id", "echo")] };
        await streamGate!();
        cancellationToken.ThrowIfCancellationRequested();
    }
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}
