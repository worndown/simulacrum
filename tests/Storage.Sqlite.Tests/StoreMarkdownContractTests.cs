using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreMarkdownContractTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task Codec_RoundTripsSqliteDurableContentAfterReopen()
    {
        string path = this.NewDbPath();
        Conversation conversation = this.NewConversation(name: "Durable", path: "/Original/東京", isFavorite: true, isArchived: true,
            messages: [new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 0, 128, 255 }, "image/png") { Name = "image.png" }]),
                new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("Reason") { ProtectedData = "protected" },
                    new FunctionCallContent("correlation", "lookup", new Dictionary<string, object?> { ["opaque"] = new { value = 42 } })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("correlation", "Readable result")])
                { AdditionalProperties = new AdditionalPropertiesDictionary { ["application.replay"] = new { payload = "opaque" } } }]);
        using (SqliteConversationStore store = await this.CreateStoreAsync(path))
        {
            await store.CreateAsync(conversation);
        }
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ConversationData stored = (await reopened.GetConversationAsync(conversation.Id))!;

        ConversationData decoded = ConversationMarkdownCodec.Decode(ConversationMarkdownCodec.Encode(stored));

        Assert.AreEqual(JsonSerializer.Serialize(stored, AIJsonUtilities.DefaultOptions), JsonSerializer.Serialize(decoded, AIJsonUtilities.DefaultOptions));
        Assert.AreEqual(3, decoded.Messages.Count);
        Assert.IsTrue(decoded.Messages.All(m => Guid.TryParse(m.MessageId, out _)));
        Assert.AreEqual("/Original/東京", decoded.Path);
    }

    [TestMethod]
    public async Task PhaseOne_RequiredEntryPointsFailExplicitlyWithoutMutatingTheStore()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        IConversationStore contract = store;
        Conversation conversation = this.NewConversation(messages: [Build.User("Keep me")]);
        await store.CreateAsync(conversation);

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => contract.ExportStoreAsync("unused", true, false));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => contract.ImportStoreAsync("unused"));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => contract.ExportConversationAsync(conversation.Id, "unused.md"));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => contract.ImportConversationAsync("unused.md"));
        Assert.AreEqual("Keep me", (await store.GetConversationAsync(conversation.Id))!.Messages.Single().Text);
    }
}
