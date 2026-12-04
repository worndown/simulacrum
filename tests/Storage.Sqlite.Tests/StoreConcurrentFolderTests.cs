using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreConcurrentFolderTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConcurrentAncestorCreation_ProducesOneFolderTreeAcrossTwoStores(bool conversations)
    {
        string databasePath = this.NewDbPath();
        WriteGate gate = new();
        ConnectionSignal connection = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, gate);
        using SqliteConversationStore second = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, connection);
        Conversation a = this.NewConversation(messages: [Build.User("first")], path: "/shared/ancestors/leaf");
        Conversation b = this.NewConversation(messages: [Build.User("second")], path: a.Path);

        (Exception? First, Exception? Second) errors = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connection,
            () => conversations ? first.CreateAsync(a) : first.CreateFolderAsync(a.Path),
            () => conversations ? second.CreateAsync(b) : second.CreateFolderAsync(b.Path));
        Assert.IsNull(errors.First);
        Assert.IsNull(errors.Second);
        CollectionAssert.AreEqual(new[] { "/shared", "/shared/ancestors", "/shared/ancestors/leaf" }, (await first.GetFoldersAsync(recursive: true)).ToArray());
        Assert.HasCount(conversations ? 2 : 0, await second.GetConversationsAsync(new ConversationQuery()));
        if (conversations)
        {
            Assert.AreEqual("first", (await second.GetConversationAsync(a.Id))!.Messages.Single().Text);
            Assert.AreEqual("second", (await first.GetConversationAsync(b.Id))!.Messages.Single().Text);
        }

        await AssertForeignKeysAsync(databasePath);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task ConversationMoveVersusMetadataEdit_RejectsTheLosingToken(bool moveFirst, bool flags)
    {
        string databasePath = this.NewDbPath();
        WriteGate gate = new();
        ConnectionSignal connection = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, gate);
        using SqliteConversationStore second = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, connection);
        Conversation conversation = this.NewConversation("Original", [Build.User("retained")], path: "/source/leaf");
        await first.CreateAsync(conversation);
        Task Move(SqliteConversationStore store) => store.UpdatePathAsync(conversation.Id, "/destination/new/leaf", conversation.UpdatedAt);

        Task Edit(SqliteConversationStore store) => flags
            ? store.UpdateFlagsAsync(conversation.Id, true, true, conversation.UpdatedAt)
            : store.UpdateNameAsync(conversation.Id, "Edited", conversation.UpdatedAt);

        (Exception? First, Exception? Second) errors = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connection,
            () => moveFirst ? Move(first) : Edit(first), () => moveFirst ? Edit(second) : Move(second));
        Assert.IsNull(errors.First);
        Assert.IsInstanceOfType<ConcurrencyConflictException>(errors.Second);
        ConversationData loaded = (await second.GetConversationAsync(conversation.Id))!;
        Assert.AreEqual(moveFirst ? "/destination/new/leaf" : "/source/leaf", loaded.Path);
        Assert.AreEqual(!moveFirst && !flags ? "Edited" : "Original", loaded.Name);
        Assert.AreEqual(!moveFirst && flags, loaded.IsFavorite);
        Assert.AreEqual(!moveFirst && flags, loaded.IsArchived);
        Assert.AreEqual(conversation.UpdatedAt.AddTicks(1), loaded.UpdatedAt);
        Assert.AreEqual("retained", loaded.Messages.Single().Text);
        if (!moveFirst)
        {
            CollectionAssert.AreEqual(new[] { "/source", "/source/leaf" }, (await first.GetFoldersAsync(recursive: true)).ToArray());
        }

        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(() => Move(first));
        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(() => Edit(second));
        await AssertForeignKeysAsync(databasePath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FolderMoveVersusAppend_PreservesTheWholeSubtreeAndEveryMessage(bool moveFirst)
    {
        string databasePath = this.NewDbPath();

        // Pause a folder move after destination folders and conversation paths have been written,
        // just before source folders are removed. The competing append must not see that partial state.
        WriteGate gate = moveFirst
            ? new WriteGate(command => command.CommandText.StartsWith("DELETE FROM \"Folders\"", StringComparison.Ordinal))
            : new WriteGate();
        ConnectionSignal connection = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, gate);
        using SqliteConversationStore second = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, connection);
        Conversation[] conversations =
        [
            this.NewConversation("first", [Build.User("original")], path: "/source/tree"),
            this.NewConversation("second", [Build.User("other")], path: "/source/tree/deep")
        ];
        foreach (Conversation conversation in conversations)
        {
            await first.CreateAsync(conversation);
        }

        await first.CreateFolderAsync("/source/tree/deep/empty");
        Guid appendedId = Guid.NewGuid();
        Task Move(SqliteConversationStore store) => store.MoveFolderAsync("/source/tree", "/destination/renamed");
        Task Append(SqliteConversationStore store) => store.AppendMessagesAsync(conversations[0].Id, [Build.Assistant("appended").WithId(appendedId)], 1);

        (Exception? First, Exception? Second) errors = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connection,
            () => moveFirst ? Move(first) : Append(first), () => moveFirst ? Append(second) : Move(second),
            async () =>
            {
                // WAL readers see the complete committed source tree while a move has already
                // written destination folders and paths inside its uncommitted transaction.
                CollectionAssert.AreEqual(new[] { "/source", "/source/tree", "/source/tree/deep", "/source/tree/deep/empty" },
                    (await second.GetFoldersAsync(recursive: true)).ToArray());
                foreach (Conversation original in conversations)
                {
                    ConversationData visible = (await second.GetConversationAsync(original.Id))!;
                    Assert.AreEqual(original.Path, visible.Path);
                    Assert.AreEqual(original.UpdatedAt, visible.UpdatedAt);
                    Assert.HasCount(1, visible.Messages);
                }
            });
        Assert.IsNull(errors.First);
        Assert.IsNull(errors.Second);
        CollectionAssert.AreEqual(new[] { "/destination", "/destination/renamed", "/destination/renamed/deep", "/destination/renamed/deep/empty", "/source" }, (await second.GetFoldersAsync(recursive: true)).ToArray());
        ConversationData appended = (await first.GetConversationAsync(conversations[0].Id))!;
        Assert.AreEqual("/destination/renamed", appended.Path);
        CollectionAssert.AreEqual(new[] { "original", "appended" }, appended.Messages.Select(m => m.Text).ToArray());
        Assert.AreEqual(appendedId.ToString(), appended.Messages[1].MessageId);
        Assert.AreEqual(conversations[0].UpdatedAt.AddTicks(2), appended.UpdatedAt);
        ConversationData other = (await second.GetConversationAsync(conversations[1].Id))!;
        Assert.AreEqual("/destination/renamed/deep", other.Path);
        Assert.AreEqual(conversations[1].UpdatedAt.AddTicks(1), other.UpdatedAt);
        Assert.AreEqual("other", other.Messages.Single().Text);
        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(() => first.UpdatePathAsync(appended.Id, "/stale", conversations[0].UpdatedAt));
        Assert.HasCount(1, await second.SearchAsync("appended", new ConversationQuery { Path = "/destination", IncludeDescendants = true }));
        await AssertForeignKeysAsync(databasePath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RecursiveDeletionVersusCreation_HasOnlySerializedOutcomes(bool deleteFirst)
    {
        string databasePath = this.NewDbPath();
        WriteGate gate = new();
        ConnectionSignal connection = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, gate);
        using SqliteConversationStore second = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, connection);
        Conversation existing = this.NewConversation(messages: [Build.User("deleted text")], path: "/tree/branch");
        Conversation outside = this.NewConversation(messages: [Build.User("outside text")], path: "/outside");
        Conversation created = this.NewConversation(messages: [Build.User("created text")], path: "/tree/branch/new");
        await first.CreateAsync(existing);
        await first.CreateAsync(outside);
        await first.CreateFolderAsync("/tree/empty");
        await first.RecordUsageAsync(new UsageRecord { ConversationId = existing.Id, InputTokens = 7 });
        Task Delete(SqliteConversationStore store) => store.DeleteFolderAsync("/tree", recursive: true);
        Task Create(SqliteConversationStore store) => store.CreateAsync(created);

        (Exception? First, Exception? Second) errors = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connection,
            () => deleteFirst ? Delete(first) : Create(first), () => deleteFirst ? Create(second) : Delete(second));
        Assert.IsNull(errors.First);
        Assert.IsNull(errors.Second);
        Assert.IsNull(await first.GetConversationAsync(existing.Id));
        Assert.IsNotNull(await second.GetConversationAsync(outside.Id));
        CollectionAssert.AreEqual(deleteFirst
            ? new[] { "/outside", "/tree", "/tree/branch", "/tree/branch/new" }
            : new[] { "/outside" }, (await first.GetFoldersAsync(recursive: true)).ToArray());
        ConversationData? surviving = await second.GetConversationAsync(created.Id);
        if (deleteFirst)
        {
            Assert.IsNotNull(surviving);
            Assert.AreEqual(created.Path, surviving.Path);
            Assert.AreEqual("created text", surviving.Messages.Single().Text);
        }
        else
        {
            Assert.IsNull(surviving);
        }

        Assert.HasCount(0, await first.SearchAsync("deleted", new ConversationQuery { Filter = ConversationFilter.All }));
        Assert.HasCount(deleteFirst ? 1 : 0, await second.SearchRawAsync("created", new ConversationQuery { Filter = ConversationFilter.All }));
        Assert.AreEqual(7, (await first.GetUsageAsync(new UsageQuery { ConversationId = existing.Id })).Single().InputTokens);
        await AssertForeignKeysAsync(databasePath);
    }

    [TestMethod]
    public async Task ConcurrentAppends_RejectStaleOrderIndexWithoutLosingMessages()
    {
        string databasePath = this.NewDbPath();
        WriteGate gate = new();
        ConnectionSignal connection = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, gate);
        using SqliteConversationStore second = await StoreTransactionTestSupport.CreateAsync(databasePath, this.Time, connection);
        Conversation conversation = this.NewConversation(messages: [Build.User("original")], path: "/nested/leaf");
        await first.CreateAsync(conversation);
        (Exception? First, Exception? Second) errors = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connection,
            () => first.AppendMessagesAsync(conversation.Id, [Build.Assistant("winner")], 1),
            () => second.AppendMessagesAsync(conversation.Id, [Build.Assistant("loser")], 1));
        Assert.IsNull(errors.First);
        Assert.IsInstanceOfType<ConcurrencyConflictException>(errors.Second);
        await second.AppendMessagesAsync(conversation.Id, [Build.Assistant("retried")], 2);
        ConversationData loaded = (await first.GetConversationAsync(conversation.Id))!;
        CollectionAssert.AreEqual(new[] { "original", "winner", "retried" }, loaded.Messages.Select(m => m.Text).ToArray());
        Assert.AreEqual(conversation.Path, loaded.Path);
        Assert.AreEqual(conversation.UpdatedAt.AddTicks(2), loaded.UpdatedAt);
        await AssertForeignKeysAsync(databasePath);
    }
}