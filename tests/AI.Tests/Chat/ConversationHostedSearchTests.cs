using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesHostedSearchTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationHostedSearchTests
{
    public static IEnumerable<object?[]> TurnCases()
    {
        foreach (string type in SearchTypes)
        foreach (string status in new[] { "failed", "in_progress" })
        foreach (bool streaming in new[] { false, true })
        foreach (bool followUp in new[] { false, true })
        foreach (bool text in new[] { false, true })
            yield return [type, status, streaming, followUp, text];
    }

    [TestMethod]
    [DynamicData(nameof(TurnCases))]
    public async Task SearchDiagnostic_CommitsTurnWithoutRetryAndIsOmittedOnFollowUp(string type, string status, bool streaming, bool followUp, bool text)
    {
        string[] items = text ? [TextItem(Answer), SearchItem(type, status)] : [SearchItem(type, status)];
        string envelope = Envelope(output: $"[{string.Join(',', items)}]", nullUsage: !text);
        Queue<HttpResponseMessage> replies = new([SearchReply(streaming, envelope, items),
            SearchReply(followUp, Envelope(output: $"[{TextItem("ok")}]"), TextItem("ok"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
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
        Assert.AreEqual(text ? Answer : "", response.Text);
        ErrorContent diagnostic = response.Messages.Single().Contents.OfType<ErrorContent>().Single();
        object raw = diagnostic.RawRepresentation!;
        AssertSearch(diagnostic, type, status);
        if (streaming) Assert.AreSame(diagnostic, updates.SelectMany(update => update.Contents).OfType<ErrorContent>().Single());
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        if (text) Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        else Assert.IsNull(response.Usage);
        Assert.AreEqual(0, invoked);
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        time.Advance(TimeSpan.FromMinutes(1));

        if (followUp) await Collect(conversation.CompleteStreamingAsync(Chat.User("follow up")), []);
        else await conversation.CompleteAsync(Chat.User("follow up"));

        AssertSearchReplay(handler.Requests[1].Body!, text ? Answer : null);
        Assert.AreSame(diagnostic, conversation.Messages[1].Contents.OfType<ErrorContent>().Single());
        Assert.AreSame(raw, diagnostic.RawRepresentation);
        AssertSearch(diagnostic, type, status);
        Assert.HasCount(4, conversation.Messages);
        Assert.AreEqual("ok", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.AreEqual(0, invoked);
        Assert.HasCount(2, handler.Requests);
        Assert.IsEmpty(replies);
    }

    public static IEnumerable<object?[]> ToolCases()
    {
        foreach (string type in SearchTypes)
        foreach (bool streaming in new[] { false, true })
        foreach (string reason in new[] { "completed", "content_filter" })
            yield return [type, streaming, reason];
    }

    [TestMethod]
    [DynamicData(nameof(ToolCases))]
    public async Task MixedCalls_RemainAutomaticForNonStreamingAndManualForStreaming(string type, bool streaming, string reason)
    {
        string[] items = [TextItem(Answer), SearchItem(type), FunctionItem()];
        string envelope = Envelope(reason == "completed" ? "completed" : "incomplete", output: $"[{string.Join(',', items)}]",
            incompleteDetails: reason == "completed" ? null : IncompleteDetails(reason));
        Queue<HttpResponseMessage> replies = new([SearchReply(streaming, envelope, items)]);
        if (!streaming) replies.Enqueue(ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("final")}]")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        int invoked = 0;
        AIFunction tool = AIFunctionFactory.Create(() => { invoked++; return "tool result"; }, "echo");
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));

        if (streaming) await Collect(conversation.CompleteStreamingAsync(Chat.User("question"), Tools.With(tool)), updates);
        else await conversation.CompleteAsync(Chat.User("question"), Tools.With(tool));

        ChatResponse first = conversation.LastTurnResponses[0];
        Assert.AreEqual(reason == "completed" ? ChatFinishReason.ToolCalls : ChatFinishReason.ContentFilter, first.FinishReason);
        Assert.AreEqual(Answer, first.Text);
        Assert.AreSame(first.Messages.Single(), conversation.Messages[1]);
        AssertSearch(first.Messages.Single().Contents.OfType<ErrorContent>().Single(), type, "failed");
        FunctionCallContent call = first.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.IsNotNull(call.RawRepresentation);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        if (streaming)
        {
            Assert.AreEqual(0, invoked);
            Assert.HasCount(1, handler.Requests);
            Assert.HasCount(2, conversation.Messages);
            Assert.HasCount(1, conversation.LastTurnResponses);
            StreamingFunctionCallAccumulator accumulator = new();
            foreach (ChatResponseUpdate update in updates) accumulator.Add(update);
            Assert.AreSame(call, accumulator.Calls.Single());
        }
        else
        {
            Assert.AreEqual(1, invoked);
            Assert.HasCount(2, handler.Requests);
            Assert.HasCount(4, conversation.Messages);
            Assert.HasCount(2, conversation.LastTurnResponses);
            Assert.AreEqual("final", conversation.LastTurnResponses[1].Text);
            AssertSearchReplay(handler.Requests[1].Body!, Answer, true);
        }
        Assert.IsEmpty(replies);
    }

    public static IEnumerable<object?[]> FailureCases()
    {
        foreach (string type in SearchTypes)
        foreach (string eventType in new[] { "error", "response.failed", "response.completed", "response.incomplete" })
        foreach (bool late in new[] { false, true })
            yield return [type, eventType, late];
    }

    [TestMethod]
    [DynamicData(nameof(FailureCases))]
    public async Task ProviderFailure_RollsBackConversationAndRetainsAlreadyYieldedSearchOutcomes(string type, string eventType, bool late)
    {
        string failureEvent = eventType == "error" ? ErrorEvent()
            : ResponseEvent(eventType, Envelope(eventType == "response.failed" ? "failed" : "incomplete", Error()));
        string failedStream = Prefix() + Sse(ItemDone(SearchItem(type), 1))
            + (late ? Sse(ResponseEvent("response.completed", Envelope())) : "") + Sse(failureEvent);
        Queue<string> streams = new([CompleteStream("baseline answer"), failedStream, CompleteStream("recovered")]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await Collect(conversation.CompleteStreamingAsync(Chat.User("baseline question")), []);
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(
            () => Collect(conversation.CompleteStreamingAsync(Chat.User("failed question")), updates));

        AssertFailure(failure, client.ModelInfo);
        AssertPartialUpdates(late ? updates.SkipLast(1).ToList() : updates);
        ErrorContent[] diagnostics = updates.SelectMany(update => update.Contents).OfType<ErrorContent>().ToArray();
        Assert.HasCount(late ? 1 : 0, diagnostics);
        if (late) AssertSearch(diagnostics[0], type, "failed");
        AssertRollback(conversation, priorMessages, priorResponses, priorUpdatedAt);
        await Collect(conversation.CompleteStreamingAsync(Chat.User("recovery question")), []);
        Assert.AreEqual("recovered", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.IsFalse(handler.Requests[2].Body!.Contains("failed question", StringComparison.Ordinal));
        Assert.IsEmpty(streams);
    }

    [TestMethod]
    [DataRow("web_search", false)]
    [DataRow("web_search", true)]
    [DataRow("file_search", false)]
    [DataRow("file_search", true)]
    public async Task InterruptedStreaming_DiscardsBufferedSearchAndRollsBackTurn(string type, bool cancel)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(ItemDone(SearchItem(type)), TextDelta("marker", 1)));
        Queue<HttpResponseMessage> replies = new([SseResponse(CompleteStream("baseline answer")), StreamResponse(body)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await Collect(conversation.CompleteStreamingAsync(Chat.User("baseline question")), []);
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        await using (IAsyncEnumerator<ChatResponseUpdate> enumerator = conversation.CompleteStreamingAsync(Chat.User("failed question"),
            cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            Assert.IsTrue(await enumerator.MoveNextAsync());
            Assert.AreEqual("marker", enumerator.Current.Text);
            Assert.IsNull(enumerator.Current.FinishReason);
            Assert.IsEmpty(enumerator.Current.Contents.OfType<ErrorContent>());
            if (cancel)
            {
                Task<bool> next = enumerator.MoveNextAsync().AsTask();
                try { await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
                finally { cancellation.Cancel(); }
                await Assert.ThrowsAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }
        AssertRollback(conversation, priorMessages, priorResponses, priorUpdatedAt);
        Assert.IsTrue(body.Disposed);
        Assert.IsEmpty(replies);
    }

    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static void AssertRollback(Conversation conversation, ChatMessage[] messages, IReadOnlyList<ChatResponse> responses, DateTimeOffset updatedAt)
    {
        CollectionAssert.AreEqual(messages, conversation.Messages.ToArray());
        Assert.AreSame(responses, conversation.LastTurnResponses);
        Assert.AreEqual(updatedAt, conversation.UpdatedAt);
    }
}
