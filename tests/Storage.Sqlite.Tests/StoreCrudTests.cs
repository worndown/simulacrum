using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreCrudTests : SqliteStoreTestBase
{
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
        Assert.IsTrue(loaded.IsFavorite);
        Assert.IsFalse(loaded.IsArchived);
        Assert.AreEqual(2, loaded.Messages.Count);
        Assert.AreEqual(ChatRole.User, loaded.Messages[0].Role);
        Assert.AreEqual("hello", loaded.Messages[0].Text);
        Assert.AreEqual(ChatRole.Assistant, loaded.Messages[1].Role);
        Assert.AreEqual("hi there", loaded.Messages[1].Text);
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
            new FunctionCallContent("call-1", "search", new Dictionary<string, object?> { ["q"] = "cats" }),
        });
        assistant.WithId(messageId);

        ChatMessage tool = new(ChatRole.Tool, new List<AIContent>
        {
            new FunctionResultContent("call-1", "result text"),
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
        FunctionCallContent call = (FunctionCallContent)reloadedAssistant.Contents[1];
        Assert.AreEqual("search", call.Name);
        Assert.AreEqual("call-1", call.CallId);

        FunctionResultContent result = (FunctionResultContent)loaded.Messages[2].Contents[0];
        Assert.AreEqual("call-1", result.CallId);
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
        Conversation conversation = this.NewConversation(isFavorite: false, isArchived: false);
        await store.CreateAsync(conversation);

        ConversationMetadata meta = (await store.GetConversationMetadataAsync(conversation.Id))!;
        await store.UpdateFlagsAsync(conversation.Id, isFavorite: true, isArchived: null, meta.UpdatedAt);

        ConversationMetadata updated = (await store.GetConversationMetadataAsync(conversation.Id))!;
        Assert.IsTrue(updated.IsFavorite);
        Assert.IsFalse(updated.IsArchived);
    }

    [TestMethod]
    public async Task DeleteAsync_RemovesConversationAndMessages()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(messages: [Build.User("doomed")]);
        await store.CreateAsync(conversation);
        ConversationMetadata meta = (await store.GetConversationMetadataAsync(conversation.Id))!;

        await store.DeleteAsync(conversation.Id, meta.UpdatedAt);

        Assert.IsNull(await store.GetConversationAsync(conversation.Id));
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

        SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ConversationData? loaded = await reopened.GetConversationAsync(id);

        Assert.IsNotNull(loaded);
        Assert.AreEqual("Durable", loaded.Name);
        Assert.AreEqual(1, loaded.Messages.Count);
    }
}
