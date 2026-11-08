using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class PublisherMigrationTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task Migration_PreservesHistoricalUsageAndDefaultsPublisherToUnknown()
    {
        string path = this.NewDbPath();
        Guid id = Guid.NewGuid();
        Guid conversation = Guid.NewGuid();
        Guid turn = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<ConversationDbContext>().UseSqlite($"Data Source={path}").Options;
        await using (ConversationDbContext db = new(options))
        {
            Assert.IsFalse(db.Database.HasPendingModelChanges());
            await db.GetService<IMigrator>().MigrateAsync("20260612223526_InitialCreate");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO UsageRecords (Id, ConversationId, TurnId, Provider, ModelId, ModelName, Timestamp, InputTokens) VALUES ({id}, {conversation}, {turn}, {"Azure"}, {"legacy-deployment"}, {"Legacy"}, {"2026-01-01T00:00:00.0000000Z"}, {12})");
        }

        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        UsageRecord legacy = (await store.GetUsageAsync(new() { Publisher = "unknown" })).Single();
        Assert.AreEqual(id, legacy.Id);
        Assert.AreEqual("Azure", legacy.Provider);
        Assert.AreEqual("legacy-deployment", legacy.ModelId);
        Assert.AreEqual(12, legacy.InputTokens);
        await store.RecordUsageAsync(new() { Provider = "Azure", Publisher = "openai", ModelId = "new-deployment" });
        Assert.AreEqual("openai", (await store.GetUsageAsync(new() { Publisher = "openai" })).Single().Publisher);

        await using ConversationDbContext upgraded = new(options);
        Assert.IsFalse(upgraded.Database.HasPendingModelChanges());
        Assert.AreEqual(2, (await upgraded.Database.GetAppliedMigrationsAsync()).Count());
    }
}
