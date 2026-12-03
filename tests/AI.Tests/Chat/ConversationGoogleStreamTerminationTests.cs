using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Converters.GoogleInteractionsStreamTerminationTests;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleStreamTerminationTests
{
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, false, false)]
    [DataRow(true, false, true)]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    public async Task InterruptedTurn_RetainsPriorStateAndRecoveryReplaysOnlyCompletedHistory(
        bool populated, bool autoInvokeTools, bool streamingRecovery)
    {
        Queue<HttpResponseMessage> replies = new();
        if (populated) replies.Enqueue(ScriptedHttpHandler.JsonResponse(Envelope(TextCandidate("baseline answer", "STOP"), usage: Usage())));
        replies.Enqueue(EventStream(Envelope(TextCandidate("partial"), usage: Usage())));
        string recovery = Envelope(TextCandidate("recovered answer", "STOP"), usage: Usage());
        replies.Enqueue(streamingRecovery ? EventStream(recovery) : ScriptedHttpHandler.JsonResponse(recovery));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using var client = GoogleTestSupport.ChatClient(handler);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = autoInvokeTools };
        if (populated) await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("baseline question"));
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        UsageDetails? priorUsage = priorResponses.SingleOrDefault()?.Usage;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(
            () => Collect(conversation.CompleteStreamingAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("failed question")), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
        for (int i = 0; i < priorMessages.Length; i++) Assert.AreSame(priorMessages[i], conversation.Messages[i]);
        Assert.AreSame(priorResponses, conversation.LastTurnResponses);
        Assert.AreSame(priorUsage, conversation.LastTurnResponses.SingleOrDefault()?.Usage);
        Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
        Assert.AreEqual("partial", updates.Single().Text);
        AssertDelivered(updates);
        Assert.HasCount(populated ? 2 : 1, handler.Requests);
        time.Advance(TimeSpan.FromMinutes(1));

        if (streamingRecovery) await Collect(conversation.CompleteStreamingAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("recovery question")), []);
        else await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("recovery question"));

        Assert.HasCount(priorMessages.Length + 2, conversation.Messages);
        for (int i = 0; i < priorMessages.Length; i++) Assert.AreSame(priorMessages[i], conversation.Messages[i]);
        Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
        AssertUsage(conversation.LastTurnResponses.Single().Usage);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(populated ? 3 : 2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[^1].Body!);
        JsonElement[] contents = request.RootElement.GetProperty("contents").EnumerateArray().ToArray();
        Assert.HasCount(populated ? 3 : 1, contents);
        if (populated)
        {
            AssertContent(contents[0], "user", "baseline question");
            AssertContent(contents[1], "model", "baseline answer");
        }
        AssertContent(contents[^1], "user", "recovery question");
        Assert.IsEmpty(replies);
    }

    private static void AssertContent(JsonElement content, string role, string text)
    {
        Assert.AreEqual(role, content.GetProperty("role").GetString());
        Assert.AreEqual(text, string.Concat(content.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("text").GetString())));
    }
}
