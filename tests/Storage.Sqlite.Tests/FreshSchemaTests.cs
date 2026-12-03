using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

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
        DbContextOptions<ConversationDbContext> options = new DbContextOptionsBuilder<ConversationDbContext>().UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString()).Options;
        await using ConversationDbContext db = new(options);

        Assert.IsFalse(db.Database.HasPendingModelChanges());
        Assert.HasCount(2, db.Database.GetMigrations().ToArray());
        Assert.HasCount(2, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.HasCount(0, (await db.Database.GetPendingMigrationsAsync()).ToArray());
        Assert.AreEqual(1, await db.Folders.CountAsync());
        Assert.AreEqual("/", (await db.Folders.SingleAsync()).Path);
        Assert.IsNull((await db.Folders.SingleAsync()).ParentPath);

        string[] indexes = (await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'index'").ToListAsync()).ToArray();
        CollectionAssert.IsSubsetOf(new[] { "IX_Folders_ParentPath", "IX_Conversations_Path_UpdatedAt", "IX_UsageRecords_Publisher" }, indexes);
        Assert.HasCount(5, await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'trigger' AND name LIKE '%_fts'").ToListAsync());

        Guid id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO UsageRecords (Id, ConversationId, TurnId, Provider, ModelId, ModelName, Timestamp, InputTokens) VALUES ({id}, {Guid.NewGuid()}, {Guid.NewGuid()}, {"Azure"}, {"deployment"}, {"Model"}, {"2026-01-01T00:00:00.0000000+00:00"}, {12})");
        UsageRecord usage = (await store.GetUsageAsync(new UsageQuery { Publisher = "Unknown" })).Single();
        Assert.AreEqual(id, usage.Id);
        Assert.AreEqual(12, usage.InputTokens);
        await store.RecordUsageAsync(new UsageRecord { Provider = "Azure", Publisher = "openai", ModelId = "new-deployment" });
        Assert.AreEqual("openai", (await store.GetUsageAsync(new UsageQuery { Publisher = "openai" })).Single().Publisher);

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
        DbContextOptions<ConversationDbContext> options = new DbContextOptionsBuilder<ConversationDbContext>().UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString()).Options;
        await using ConversationDbContext db = new(options);

        foreach (string sql in new[]
                 {
                     "INSERT INTO Folders (Path, ParentPath) VALUES ('/orphan', '/missing')",
                     "INSERT INTO Folders (Path, ParentPath) VALUES ('/other-root', NULL)",
                     "UPDATE Folders SET ParentPath = '/a' WHERE Path = '/'",
                     "DELETE FROM Folders WHERE Path = '/a'",
                     "DELETE FROM Folders WHERE Path = '/a/child'",
                     "UPDATE Conversations SET Path = '/missing'"
                 })
        {
            await Assert.ThrowsExactlyAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));
        }

        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Initialization_RejectsLegacySchemaWithoutDeletingExistingData(bool useDependencyInjection)
    {
        string path = this.NewDbPath();
        await using (SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
        {
            await connection.OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();

            // The pre-hierarchy schema already has Conversations but no Path or Folders.
            command.CommandText = """
                                  CREATE TABLE Conversations (Id TEXT PRIMARY KEY, Name TEXT, CreatedAt TEXT NOT NULL,
                                      UpdatedAt TEXT NOT NULL, IsFavorite INTEGER NOT NULL, IsArchived INTEGER NOT NULL);
                                  INSERT INTO Conversations VALUES ('legacy-id', 'Keep this conversation', '2026-01-01', '2026-01-01', 1, 0);
                                  CREATE TABLE __EFMigrationsHistory (MigrationId TEXT PRIMARY KEY, ProductVersion TEXT NOT NULL);
                                  INSERT INTO __EFMigrationsHistory VALUES ('20260101000000_LegacyInitialCreate', '10.0.0');
                                  INSERT INTO __EFMigrationsHistory VALUES ('20260102000000_LegacyUsagePublisher', '10.0.0');
                                  """;
            await command.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsAsync<SqliteException>(() => this.InitializeExistingAsync(path, useDependencyInjection));

        await using SqliteConnection reopened = new(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        await reopened.OpenAsync();
        await using SqliteCommand check = reopened.CreateCommand();
        check.CommandText = "SELECT Name FROM Conversations WHERE Id = 'legacy-id'";
        Assert.AreEqual("Keep this conversation", await check.ExecuteScalarAsync());
        check.CommandText = "SELECT count(*) FROM __EFMigrationsHistory";
        Assert.AreEqual(2L, await check.ExecuteScalarAsync());
        check.CommandText = "SELECT count(*) FROM sqlite_master WHERE name = 'Folders'";
        Assert.AreEqual(0L, await check.ExecuteScalarAsync(), "A failed initialization must roll back the fresh schema.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Initialization_RejectsInvalidDatabaseFileWithoutReplacingIt(bool useDependencyInjection)
    {
        string path = this.NewDbPath();
        byte[] original = System.Text.Encoding.UTF8.GetBytes("Existing file: preserve these bytes.");
        await File.WriteAllBytesAsync(path, original);
        await Assert.ThrowsAsync<SqliteException>(() => this.InitializeExistingAsync(path, useDependencyInjection));

        // SQLite connection pooling can retain a file handle after initialization fails.
        await using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using MemoryStream bytes = new();
        await file.CopyToAsync(bytes);
        CollectionAssert.AreEqual(original, bytes.ToArray());
    }

    private async Task InitializeExistingAsync(string path, bool useDependencyInjection)
    {
        if (useDependencyInjection)
        {
            ServiceCollection services = new();
            services.AddLogging();
            services.AddSqliteConversations(path);
            await using ServiceProvider provider = services.BuildServiceProvider();
            await provider.GetRequiredService<IConversationStore>().GetFoldersAsync();
        }
        else
        {
            using SqliteConversationStore store = await this.CreateStoreAsync(path);
        }
    }
}