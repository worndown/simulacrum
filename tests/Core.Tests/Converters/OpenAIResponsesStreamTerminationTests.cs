using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesStreamTerminationTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "hi")];

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(8)]
    [DataRow(9)]
    public async Task PrematureEof_ThrowsWithContextPreservesDeliveredUpdatesAndDisposesBody(int stage)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(PrematureStream(stage));
        body.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        AssertPrematureUpdates(updates, stage);
        Assert.HasCount(1, handler.Requests);
        Assert.IsTrue(body.Disposed);
    }

    [TestMethod]
    [DataRow("response.completed", false)]
    [DataRow("response.completed", true)]
    [DataRow("response.incomplete", false)]
    [DataRow("response.incomplete", true)]
    public async Task TerminalEventWithoutResponse_IsInsufficientCompletionEvidence(string eventType, bool omitResponse)
    {
        string terminal = omitResponse
            ? JsonSerializer.Serialize(new { type = eventType, sequence_number = 10 })
            : ResponseEvent(eventType, null);
        using HttpResponseMessage reply = SseResponse(PrematureStream(9) + Sse(terminal));
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        AssertPrematureUpdates(updates, 9);
        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task SdkDoneMarker_DoesNotReplaceTerminalResponseOrConsumeTrailingEvents()
    {
        using HttpResponseMessage reply = SseResponse(PrematureStream(9) + "data: [DONE]\n\n"
                                                                         + Sse(ResponseEvent("response.completed", Envelope())) + "data: {invalid\n\n");
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        AssertPrematureUpdates(updates, 9);
        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task DelayedEof_DeliversTextBeforeClosureThenThrowsOnPendingMove()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)), TextDelta("partial")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            ChatResponseUpdate partial = stream.Current;
            AssertPartialUpdates([partial], reasoning: "");
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted, "The next move must wait while the response body is open.");
            body.Complete();

            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => pending.WaitAsync(WaitTimeout));

            AssertPrematureEof(failure, client.ModelInfo);
            AssertPartialUpdates([partial], reasoning: "");
            Assert.IsTrue(body.Disposed);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            body.Complete();
            if (pending is not null && !pending.IsCompleted)
            {
                await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => pending.WaitAsync(WaitTimeout));
            }
        }
    }

    [TestMethod]
    [DataRow("completed", false, "present")]
    [DataRow("completed", false, "null")]
    [DataRow("completed", false, "omitted")]
    [DataRow("completed", true, "present")]
    [DataRow("completed", true, "null")]
    [DataRow("completed", true, "omitted")]
    [DataRow("incomplete", false, "present")]
    [DataRow("incomplete", false, "null")]
    [DataRow("incomplete", false, "omitted")]
    [DataRow("incomplete", true, "present")]
    [DataRow("incomplete", true, "null")]
    [DataRow("incomplete", true, "omitted")]
    public async Task TerminalResponse_ExhaustsNormallyAndPreservesMetadata(string status, bool emptyOutput, string usageShape)
    {
        string envelope = Envelope(status, output: emptyOutput ? "[]" : $"[{TextItem("ok")}]",
            nullUsage: usageShape != "present", incompleteDetails: status == "incomplete" ? IncompleteDetails() : null);
        if (usageShape == "omitted")
        {
            envelope = envelope.Replace("\"usage\":null,", "", StringComparison.Ordinal);
        }

        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
                     + (emptyOutput ? "" : Sse(TextDelta("ok"))) + Sse(ResponseEvent("response." + status, envelope));
        using HttpResponseMessage reply = SseResponse(sse);
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(emptyOutput ? 1 : 2, updates);
        ChatResponseUpdate terminal = updates[^1];
        Assert.AreEqual(status == "incomplete" ? ChatFinishReason.Length : ChatFinishReason.Stop, terminal.FinishReason);
        Assert.HasCount(usageShape == "present" ? 1 : 0, terminal.Contents);
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            Assert.AreEqual(emptyOutput ? "" : "ok", response.Text);
            Assert.AreEqual(terminal.FinishReason, response.FinishReason);
            Assert.AreEqual("resp1", response.ResponseId);
            Assert.AreEqual("test-model", response.ModelId);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
            if (status == "incomplete")
            {
                Assert.AreEqual("max_output_tokens", response.AdditionalProperties!["openai.responses.incomplete_reason"]);
                Assert.IsNotNull(response.AdditionalProperties["openai.responses.incomplete_details"]);
            }

            if (usageShape == "present")
            {
                Assert.AreEqual(10L, response.Usage!.InputTokenCount);
                Assert.AreEqual(2L, response.Usage.OutputTokenCount);
                Assert.AreEqual(12L, response.Usage.TotalTokenCount);
                Assert.AreEqual(0L, response.Usage.CachedInputTokenCount);
                Assert.AreEqual(1L, response.Usage.ReasoningTokenCount);
            }
            else
            {
                Assert.IsNull(response.Usage);
            }
        }

        Assert.IsTrue(updates.All(update => update.Role == ChatRole.Assistant && update.ResponseId == terminal.ResponseId
                                                                              && update.ModelId == terminal.ModelId && update.CreatedAt == terminal.CreatedAt));
        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("response.completed", null)]
    [DataRow("response.completed", "in_progress")]
    [DataRow("response.completed", "queued")]
    [DataRow("response.incomplete", "completed")]
    [DataRow("response.incomplete", null)]
    [DataRow("response.incomplete", "incomplete")]
    public async Task TerminalEvidence_PreservesExistingResponseStatusCompatibility(string eventType, string? status)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(Sse(
            ResponseEvent(eventType, Envelope(status, nullUsage: true))))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(1, updates);
        Assert.AreEqual(status == "incomplete" ? ChatFinishReason.Length : ChatFinishReason.Stop, updates[0].FinishReason);
        Assert.IsEmpty(updates[0].Contents);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EarlyBreakOrExplicitDisposal_ReleasesBodyWithoutEofFailure(bool explicitDisposal)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(ItemDone(FunctionItem(arguments: "{")), ItemDone(SearchItem("web_search"), 1), TextDelta("partial", 2)));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        IAsyncEnumerable<ChatResponseUpdate> enumerable = client.GetStreamingResponseAsync(Messages);

        if (explicitDisposal)
        {
            await using IAsyncEnumerator<ChatResponseUpdate> stream = enumerable.GetAsyncEnumerator();
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
            await stream.DisposeAsync().AsTask().WaitAsync(WaitTimeout);
        }
        else
        {
            await foreach (ChatResponseUpdate update in enumerable)
            {
                updates.Add(update);
                break;
            }
        }

        AssertPartialUpdates(updates, reasoning: "");
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task CancellationDuringPendingRead_PropagatesCancellationAndDisposesBody()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(PrematureStream(9));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        Task collection = Collect(client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates);
        try
        {
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(collection.IsCompleted);
            cancellation.Cancel();
            OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
            Assert.IsTrue(failure.CancellationToken.IsCancellationRequested);
            AssertPrematureUpdates(updates, 9);
            Assert.IsTrue(body.Disposed);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
            if (!collection.IsCompleted)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
            }
        }
    }

    [TestMethod]
    public async Task CancellationAsEofIsReported_TakesPrecedenceOverEofFailure()
    {
        using CancellationTokenSource cancellation = new();
        using CancelOnEofStream body = new(PrematureStream(9), cancellation);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => Collect(
            client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates));

        Assert.IsTrue(body.EofReported);
        Assert.AreEqual(cancellation.Token, failure.CancellationToken);
        AssertPrematureUpdates(updates, 9);
        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("completed", "error")]
    [DataRow("completed", "response.failed")]
    [DataRow("incomplete", "error")]
    [DataRow("incomplete", "response.failed")]
    public async Task ProviderFailureAfterTerminal_PropagatesWithAlreadyDeliveredTerminalUpdate(string status, string failureType)
    {
        string failureEvent = failureType == "error" ? ErrorEvent() : ResponseEvent(failureType, Envelope("failed", Error()));
        using ControlledAnthropicSseStream body = new();
        body.Append(CompleteFor(status) + Sse(failureEvent));
        body.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertFailure(failure, client.ModelInfo);
        AssertLateUpdates(updates, status);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("completed", false)]
    [DataRow("completed", true)]
    [DataRow("incomplete", false)]
    [DataRow("incomplete", true)]
    public async Task ParsingOrTransportFailureAfterTerminal_PropagatesAndDisposesBody(string status, bool transport)
    {
        using ControlledAnthropicSseStream body = new();
        IOException original = new("Late body failure.");
        body.Append(CompleteFor(status) + (transport ? "" : "event: response.completed\ndata: {invalid\n\n"));
        if (transport)
        {
            body.Fail(original);
        }
        else
        {
            body.Complete();
        }

        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        if (transport)
        {
            IOException failure = await Assert.ThrowsExactlyAsync<IOException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
            Assert.AreSame(original, failure);
        }
        else
        {
            await Assert.ThrowsAsync<JsonException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
        }

        AssertLateUpdates(updates, status);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("completed")]
    [DataRow("incomplete")]
    public async Task TerminalResponse_ContinuesReadingUntilBodyCloses(string status)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(CompleteFor(status));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.IsNotNull(stream.Current.FinishReason);
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted, "Terminal responses must not end SDK enumeration early.");
            body.Complete();
            Assert.IsFalse(await pending.WaitAsync(WaitTimeout));
            Assert.IsTrue(body.Disposed);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            body.Complete();
            if (pending is not null && !pending.IsCompleted)
            {
                await pending.WaitAsync(WaitTimeout);
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RepeatedEnumerations_KeepTerminalStateLocal(bool completeFirst)
    {
        Queue<bool> completions = new(completeFirst ? [true, false, true] : [false, true, false]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(completions.Dequeue() ? CompleteStream() : PrematureStream(9))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        IAsyncEnumerable<ChatResponseUpdate> enumerable = client.GetStreamingResponseAsync(Messages);

        for (int i = 0; i < 3; i++)
        {
            List<ChatResponseUpdate> updates = [];
            if (i % 2 == 0 ? completeFirst : !completeFirst)
            {
                await Collect(enumerable, updates);
                AssertLateUpdates(updates, "completed");
            }
            else
            {
                SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(enumerable, updates));
                AssertPrematureEof(failure, client.ModelInfo);
                AssertPrematureUpdates(updates, 9);
            }

            Assert.HasCount(i + 1, handler.Requests);
        }

        Assert.IsEmpty(completions);
    }

    private static string CompleteFor(string status) => Sse(TextDelta("ok"), ResponseEvent("response." + status, Envelope(status)));

    private static void AssertLateUpdates(List<ChatResponseUpdate> updates, string status)
    {
        Assert.HasCount(2, updates);
        Assert.AreEqual("ok", updates[0].Text);
        Assert.AreEqual(status == "incomplete" ? ChatFinishReason.Length : ChatFinishReason.Stop, updates[1].FinishReason);
        Assert.HasCount(1, updates[1].Contents.OfType<UsageContent>());
    }

    // Cancel synchronously at the zero-byte read so the adapter observes cancellation after SDK exhaustion.
    private sealed class CancelOnEofStream(string sse, CancellationTokenSource cancellation)
        : MemoryStream(Encoding.UTF8.GetBytes(sse))
    {
        internal bool EofReported { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = this.Read(buffer.Span);
            if (count == 0)
            {
                this.EofReported = true;
                cancellation.Cancel();
            }

            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}