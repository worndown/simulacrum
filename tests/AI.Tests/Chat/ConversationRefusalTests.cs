using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.OpenAIResponsesTestSupport;

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationRefusalTests
{
    private const string Refusal = "  Не могу помочь 🧪\t\r\n  ";

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CompletedRefusal_CommitsNativeContentAndReplaysItWithoutInvokingTools(bool streaming, bool streamingFollowUp)
    {
        Queue<HttpResponseMessage> replies = new([
            streaming ? SseResponse(RefusalStream(Refusal)) : ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{RefusalItem(Refusal)}]")),
            streamingFollowUp ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("ok")}]"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        int invoked = 0;
        AIFunction tool = AIFunctionFactory.Create(() => { invoked++; return "tool result"; }, "echo");
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));

        if (streaming) await Collect(conversation.CompleteStreamingAsync(Chat.User("question"), Tools.With(tool)), updates);
        else
        {
            IReadOnlyList<ChatResponse> returned = await conversation.CompleteAsync(Chat.User("question"), Tools.With(tool));
            Assert.AreSame(returned, conversation.LastTurnResponses);
        }

        Assert.HasCount(2, conversation.Messages);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.AreSame(response.Messages.Single(), conversation.Messages[^1]);
        ErrorContent error = (ErrorContent)conversation.Messages[^1].Contents.Single();
        Assert.AreEqual(Refusal, error.Message);
        Assert.IsNotNull(error.RawRepresentation);
        if (streaming) Assert.AreSame(error, updates.SelectMany(update => update.Contents).OfType<ErrorContent>().Single());
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        Assert.AreEqual(0, invoked);
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        time.Advance(TimeSpan.FromMinutes(1));

        if (streamingFollowUp) await Collect(conversation.CompleteStreamingAsync(Chat.User("follow up"), Tools.With(tool)), []);
        else await conversation.CompleteAsync(Chat.User("follow up"), Tools.With(tool));

        Assert.HasCount(4, conversation.Messages);
        Assert.AreSame(error, conversation.Messages[1].Contents.Single());
        Assert.AreEqual("ok", conversation.LastTurnResponses.Single().Text);
        Assert.HasCount(2, handler.Requests);
        AssertRefusalReplay(handler.Requests[1].Body!, "follow up", Refusal);
        Assert.AreEqual(0, invoked);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow("response.failed", false)]
    [DataRow("response.failed", true)]
    [DataRow("error", false)]
    [DataRow("error", true)]
    public async Task ProviderFailureAroundRefusalCompletion_RetainsCallerUpdatesAndRollsBackHistory(string eventType, bool afterItem)
    {
        string failureEvent = eventType == "error" ? ErrorEvent() : ResponseEvent(eventType, Envelope("failed", Error()));
        string failedStream = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
            + RefusalPrelude(Refusal) + (afterItem ? Sse(ItemDone(RefusalItem(Refusal))) : "")
            + Sse(failureEvent, ItemDone(RefusalItem(Refusal)), ResponseEvent("response.completed", Envelope()));
        Queue<string> streams = new([CompleteStream("baseline answer"), failedStream, CompleteStream("recovered answer")]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        time.Advance(TimeSpan.FromMinutes(1));
        await Collect(conversation.CompleteStreamingAsync(Chat.User("baseline question")), []);
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(
            () => Collect(conversation.CompleteStreamingAsync(Chat.User("failed question")), updates));

        AssertFailure(failure, client.ModelInfo);
        Assert.HasCount(afterItem ? 1 : 0, updates);
        if (afterItem)
        {
            ErrorContent error = (ErrorContent)updates.Single().Contents.Single();
            Assert.AreEqual(Refusal, error.Message);
            Assert.IsNotNull(error.RawRepresentation);
        }
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
        Assert.AreSame(priorResponses, conversation.LastTurnResponses);
        Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
        time.Advance(TimeSpan.FromMinutes(1));

        await Collect(conversation.CompleteStreamingAsync(Chat.User("recovery question")), []);

        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
        Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(3, handler.Requests);
        string request = handler.Requests[2].Body!;
        AssertRefusalReplay(request, "recovery question");
        StringAssert.Contains(request, "baseline question");
        StringAssert.Contains(request, "baseline answer");
        Assert.IsFalse(request.Contains("failed question", StringComparison.Ordinal));
        Assert.IsEmpty(streams);
    }
}
