using Microsoft.EntityFrameworkCore;
using Simulacrum.AI.Storage.Sqlite.Internal;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// Constructs a ready-to-use <see cref="SqliteConversationStore"/> without dependency injection. Use this
/// when wiring the store manually; DI consumers should prefer <c>AddSqliteConversations</c>.
/// </summary>
public static class SqliteConversationStoreFactory
{
    /// <summary>
    /// Creates and initializes (migrates) a store over the database file at <paramref name="databasePath"/>.
    /// </summary>
    public static async Task<SqliteConversationStore> CreateAsync(
        string databasePath,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DbContextOptions<ConversationDbContext> options = new DbContextOptionsBuilder<ConversationDbContext>()
            .UseSqlite(SqliteConnectionStringHelper.BuildFromPath(databasePath))
            .Options;

        OptionsDbContextFactory contextFactory = new(options);
        SqliteConversationStore store = new(contextFactory, timeProvider ?? TimeProvider.System);
        await store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        return store;
    }
}
