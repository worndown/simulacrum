using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite;
using Simulacrum.AI.Storage.Sqlite.Internal;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registration entry point for SQLite-backed conversation persistence.
/// </summary>
public static class SqliteConversationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the SQLite <see cref="IConversationStore"/> over the database at
    /// <paramref name="databasePath"/> and wires up the conversation service via <c>AddConversations()</c>.
    /// The schema is migrated on first use.
    /// </summary>
    public static IServiceCollection AddSqliteConversations(this IServiceCollection services, string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        return services.AddSqliteConversations(options => options.DatabasePath = databasePath);
    }

    /// <summary>
    /// Registers the SQLite <see cref="IConversationStore"/> configured by <paramref name="configure"/> and
    /// wires up the conversation service via <c>AddConversations()</c>. The schema is migrated on first use.
    /// </summary>
    public static IServiceCollection AddSqliteConversations(
        this IServiceCollection services,
        Action<SqliteConversationStoreOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        SqliteConversationStoreOptions options = new();
        configure(options);
        string connectionString = SqliteConnectionStringHelper.Build(options);

        // Pooled factory: the store creates a short-lived context per operation, which is safe both
        // per-request and from background scopes (e.g. auto-naming resolves the store in a fresh scope).
        services.AddPooledDbContextFactory<ConversationDbContext>(builder => builder.UseSqlite(connectionString));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SqliteConversationStore>(sp => new SqliteConversationStore(
            sp.GetRequiredService<IDbContextFactory<ConversationDbContext>>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IConversationStore>(sp => sp.GetRequiredService<SqliteConversationStore>());
        services.TryAddSingleton<IToolExecutionJournalStore>(sp => sp.GetRequiredService<SqliteConversationStore>());
        services.TryAddSingleton<IJournaledConversationCommitStore>(sp => sp.GetRequiredService<SqliteConversationStore>());
        services.TryAddSingleton<IJournalOrphanMaintenanceStore>(sp => sp.GetRequiredService<SqliteConversationStore>());
        services.TryAddSingleton<ToolExecutionJournal>(sp => sp.GetRequiredService<SqliteConversationStore>().Journal);

        // Registers ConversationService/IConversationService, TimeProvider, and the default context builder.
        services.AddConversations();

        return services;
    }
}
