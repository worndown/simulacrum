using Microsoft.EntityFrameworkCore;

namespace Simulacrum.AI.Storage.Sqlite.Internal;

/// <summary>
/// Minimal <see cref="IDbContextFactory{TContext}"/> that creates contexts from fixed options. Used by the
/// non-DI <see cref="SqliteConversationStoreFactory"/>; DI callers get a pooled factory instead.
/// </summary>
internal sealed class OptionsDbContextFactory : IDbContextFactory<ConversationDbContext>
{
    private readonly DbContextOptions<ConversationDbContext> options;

    /// <summary>
    /// Creates a factory that uses the supplied options for every new context.
    /// </summary>
    public OptionsDbContextFactory(DbContextOptions<ConversationDbContext> options) => this.options = options;

    /// <summary>
    /// Creates a new context over the factory's fixed database options.
    /// </summary>
    public ConversationDbContext CreateDbContext() => new(this.options);
}
