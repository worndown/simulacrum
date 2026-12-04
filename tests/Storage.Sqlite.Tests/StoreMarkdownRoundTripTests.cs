using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;
using Simulacrum.AI.TestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleCodeExecutionTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;
using static Simulacrum.AI.Core.Tests.Converters.GoogleInteractionsCodeExecutionTests;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreMarkdownRoundTripTests : SqliteStoreTestBase
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"sim-markdown-roundtrip-{Guid.NewGuid():N}");

    [TestCleanup]
    public void CleanupBackups()
    {
        string resolved = Path.GetFullPath(this.workspace);
        Assert.AreEqual(Path.Combine(Path.GetTempPath(), Path.GetFileName(this.workspace)), resolved);
        if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExportImportReopen_PreservesDurableGraphAndExactHierarchyWithBackupBoundaries(bool includeArchived)
    {
        string sourceDatabase = this.NewDbPath();
        ConversationData fixture = MarkdownConversationFixture.Create() with { IsArchived = false };
        Guid sourceTurn;
        using (SqliteConversationStore source = await this.CreateStoreAsync(sourceDatabase))
        {
            await source.CreateAsync(new Conversation(fixture.Id, fixture.Name, fixture.Path, fixture.CreatedAt, fixture.UpdatedAt,
                fixture.IsFavorite, fixture.IsArchived, fixture.Messages, DummyClient, this.Time));
            await source.CreateAsync(this.NewConversation("Duplicate title", [Build.User("root text")]));
            await source.CreateAsync(this.NewConversation("Duplicate title"));
            await source.CreateAsync(this.NewConversation("Archived", isArchived: true, path: "/archive/empty"));
            foreach (string path in new[] { "/a:b", "/a?b", "/Case", "/case", "/CON.txt", "/NUL", "/... ", "/東京🙂/empty" })
            {
                await source.CreateFolderAsync(path);
            }
            await source.CreateAsync(this.NewConversation("COM1.txt", [Build.User("reserved name")], path: "/a:b"));
            await source.CreateAsync(this.NewConversation("A<>:\"/\\|?*", path: "/a?b"));
            await source.RecordUsageAsync(new UsageRecord { ConversationId = fixture.Id, InputTokens = 17 });
            sourceTurn = await this.SeedJournalAsync(source);
        }

        ConversationData[] expected;
        string[] folders;
        string backup = Path.Combine(this.workspace, "backup");
        using (SqliteConversationStore source = await this.CreateStoreAsync(sourceDatabase))
        {
            expected = await ReadAllAsync(source, includeArchived);
            folders = (await source.GetFoldersAsync(recursive: true)).ToArray();
            await source.ExportStoreAsync(backup, includeArchived, overwrite: false);
            Assert.IsNotNull(await source.Journal.GetReviewAsync(sourceTurn));
        }

        // Moving a complete backup does not change its authoritative original store paths.
        string moved = Path.Combine(this.workspace, "moved-backup");
        Directory.Move(backup, moved);
        string destinationDatabase = this.NewDbPath();
        Guid destinationTurn;
        Conversation retained = this.NewConversation("Retained", [Build.User("destination history")], path: "/retained");
        using (SqliteConversationStore destination = await this.CreateStoreAsync(destinationDatabase))
        {
            await destination.CreateAsync(retained);
            await destination.RecordUsageAsync(new UsageRecord { ConversationId = retained.Id, InputTokens = 5 });
            destinationTurn = await this.SeedJournalAsync(destination);
            await destination.ImportStoreAsync(moved);
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(destinationDatabase);
        foreach (ConversationData data in expected)
        {
            ConversationData restored = (await reopened.GetConversationAsync(data.Id))!;
            Assert.AreEqual(Json(data), Json(restored), $"Conversation {data.Id} changed.");
            CollectionAssert.AreEqual(data.Messages.Select(m => m.MessageId).ToArray(), restored.Messages.Select(m => m.MessageId).ToArray());
        }
        Assert.HasCount(expected.Length + 1, await reopened.GetConversationsAsync(new ConversationQuery { Filter = ConversationFilter.All }));
        CollectionAssert.AreEqual(folders.Append("/retained").Order(StringComparer.Ordinal).ToArray(),
            (await reopened.GetFoldersAsync(recursive: true)).ToArray());
        ConversationData rich = (await reopened.GetConversationAsync(fixture.Id))!;
        CollectionAssert.AreEqual(MarkdownConversationFixture.AttachmentBytes, rich.Messages.SelectMany(m => m.Contents).OfType<DataContent>().First().Data.ToArray());
        Assert.AreEqual("private-protected-reasoning", rich.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().First().ProtectedData);
        Assert.HasCount(1, await reopened.SearchAsync("correlation", new ConversationQuery()));
        UsageRecord usage = (await reopened.GetUsageAsync(new UsageQuery())).Single();
        Assert.AreEqual(retained.Id, usage.ConversationId);
        Assert.AreEqual(5, usage.InputTokens);
        Assert.IsNull(await reopened.Journal.GetReviewAsync(sourceTurn), "Source execution evidence is outside the backup boundary.");
        Assert.IsNotNull(await reopened.Journal.GetReviewAsync(destinationTurn), "Import must retain destination execution evidence.");
        await AssertForeignKeysAsync(destinationDatabase);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExportImportReopen_ReplaysExactProviderHostedToolEnvelopes(bool streaming)
    {
        int request = 0;
        string[] events = Transcript.Select((part, index) => Event([part], index == Transcript.Length - 1 ? "STOP" : null)).ToArray();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++request == 1
            ? streaming ? EventStream(events) : ScriptedHttpHandler.JsonResponse(Event(Transcript))
            : ScriptedHttpHandler.JsonResponse(Event([TextPart("ok")]))));
        using var client = ChatClient(handler);
        ChatMessage assistant = (await Capture(client, streaming)).Responses[^1].Messages.Single();
        await client.GetResponseAsync([new(ChatRole.User, "question"), assistant, new(ChatRole.User, "follow up")]);
        JsonElement[] originalParts = ModelParts(handler.Requests[^1].Body!);
        Conversation conversation = this.NewConversation(messages: [Build.User("question"), assistant]);
        string filename = Path.Combine(this.workspace, "provider.md");
        using (SqliteConversationStore source = await this.CreateStoreAsync())
        {
            await source.CreateAsync(conversation);
            await source.ExportConversationAsync(conversation.Id, filename);
        }
        string database = this.NewDbPath();
        using (SqliteConversationStore destination = await this.CreateStoreAsync(database))
        {
            await destination.ImportConversationAsync(filename);
        }
        using SqliteConversationStore reopened = await this.CreateStoreAsync(database);
        ChatMessage restored = (await reopened.GetConversationAsync(conversation.Id))!.Messages[1];
        AssertSameTranscript(assistant, restored, restored: true);
        await client.GetResponseAsync([new(ChatRole.User, "question"), restored, new(ChatRole.User, "follow up")]);
        AssertWireEqual(originalParts, ModelParts(handler.Requests[^1].Body!));
    }

    [TestMethod]
    public async Task ExportAgain_ImportsOnlyCurrentIndexAfterRenameMoveAndArchiveChanges()
    {
        using SqliteConversationStore source = await this.CreateStoreAsync();
        Conversation renamed = this.NewConversation("Old title", [Build.User("renamed searchable")], path: "/old");
        Conversation archived = this.NewConversation("Later archived", path: "/old/archive");
        await source.CreateAsync(renamed);
        await source.CreateAsync(archived);
        string backup = Path.Combine(this.workspace, "backup");
        await source.ExportStoreAsync(backup, includeArchived: true, overwrite: false);
        await source.MoveFolderAsync("/old", "/new");
        ConversationMetadata metadata = (await source.GetConversationMetadataAsync(renamed.Id))!;
        await source.UpdateNameAsync(renamed.Id, "New title", metadata.UpdatedAt);
        metadata = (await source.GetConversationMetadataAsync(archived.Id))!;
        await source.UpdateFlagsAsync(archived.Id, null, true, metadata.UpdatedAt);
        await source.ExportStoreAsync(backup, includeArchived: false, overwrite: true);
        Assert.HasCount(4, Directory.GetFiles(backup, "*.md", SearchOption.AllDirectories), "Old exports remain on disk.");

        string database = this.NewDbPath();
        using (SqliteConversationStore destination = await this.CreateStoreAsync(database))
        {
            await destination.ImportStoreAsync(backup);
        }
        using SqliteConversationStore reopened = await this.CreateStoreAsync(database);
        Assert.AreEqual(Json((await source.GetConversationAsync(renamed.Id))!), Json((await reopened.GetConversationAsync(renamed.Id))!));
        Assert.IsNull(await reopened.GetConversationAsync(archived.Id));
        CollectionAssert.AreEqual(new[] { "/new", "/new/archive" }, (await reopened.GetFoldersAsync(recursive: true)).ToArray());
        Assert.HasCount(1, await reopened.GetConversationsAsync(new ConversationQuery { Filter = ConversationFilter.All }));
    }

    private async Task<Guid> SeedJournalAsync(SqliteConversationStore store)
    {
        DateTimeOffset now = this.Time.GetUtcNow();
        Guid id = Guid.NewGuid();
        await ((IToolExecutionJournalStore)store).BeginTurnAsync(new BeginExecutionTurn(
            new JournaledTurnIdentity(id, null, "backup-test"), ExecutionPersistenceMode.Raw, null,
            new TurnTranscriptSnapshot(1, 0, now, [Build.User("excluded journal transcript")], [], []), now));
        return id;
    }

    private static async Task<ConversationData[]> ReadAllAsync(IConversationStore store, bool includeArchived)
    {
        IReadOnlyList<ConversationMetadata> rows = await store.GetConversationsAsync(new ConversationQuery
        { Filter = includeArchived ? ConversationFilter.All : ConversationFilter.Active, Limit = 200 });
        List<ConversationData> result = [];
        foreach (ConversationMetadata row in rows) result.Add((await store.GetConversationAsync(row.Id))!);
        return result.ToArray();
    }

    private static string Json(ConversationData data) => JsonSerializer.Serialize(data, AIJsonUtilities.DefaultOptions);
}
