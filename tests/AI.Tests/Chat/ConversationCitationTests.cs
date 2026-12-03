using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using OpenAI.Responses;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.OpenAIResponsesTestSupport;
using static Simulacrum.AI.Tests.Utilities.OpenAIResponsesCitationTestSupport;

#pragma warning disable OPENAI001

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationCitationTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CompletedCitations_CommitNativeContentAndReplayThroughAllPaths(bool streaming, bool followUpStreaming)
    {
        Queue<HttpResponseMessage> replies = new([
            streaming ? SseResponse(CitationStream()) : ScriptedHttpHandler.JsonResponse(CitationEnvelope()),
            followUpStreaming ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("ok")}]"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));
        if (streaming) await Collect(conversation.CompleteStreamingAsync(new(ChatRole.User, "question")), updates);
        else
        {
            IReadOnlyList<ChatResponse> returned = await conversation.CompleteAsync(new(ChatRole.User, "question"));
            Assert.AreSame(returned, conversation.LastTurnResponses);
        }

        Assert.HasCount(2, conversation.Messages);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        TextContent[] texts = conversation.Messages[1].Contents.OfType<TextContent>().ToArray();
        Assert.HasCount(6, texts);
        foreach (TextContent text in texts)
        {
            ResponseContentPart native = (ResponseContentPart)text.RawRepresentation!;
            Assert.AreEqual(text.Text, native.Text);
            for (int i = 0; i < native.OutputTextAnnotations.Count; i++)
                Assert.AreSame(native.OutputTextAnnotations[i], text.Annotations![i].RawRepresentation);
            if (streaming) Assert.IsTrue(updates.SelectMany(update => update.Contents).Any(content => ReferenceEquals(content.RawRepresentation, native)));
        }
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        time.Advance(TimeSpan.FromMinutes(1));

        if (followUpStreaming) await Collect(conversation.CompleteStreamingAsync(new(ChatRole.User, "follow up")), []);
        else await conversation.CompleteAsync(new(ChatRole.User, "follow up"));

        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(texts, conversation.Messages[1].Contents.OfType<TextContent>().ToArray());
        Assert.AreEqual("ok", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        AssertCitationReplay(handler.Requests[1].Body!);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow("error", false)]
    [DataRow("error", true)]
    [DataRow("response.failed", false)]
    [DataRow("response.failed", true)]
    [DataRow("late", true)]
    public async Task FailureAroundCitationCompletion_RollsBackAndRecoversWithPriorCitations(string failureKind, bool afterCompletion)
    {
        string failureEvent = failureKind == "response.failed" ? ResponseEvent("response.failed", Envelope("failed", Error())) : ErrorEvent();
        string failedStream = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)), TextDelta(CitedText))
            + (afterCompletion ? Sse(ItemDone(Items()[0])) : "")
            + (failureKind == "late" ? Sse(ResponseEvent("response.completed", Envelope())) : "")
            + Sse(failureEvent);
        Queue<string> streams = new([CitationStream(), failedStream, CompleteStream("recovered")]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await Collect(conversation.CompleteStreamingAsync(new(ChatRole.User, "baseline")), []);
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(
            () => Collect(conversation.CompleteStreamingAsync(new(ChatRole.User, "failed question")), updates));

        AssertFailure(failure, client.ModelInfo);
        Assert.AreEqual(afterCompletion ? 5 : 0, updates.SelectMany(update => update.Contents).OfType<TextContent>()
            .Count(text => text.RawRepresentation is ResponseContentPart));
        AssertRollback(conversation, priorMessages, priorResponses, priorUpdatedAt);
        await Collect(conversation.CompleteStreamingAsync(new(ChatRole.User, "recovery")), []);
        AssertCitationReplay(handler.Requests[2].Body!);
        Assert.IsFalse(handler.Requests[2].Body!.Contains("failed question", StringComparison.Ordinal));
        Assert.AreEqual("recovered", conversation.LastTurnResponses.Single().Text);
        Assert.IsEmpty(streams);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task InterruptedCitationStream_RollsBackAndDisposesBeforeOrAfterCompletion(bool cancel, bool afterCompletion)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
            + (afterCompletion ? Sse(ItemDone(Items()[0])) : "") + Sse(TextDelta("marker", outputIndex: 3)));
        Queue<HttpResponseMessage> replies = new([SseResponse(CitationStream()), StreamResponse(body), SseResponse(CompleteStream("recovered"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await Collect(conversation.CompleteStreamingAsync(new(ChatRole.User, "baseline")), []);
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        await using (IAsyncEnumerator<ChatResponseUpdate> enumerator = conversation.CompleteStreamingAsync(new(ChatRole.User, "interrupted"),
            cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            Assert.IsTrue(await enumerator.MoveNextAsync());
            if (afterCompletion)
            {
                Assert.AreEqual(5, enumerator.Current.Contents.OfType<TextContent>().Count(text => text.RawRepresentation is ResponseContentPart));
                Assert.IsTrue(await enumerator.MoveNextAsync());
            }
            Assert.AreEqual("marker", enumerator.Current.Text);
            if (cancel)
            {
                Task<bool> next = enumerator.MoveNextAsync().AsTask();
                try { await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
                finally { cancellation.Cancel(); }
                await Assert.ThrowsAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }
        Assert.IsTrue(body.Disposed);
        AssertRollback(conversation, priorMessages, priorResponses, priorUpdatedAt);
        await Collect(conversation.CompleteStreamingAsync(new(ChatRole.User, "recovery")), []);
        AssertCitationReplay(handler.Requests[2].Body!);
        Assert.IsFalse(handler.Requests[2].Body!.Contains("interrupted", StringComparison.Ordinal));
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
