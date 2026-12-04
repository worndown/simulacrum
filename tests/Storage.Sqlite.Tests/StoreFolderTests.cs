using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreFolderTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task Folders_CreateAncestorsIdempotentlyAndListDirectOrRecursiveChildren()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        await store.CreateFolderAsync("/a/b/c");
        await store.CreateFolderAsync("/a/b/c");
        await store.CreateFolderAsync("/a/empty");
        await store.CreateFolderAsync("/z");
        CollectionAssert.AreEqual(new[] { "/a", "/z" }, (await store.GetFoldersAsync()).ToArray());
        CollectionAssert.AreEqual(new[] { "/a/b", "/a/empty" }, (await store.GetFoldersAsync("/a")).ToArray());
        CollectionAssert.AreEqual(new[] { "/a/b", "/a/b/c", "/a/empty" }, (await store.GetFoldersAsync("/a", recursive: true)).ToArray());
        CollectionAssert.AreEqual(new[] { "/a", "/a/b", "/a/b/c", "/a/empty", "/z" }, (await store.GetFoldersAsync(recursive: true)).ToArray());
        Assert.HasCount(0, await store.GetFoldersAsync("/missing"));
        Assert.HasCount(0, await store.GetFoldersAsync("/missing", recursive: true));
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task Reopening_PreservesExactPathsAndEmptyFolders()
    {
        string path = this.NewDbPath();
        Conversation conversation = this.NewConversation(path: "/ Projects /日本語/🦊e\u0301");
        using (SqliteConversationStore store = await this.CreateStoreAsync(path))
        {
            await store.CreateAsync(conversation);
            await store.CreateFolderAsync("/ Projects /日本語/empty");
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        Assert.AreEqual(conversation.Path, (await reopened.GetConversationAsync(conversation.Id))!.Path);
        Assert.AreEqual(conversation.Path, (await reopened.GetConversationMetadataAsync(conversation.Id))!.Path);
        CollectionAssert.AreEqual(new[] { "/ Projects /日本語/empty", conversation.Path }, (await reopened.GetFoldersAsync("/ Projects /日本語")).ToArray());
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task EmptySubtreeMove_PreservesEmptySourceParentsAcrossReopening()
    {
        string path = this.NewDbPath();
        using (SqliteConversationStore store = await this.CreateStoreAsync(path))
        {
            await store.CreateFolderAsync("/old/parent/empty/deep/leaf");
            await store.MoveFolderAsync("/old/parent/empty", "/new/parent/renamed");
            Assert.HasCount(0, await store.GetFoldersAsync("/old/parent", recursive: true));
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        CollectionAssert.AreEqual(new[] { "/new", "/new/parent", "/new/parent/renamed", "/new/parent/renamed/deep", "/new/parent/renamed/deep/leaf", "/old", "/old/parent" }, (await reopened.GetFoldersAsync(recursive: true)).ToArray());
        Assert.HasCount(0, await reopened.GetFoldersAsync("/old/parent"));
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task FolderListing_UsesOrdinalOrderingIncludingSupplementaryUnicode()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        foreach (string path in new[] { "/\uE000", "/🦊", "/a", "/A", "/ space " })
        {
            await store.CreateFolderAsync(path);
        }

        // UTF-16 ordinal order places the emoji before U+E000; SQLite BINARY order differs.
        string[] expected = ["/ space ", "/A", "/a", "/🦊", "/\uE000"];
        CollectionAssert.AreEqual(expected, (await store.GetFoldersAsync()).ToArray());
        CollectionAssert.AreEqual(expected, (await store.GetFoldersAsync(recursive: true)).ToArray());
    }

    [TestMethod]
    public async Task ConversationMove_CreatesAncestorsRetainsEmptySourceAndAlwaysAdvancesToken()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation conversation = this.NewConversation("Title", [Build.User("message")], isFavorite: true, path: "/source/leaf");
        await store.CreateAsync(conversation);
        await store.RecordUsageAsync(new UsageRecord { ConversationId = conversation.Id, InputTokens = 5 });

        DateTimeOffset token = conversation.UpdatedAt;
        foreach (string destination in new[] { "/new/parent/leaf", "/new/parent/leaf", "/" })
        {
            await store.UpdatePathAsync(conversation.Id, destination, token);
            ConversationData data = (await store.GetConversationAsync(conversation.Id))!;
            Assert.AreEqual(destination, data.Path);
            Assert.IsTrue(data.UpdatedAt > token);
            Assert.AreEqual(conversation.CreatedAt, data.CreatedAt);
            Assert.AreEqual("Title", data.Name);
            Assert.IsTrue(data.IsFavorite);
            Assert.AreEqual("message", data.Messages.Single().Text);
            token = data.UpdatedAt;
        }

        CollectionAssert.AreEqual(new[] { "/new", "/new/parent", "/new/parent/leaf", "/source", "/source/leaf" }, (await store.GetFoldersAsync(recursive: true)).ToArray());
        Assert.AreEqual(5, (await store.GetUsageAsync(new UsageQuery { ConversationId = conversation.Id })).Single().InputTokens);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task FailedConversationMovesAndCreation_LeaveNoDestinationAncestors()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation conversation = this.NewConversation(path: "/source");
        await store.CreateAsync(conversation);
        await store.UpdateNameAsync(conversation.Id, "Updated", conversation.UpdatedAt);
        ConversationData before = (await store.GetConversationAsync(conversation.Id))!;
        string[] folders = (await store.GetFoldersAsync(recursive: true)).ToArray();

        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(() => store.UpdatePathAsync(conversation.Id, "/stale/new/leaf", conversation.UpdatedAt));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => store.UpdatePathAsync(Guid.NewGuid(), "/missing/new/leaf", before.UpdatedAt));

        // Force a failure after destination ancestors have been inserted, exercising rollback.
        await using ConversationDbContext db = this.OpenContext(path);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_path BEFORE UPDATE OF Path ON Conversations BEGIN SELECT RAISE(ABORT, 'injected move failure'); END;");
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => store.UpdatePathAsync(conversation.Id, "/failed/new/leaf", before.UpdatedAt));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_path;");
        Conversation duplicate = new(conversation.Id, null, "/duplicate/new/leaf", before.CreatedAt, before.UpdatedAt, false, false, [], DummyClient, this.Time);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => store.CreateAsync(duplicate));

        CollectionAssert.AreEqual(folders, (await store.GetFoldersAsync(recursive: true)).ToArray());
        ConversationData after = (await store.GetConversationAsync(conversation.Id))!;
        Assert.AreEqual(before.Path, after.Path);
        Assert.AreEqual(before.UpdatedAt, after.UpdatedAt);
        Assert.AreEqual(before.Name, after.Name);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task SubtreeMoveAndRename_PreserveDataEmptyFoldersAndSourceParents()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Guid messageId = Guid.NewGuid();
        ChatMessage message = new(ChatRole.Assistant, new List<AIContent>
        {
            new TextContent("searchable message"),
            new FunctionCallContent("call-1", "tool", new Dictionary<string, object?> { ["q"] = "value" })
        });
        message.WithId(messageId);
        Conversation[] conversations =
        [
            this.NewConversation("searchable title", [message], isFavorite: true, path: "/source/branch"),
            this.NewConversation("archived", [Build.User("searchable descendant")], isArchived: true, path: "/source/branch/deep")
        ];
        foreach (Conversation conversation in conversations)
        {
            await store.CreateAsync(conversation);
            await store.RecordUsageAsync(new UsageRecord { ConversationId = conversation.Id, InputTokens = 7 });
        }

        await store.CreateFolderAsync("/source/branch/deep/empty");
        await store.CreateFolderAsync("/source/sibling");
        await store.MoveFolderAsync("/source/branch", "/target/parent/renamed");
        await store.MoveFolderAsync("/target/parent/renamed", "/target/parent/final");
        CollectionAssert.AreEqual(new[] { "/source", "/source/sibling", "/target", "/target/parent", "/target/parent/final", "/target/parent/final/deep", "/target/parent/final/deep/empty" }, (await store.GetFoldersAsync(recursive: true)).ToArray());
        foreach (Conversation original in conversations)
        {
            ConversationData moved = (await store.GetConversationAsync(original.Id))!;
            Assert.AreEqual("/target/parent/final" + original.Path["/source/branch".Length..], moved.Path);
            Assert.AreEqual(original.Name, moved.Name);
            Assert.AreEqual(original.CreatedAt, moved.CreatedAt);
            Assert.AreEqual(original.IsArchived, moved.IsArchived);
            Assert.AreEqual(original.IsFavorite, moved.IsFavorite);
            Assert.IsTrue(moved.UpdatedAt > original.UpdatedAt.AddTicks(1), "Both moves must advance the token under a frozen clock.");
            Assert.AreEqual(original.Messages.Single().Text, moved.Messages.Single().Text);
            Assert.AreEqual(7, (await store.GetUsageAsync(new UsageQuery { ConversationId = original.Id })).Single().InputTokens);
            await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(() => store.UpdateFlagsAsync(original.Id, false, false, original.UpdatedAt));
        }

        ConversationData first = (await store.GetConversationAsync(conversations[0].Id))!;
        Assert.AreEqual(messageId.ToString(), first.Messages.Single().MessageId);
        Assert.AreEqual("tool", ((FunctionCallContent)first.Messages.Single().Contents[1]).Name);
        Assert.HasCount(2, await store.SearchAsync("searchable", new ConversationQuery { Path = "/target/parent/final", IncludeDescendants = true, Filter = ConversationFilter.All }));
        Assert.HasCount(0, await store.SearchRawAsync("searchable", new ConversationQuery { Path = "/source", IncludeDescendants = true, Filter = ConversationFilter.All }));
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task FolderRules_RejectRootsMissingSourcesCollisionsAndNonemptyDeletion()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        await store.CreateFolderAsync("/source/empty");
        await store.CreateFolderAsync("/existing");
        Conversation conversation = this.NewConversation(path: "/occupied");
        await store.CreateAsync(conversation);
        string[] before = (await store.GetFoldersAsync(recursive: true)).ToArray();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.MoveFolderAsync("/", "/new"));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.MoveFolderAsync("/", "/"));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.DeleteFolderAsync("/"));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.DeleteFolderAsync("/", recursive: true));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => store.MoveFolderAsync("/missing", "/new/parent"));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => store.MoveFolderAsync("/missing", "/missing"));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => store.DeleteFolderAsync("/missing"));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => store.DeleteFolderAsync("/missing", recursive: true));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.MoveFolderAsync("/source", "/existing"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.MoveFolderAsync("/source", "/"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.MoveFolderAsync("/source", "/source/new/leaf"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.DeleteFolderAsync("/source"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.DeleteFolderAsync("/occupied"));
        await store.MoveFolderAsync("/occupied", "/occupied");
        Assert.AreEqual(conversation.UpdatedAt, (await store.GetConversationMetadataAsync(conversation.Id))!.UpdatedAt);
        CollectionAssert.AreEqual(before, (await store.GetFoldersAsync(recursive: true)).ToArray());

        await store.DeleteFolderAsync("/source/empty");
        Assert.HasCount(0, await store.GetFoldersAsync("/source"));
        Assert.IsTrue((await store.GetFoldersAsync()).Contains("/source"));
        await store.DeleteAsync(conversation.Id, conversation.UpdatedAt);
        Assert.IsTrue((await store.GetFoldersAsync()).Contains("/occupied"));
        await store.DeleteFolderAsync("/occupied");
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task FailedFolderWrites_RollBackTheEntireSubtree()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation conversation = this.NewConversation("needle", [Build.User("needle text")], path: "/source/branch/deep");
        await store.CreateAsync(conversation);
        string[] folders = (await store.GetFoldersAsync(recursive: true)).ToArray();
        await using ConversationDbContext db = this.OpenContext(path);

        // Failure occurs after destinations and conversation moves, during child-first source removal.
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_folder_delete BEFORE DELETE ON Folders WHEN OLD.Path = '/source/branch' BEGIN SELECT RAISE(ABORT, 'injected folder failure'); END;");
        await Assert.ThrowsExactlyAsync<SqliteException>(() => store.MoveFolderAsync("/source/branch", "/new/parent/leaf"));
        await Assert.ThrowsExactlyAsync<SqliteException>(() => store.DeleteFolderAsync("/source/branch", recursive: true));
        CollectionAssert.AreEqual(folders, (await store.GetFoldersAsync(recursive: true)).ToArray());
        ConversationData data = (await store.GetConversationAsync(conversation.Id))!;
        Assert.AreEqual(conversation.Path, data.Path);
        Assert.AreEqual(conversation.UpdatedAt, data.UpdatedAt);
        Assert.AreEqual("needle text", data.Messages.Single().Text);
        Assert.HasCount(1, await store.SearchAsync("needle", new ConversationQuery()));
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    [DataRow("/a", "/ab", "/A")]
    [DataRow("/🦊日本語%_*?[]", "/🦊日本語%_*?[]suffix", "/🦊日本語plain")]
    public async Task SubtreeOperations_UseLiteralCaseSensitiveBoundaries(string source, string neighbor, string other)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation moved = this.NewConversation(path: source + "/child");
        Conversation untouched = this.NewConversation(path: neighbor + "/child");
        Conversation untouchedOther = this.NewConversation(path: other + "/child");
        foreach (Conversation conversation in new[] { moved, untouched, untouchedOther })
        {
            await store.CreateAsync(conversation);
        }

        CollectionAssert.AreEqual(new[] { source + "/child" }, (await store.GetFoldersAsync(source, recursive: true)).ToArray());
        await store.MoveFolderAsync(source, "/destination");
        Assert.AreEqual("/destination/child", (await store.GetConversationMetadataAsync(moved.Id))!.Path);
        Assert.AreEqual(untouched.Path, (await store.GetConversationMetadataAsync(untouched.Id))!.Path);
        Assert.AreEqual(untouchedOther.Path, (await store.GetConversationMetadataAsync(untouchedOther.Id))!.Path);
        await store.DeleteFolderAsync(neighbor, recursive: true);
        Assert.IsNull(await store.GetConversationAsync(untouched.Id));
        Assert.IsNotNull(await store.GetConversationAsync(moved.Id));
        Assert.IsNotNull(await store.GetConversationAsync(untouchedOther.Id));
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task FolderRename_CanChangeOnlyCase()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(path: "/a/deep");
        await store.CreateAsync(conversation);
        await store.MoveFolderAsync("/a", "/A");
        CollectionAssert.AreEqual(new[] { "/A", "/A/deep" }, (await store.GetFoldersAsync(recursive: true)).ToArray());
        Assert.AreEqual("/A/deep", (await store.GetConversationMetadataAsync(conversation.Id))!.Path);
    }

    [TestMethod]
    public async Task RecursiveDeletion_CascadesContentAndFtsButPreservesUsageHistory()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation[] doomed =
        [
            this.NewConversation("needle title", [Build.User("needle message"), Build.Assistant("needle reply")], path: "/parent/subtree"),
            this.NewConversation("needle deep", [Build.User("needle descendant")], path: "/parent/subtree/deep")
        ];
        foreach (Conversation conversation in doomed)
        {
            await store.CreateAsync(conversation);
            await store.RecordUsageAsync(new UsageRecord { ConversationId = conversation.Id, MessageId = Guid.NewGuid(), InputTokens = 9 });
        }

        await store.CreateFolderAsync("/parent/subtree/deep/empty");
        Conversation survivor = this.NewConversation("survivor", [Build.User("keep me")], path: "/parent/subtree-neighbor");
        await store.CreateAsync(survivor);
        Assert.HasCount(2, await store.SearchAsync("needle", new ConversationQuery()));
        await store.DeleteFolderAsync("/parent/subtree", recursive: true);
        foreach (Conversation conversation in doomed)
        {
            Assert.IsNull(await store.GetConversationAsync(conversation.Id));
            Assert.AreEqual(9, (await store.GetUsageAsync(new UsageQuery { ConversationId = conversation.Id })).Single().InputTokens);
        }

        Assert.IsNotNull(await store.GetConversationAsync(survivor.Id));
        CollectionAssert.AreEqual(new[] { "/parent", "/parent/subtree-neighbor" }, (await store.GetFoldersAsync(recursive: true)).ToArray());
        Assert.HasCount(0, await store.SearchAsync("needle", new ConversationQuery()));
        Assert.HasCount(0, await store.SearchRawAsync("needle", new ConversationQuery()));
        await using ConversationDbContext db = this.OpenContext(path);
        Assert.AreEqual(1, await db.Conversations.CountAsync());
        Assert.AreEqual(1, await db.Messages.CountAsync());
        Assert.AreEqual(1, await db.ContentParts.CountAsync());
        Assert.AreEqual(0L, await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM ConversationFts WHERE ConversationFts MATCH 'needle'").SingleAsync());
        Assert.AreEqual(2, await db.UsageRecords.CountAsync());
        await AssertForeignKeysAsync(path);
    }

    private ConversationDbContext OpenContext(string path)
        => new(new DbContextOptionsBuilder<ConversationDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString()).Options);
}