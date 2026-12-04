using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreCancellationTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow("create-folder")]
    [DataRow("create-conversation")]
    [DataRow("move-conversation")]
    [DataRow("move-folder")]
    [DataRow("delete-folder")]
    [DataRow("append")]
    [DataRow("name")]
    [DataRow("flags")]
    [DataRow("delete-conversation")]
    public async Task CancellationAfterWritesBeforeCommit_RollsBackEveryTable(string operation)
    {
        string databasePath = this.NewDbPath();
        using CancellationTokenSource cancellation = new();
        CancelAfterSave saved = new(cancellation);
        CancelAfterNonQuery executed = new(cancellation, command => operation switch
        {
            "create-folder" => command.CommandText.StartsWith("INSERT INTO Folders", StringComparison.Ordinal)
                               && HasParameter(command, "/destination/new/leaf"),
            "move-folder" or "delete-folder" => command.CommandText.StartsWith("DELETE FROM \"Folders\"", StringComparison.Ordinal)
                                                && HasParameter(command, "/source/tree"),
            "name" or "flags" => command.CommandText.StartsWith("UPDATE \"Conversations\"", StringComparison.Ordinal),
            "delete-conversation" => command.CommandText.StartsWith("DELETE FROM \"Conversations\"", StringComparison.Ordinal),
            _ => false
        });
        using SqliteConversationStore store = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, saved, executed);
        Conversation conversation = this.NewConversation("searchable title", [Build.User("searchable message")], isFavorite: true, path: "/source/tree");
        Conversation descendant = this.NewConversation(messages: [Build.User("searchable descendant")], path: "/source/tree/deep");
        await store.CreateAsync(conversation);
        await store.CreateAsync(descendant);
        await store.CreateFolderAsync("/source/tree/deep/empty");
        await store.RecordUsageAsync(new UsageRecord { ConversationId = conversation.Id, InputTokens = 5 });
        Dictionary<string, string> before = await ReadSnapshotAsync(databasePath);

        saved.Armed = operation is "create-conversation" or "move-conversation" or "append";
        executed.Armed = !saved.Armed;
        CancellationToken token = cancellation.Token;

        Task Mutate() => operation switch
        {
            "create-folder" => store.CreateFolderAsync("/destination/new/leaf", token),
            "create-conversation" => store.CreateAsync(this.NewConversation(messages: [Build.User("new text")], path: "/destination/new/leaf"), token),
            "move-conversation" => store.UpdatePathAsync(conversation.Id, "/destination/new/leaf", conversation.UpdatedAt, token),
            "move-folder" => store.MoveFolderAsync("/source/tree", "/destination/new/leaf", token),
            "delete-folder" => store.DeleteFolderAsync("/source/tree", recursive: true, token),
            "append" => store.AppendMessagesAsync(conversation.Id, [Build.Assistant("new text")], 1, token),
            "name" => store.UpdateNameAsync(conversation.Id, "new title", conversation.UpdatedAt, token),
            "flags" => store.UpdateFlagsAsync(conversation.Id, false, true, conversation.UpdatedAt, token),
            "delete-conversation" => store.DeleteAsync(conversation.Id, conversation.UpdatedAt, token),
            _ => throw new InvalidOperationException(operation)
        };

        await Assert.ThrowsAsync<OperationCanceledException>(Mutate);
        Assert.IsTrue(saved.CancelledAfterWrite || executed.CancelledAfterWrite,
            "Cancellation must occur after an actual write inside the transaction, before commit.");
        Dictionary<string, string> after = await ReadSnapshotAsync(databasePath);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], $"Cancellation changed {table}.");
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(databasePath);
        ConversationData retained = (await reopened.GetConversationAsync(conversation.Id))!;
        Assert.AreEqual(conversation.Path, retained.Path);
        Assert.AreEqual(conversation.UpdatedAt, retained.UpdatedAt);
        Assert.HasCount(2, await reopened.SearchAsync("searchable", new ConversationQuery { Path = "/source", IncludeDescendants = true }));
        Assert.HasCount(0, await reopened.SearchRawAsync("new", new ConversationQuery()));
        await AssertForeignKeysAsync(databasePath);
    }

    private static bool HasParameter(DbCommand command, string value)
        => command.Parameters.Cast<DbParameter>().Any(parameter => Equals(parameter.Value, value));

    // Compare exact persisted rows, including content payloads, tokens, usage, and the FTS index.
    private static async Task<Dictionary<string, string>> ReadSnapshotAsync(string databasePath)
    {
        await using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString());
        await connection.OpenAsync();
        Dictionary<string, string> result = [];
        foreach (string table in new[] { "Folders", "Conversations", "Messages", "ContentParts", "UsageRecords", "ConversationFts" })
        {
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
            await using DbDataReader reader = await command.ExecuteReaderAsync();
            List<object[]> rows = [];
            while (await reader.ReadAsync())
            {
                object[] row = new object[reader.FieldCount];
                reader.GetValues(row);
                rows.Add(row);
            }

            result[table] = JsonSerializer.Serialize(rows);
        }

        return result;
    }

    private sealed class CancelAfterSave(CancellationTokenSource cancellation) : SaveChangesInterceptor
    {
        public bool Armed { get; set; }
        public bool CancelledAfterWrite { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (this.Armed)
            {
                this.Armed = false;
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(eventData.Context!.Database.CurrentTransaction);
                this.CancelledAfterWrite = true;
                cancellation.Cancel();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class CancelAfterNonQuery(CancellationTokenSource cancellation, Func<DbCommand, bool> match) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public bool CancelledAfterWrite { get; private set; }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (this.Armed && match(command))
            {
                this.Armed = false;
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(command.Transaction);
                this.CancelledAfterWrite = true;
                cancellation.Cancel();
            }

            return ValueTask.FromResult(result);
        }
    }
}