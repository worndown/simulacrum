using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// Design-time factory used by the EF Core tooling (<c>dotnet ef migrations</c>) to instantiate the
/// context. Never used at runtime; references only the (dev-time only) Design package.
/// </summary>
internal sealed class DesignTimeConversationDbContextFactory : IDesignTimeDbContextFactory<ConversationDbContext>
{
    /// <summary>
    /// Creates a context targeting the design-time SQLite database for EF Core migration tooling.
    /// </summary>
    public ConversationDbContext CreateDbContext(string[] args)
    {
        DbContextOptions<ConversationDbContext> options = new DbContextOptionsBuilder<ConversationDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;

        return new ConversationDbContext(options);
    }
}
