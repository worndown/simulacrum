using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreCrudTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("provider-id")]
    public async Task GoogleCallMetadata_SurvivesCreateAppendAndReopen(string? providerId)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        string internalId = Guid.NewGuid().ToString("N");
        FunctionCallContent call = new(internalId, "lookup", new Dictionary<string, object?> { ["value"] = "東京" })
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { ["google.function_call_id"] = providerId }
        };
        ChatMessage assistant = new(ChatRole.Assistant, [call, new TextReasoningContent(null) { ProtectedData = "c2lnbmF0dXJl" }]);
        Conversation conversation = this.NewConversation(messages: [Build.User("question"), assistant]);
        await store.CreateAsync(conversation);
        ConversationData created = (await store.GetConversationAsync(conversation.Id))!;
        AssertCall(created.Messages[1]);
        await store.AppendMessagesAsync(conversation.Id, [new ChatMessage(ChatRole.Tool, [new FunctionResultContent(internalId, "result")])], created.Messages.Count);
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ConversationData loaded = (await reopened.GetConversationAsync(conversation.Id))!;
        AssertCall(loaded.Messages[1]);
        Assert.AreEqual(internalId, ((FunctionResultContent)loaded.Messages[2].Contents.Single()).CallId);

        void AssertCall(ChatMessage message)
        {
            FunctionCallContent restored = message.Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual(internalId, restored.CallId);
            Assert.AreEqual("lookup", restored.Name);
            Assert.IsNull(restored.RawRepresentation);
            Assert.IsTrue(restored.AdditionalProperties!.ContainsKey("google.function_call_id"));
            Assert.AreEqual(JsonSerializer.Serialize(providerId), JsonSerializer.Serialize(restored.AdditionalProperties["google.function_call_id"]));
            Assert.AreEqual("東京", JsonSerializer.SerializeToElement(restored.Arguments).GetProperty("value").GetString());
            Assert.AreEqual("c2lnbmF0dXJl", message.Contents.OfType<TextReasoningContent>().Single().ProtectedData);
        }
    }

    [TestMethod]
    public async Task CreateAsync_ThenGet_RoundTripsMetadataAndMessages()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(
            name: "Greetings",
            messages: [Build.User("hello"), Build.Assistant("hi there")],
            isFavorite: true);

        await store.CreateAsync(conversation);

        ConversationData? loaded = await store.GetConversationAsync(conversation.Id);

        Assert.IsNotNull(loaded);
        Assert.AreEqual("Greetings", loaded.Name);
        Assert.AreEqual(ConversationPath.Root, loaded.Path);
        Assert.AreEqual(ConversationPath.Root, (await store.GetConversationMetadataAsync(conversation.Id))!.Path);
        Assert.IsTrue(loaded.IsFavorite);
        Assert.IsFalse(loaded.IsArchived);
        Assert.AreEqual(2, loaded.Messages.Count);
        Assert.AreEqual(ChatRole.User, loaded.Messages[0].Role);
        Assert.AreEqual("hello", loaded.Messages[0].Text);
        Assert.AreEqual(ChatRole.Assistant, loaded.Messages[1].Role);
        Assert.AreEqual("hi there", loaded.Messages[1].Text);
    }

    [TestMethod]
    public async Task CreateAsync_NonRootPath_CreatesAncestorsAndPersists()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = new(DummyClient, this.Time, path: "/nested/folder");

        await store.CreateAsync(conversation);

        Assert.AreEqual("/nested/folder", (await store.GetConversationAsync(conversation.Id))!.Path);
        Assert.AreEqual("/nested/folder", (await store.GetConversationMetadataAsync(conversation.Id))!.Path);
        Assert.AreEqual("/nested/folder", (await store.GetConversationsAsync(new ConversationQuery())).Single().Path);
        CollectionAssert.AreEqual(new[] { "/nested", "/nested/folder" }, (await store.GetFoldersAsync(recursive: true)).ToArray());
    }

    [TestMethod]
    public async Task GetConversationAsync_Missing_ReturnsNull()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Assert.IsNull(await store.GetConversationAsync(Guid.NewGuid()));
        Assert.IsNull(await store.GetConversationMetadataAsync(Guid.NewGuid()));
    }

    [TestMethod]
    public async Task RoundTrip_PreservesMessageIdAndPolymorphicContent()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Guid messageId = Guid.NewGuid();

        ChatMessage assistant = new(ChatRole.Assistant, new List<AIContent>
        {
            new TextContent("calling a tool"),
            new FunctionCallContent("call-1", "search", new Dictionary<string, object?> { ["q"] = "cats" })
        });
        assistant.WithId(messageId);

        ChatMessage tool = new(ChatRole.Tool, new List<AIContent>
        {
            new FunctionResultContent("call-1", "result text")
        });

        Conversation conversation = this.NewConversation(messages: [Build.User("find cats"), assistant, tool]);
        await store.CreateAsync(conversation);

        ConversationData? loaded = await store.GetConversationAsync(conversation.Id);

        Assert.IsNotNull(loaded);
        Assert.AreEqual(3, loaded.Messages.Count);

        ChatMessage reloadedAssistant = loaded.Messages[1];
        Assert.AreEqual(messageId.ToString(), reloadedAssistant.MessageId);
        Assert.AreEqual(2, reloadedAssistant.Contents.Count);
        Assert.IsInstanceOfType<TextContent>(reloadedAssistant.Contents[0]);
        Assert.AreEqual("calling a tool", ((TextContent)reloadedAssistant.Contents[0]).Text);
        FunctionCallContent call = (FunctionCallContent)reloadedAssistant.Contents[1];
        Assert.AreEqual("search", call.Name);
        Assert.AreEqual("call-1", call.CallId);
        Assert.IsNotNull(call.Arguments);
        Assert.HasCount(1, call.Arguments);
        Assert.AreEqual("{\"q\":\"cats\"}", JsonSerializer.Serialize(call.Arguments));

        FunctionResultContent result = (FunctionResultContent)loaded.Messages[2].Contents[0];
        Assert.AreEqual(ChatRole.Tool, loaded.Messages[2].Role);
        Assert.AreEqual("call-1", result.CallId);
        Assert.AreEqual("\"result text\"", JsonSerializer.Serialize(result.Result));
    }

    [TestMethod]
    public async Task AppendMessagesAsync_AppendsInOrderAndAdvancesToken()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(messages: [Build.User("first")]);
        await store.CreateAsync(conversation);

        ConversationData before = (await store.GetConversationAsync(conversation.Id))!;
        Assert.AreEqual(1, before.Messages.Count);

        await store.AppendMessagesAsync(
            conversation.Id,
            [Build.Assistant("second"), Build.User("third")],
            expectedNextOrderIndex: before.Messages.Count);

        ConversationData after = (await store.GetConversationAsync(conversation.Id))!;
        Assert.AreEqual(3, after.Messages.Count);
        Assert.AreEqual("second", after.Messages[1].Text);
        Assert.AreEqual("third", after.Messages[2].Text);
        Assert.IsTrue(after.UpdatedAt > before.UpdatedAt, "append must advance UpdatedAt");
    }

    [TestMethod]
    public async Task UpdateFlagsAsync_SetsOnlyProvidedFlags()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(isFavorite: false, isArchived: true);
        await store.CreateAsync(conversation);

        ConversationMetadata meta = (await store.GetConversationMetadataAsync(conversation.Id))!;
        await store.UpdateFlagsAsync(conversation.Id, isFavorite: true, isArchived: null, meta.UpdatedAt);

        ConversationMetadata updated = (await store.GetConversationMetadataAsync(conversation.Id))!;
        Assert.IsTrue(updated.IsFavorite);
        Assert.IsTrue(updated.IsArchived);

        await store.UpdateFlagsAsync(conversation.Id, isFavorite: null, isArchived: false, updated.UpdatedAt);
        ConversationMetadata final = (await store.GetConversationMetadataAsync(conversation.Id))!;
        Assert.IsTrue(final.IsFavorite);
        Assert.IsFalse(final.IsArchived);
    }

    [TestMethod]
    public async Task DeleteAsync_RemovesConversationAndMessages()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation conversation = this.NewConversation(messages: [Build.User("doomed")]);
        await store.CreateAsync(conversation);
        ConversationMetadata meta = (await store.GetConversationMetadataAsync(conversation.Id))!;
        using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        await connection.OpenAsync();
        using SqliteCommand count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM Messages";
        Assert.AreEqual(1L, count.ExecuteScalar());
        count.CommandText = "SELECT COUNT(*) FROM ContentParts";
        Assert.AreEqual(1L, count.ExecuteScalar());

        await store.DeleteAsync(conversation.Id, meta.UpdatedAt);

        Assert.IsNull(await store.GetConversationAsync(conversation.Id));
        count.CommandText = "SELECT COUNT(*) FROM Messages";
        Assert.AreEqual(0L, count.ExecuteScalar(), "Deleting the conversation left orphaned messages.");
        count.CommandText = "SELECT COUNT(*) FROM ContentParts";
        Assert.AreEqual(0L, count.ExecuteScalar(), "Deleting the conversation left orphaned content.");
    }

    [TestMethod]
    public async Task Persistence_SurvivesReopen()
    {
        string path = this.NewDbPath();
        Guid id;

        SqliteConversationStore first = await this.CreateStoreAsync(path);
        Conversation conversation = this.NewConversation(name: "Durable", messages: [Build.User("persist me")]);
        await first.CreateAsync(conversation);
        id = conversation.Id;
        first.Dispose();

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ConversationData? loaded = await reopened.GetConversationAsync(id);

        Assert.IsNotNull(loaded);
        Assert.AreEqual("Durable", loaded.Name);
        Assert.AreEqual(id, loaded.Id);
        Assert.AreEqual(conversation.CreatedAt, loaded.CreatedAt);
        Assert.AreEqual(conversation.UpdatedAt, loaded.UpdatedAt);
        Assert.AreEqual(1, loaded.Messages.Count);
        Assert.AreEqual(ChatRole.User, loaded.Messages[0].Role);
        Assert.AreEqual("persist me", loaded.Messages[0].Text);
    }
}