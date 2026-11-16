using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class FreshSchemaTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task Initialization_AppliesOneMigrationAndSeedsExactlyOneRoot()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        await store.CreateFolderAsync("/");
        await store.CreateFolderAsync("/");
        var options = new DbContextOptionsBuilder<ConversationDbContext>().UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString()).Options;
        await using ConversationDbContext db = new(options);

        Assert.IsFalse(db.Database.HasPendingModelChanges());
        Assert.HasCount(1, db.Database.GetMigrations().ToArray());
        Assert.HasCount(1, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.HasCount(0, (await db.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.AreEqual(1, await db.Folders.CountAsync());
        Assert.AreEqual("/", (await db.Folders.SingleAsync()).Path);
        Assert.IsNull((await db.Folders.SingleAsync()).ParentPath);

        string[] indexes = (await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'index'").ToListAsync()).ToArray();
        CollectionAssert.IsSubsetOf(new[] { "IX_Folders_ParentPath", "IX_Conversations_Path_UpdatedAt", "IX_UsageRecords_Publisher" }, indexes);
        Assert.HasCount(5, await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'trigger' AND name LIKE '%_fts'").ToListAsync());

        Guid id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO UsageRecords (Id, ConversationId, TurnId, Provider, ModelId, ModelName, Timestamp, InputTokens) VALUES ({id}, {Guid.NewGuid()}, {Guid.NewGuid()}, {"Azure"}, {"deployment"}, {"Model"}, {"2026-01-01T00:00:00.0000000+00:00"}, {12})");
        UsageRecord usage = (await store.GetUsageAsync(new() { Publisher = "unknown" })).Single();
        Assert.AreEqual(id, usage.Id);
        Assert.AreEqual(12, usage.InputTokens);
        await store.RecordUsageAsync(new() { Provider = "Azure", Publisher = "openai", ModelId = "new-deployment" });
        Assert.AreEqual("openai", (await store.GetUsageAsync(new() { Publisher = "openai" })).Single().Publisher);

        Guid conversationId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Conversations (Id, CreatedAt, UpdatedAt, IsFavorite, IsArchived) VALUES ({conversationId}, {"2026-01-01T00:00:00.0000000+00:00"}, {"2026-01-01T00:00:00.0000000+00:00"}, {false}, {false})");
        Assert.AreEqual("/", (await store.GetConversationMetadataAsync(conversationId))!.Path);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task Schema_EnforcesFolderReferencesAndRootParentRule()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        await store.CreateFolderAsync("/a/child");
        await store.CreateAsync(this.NewConversation(path: "/a/child"));
        var options = new DbContextOptionsBuilder<ConversationDbContext>().UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString()).Options;
        await using ConversationDbContext db = new(options);

        foreach (string sql in new[]
        {
            "INSERT INTO Folders (Path, ParentPath) VALUES ('/orphan', '/missing')",
            "INSERT INTO Folders (Path, ParentPath) VALUES ('/other-root', NULL)",
            "UPDATE Folders SET ParentPath = '/a' WHERE Path = '/'",
            "DELETE FROM Folders WHERE Path = '/a'",
            "DELETE FROM Folders WHERE Path = '/a/child'",
            "UPDATE Conversations SET Path = '/missing'",
        })
        {
            await Assert.ThrowsExactlyAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));
        }

        await AssertForeignKeysAsync(path);
    }
}
