using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.AnthropicStreamTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class AnthropicStreamTerminationTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    public async Task PrematureEof_ThrowsWithContextAndPreservesOnlyDeliveredUpdates(int stage)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(IncompleteStream(stage));
        body.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        AssertPartialUpdates(updates, stage >= 3 ? "partial" : "");
        Assert.HasCount(stage < 3 ? 0 : stage == 3 ? 1 : 2, updates);
        Assert.HasCount(1, handler.Requests);
        Assert.IsTrue(body.Disposed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PrematureEof_DoesNotEmitPendingToolCallsOrDiagnostics(bool unusableInput)
    {
        string sse = IncompleteStream(4) + Sse(
            """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"call1","name":"lookup","input":{"query":"initial"}}}""");
        if (unusableInput)
        {
            sse += Sse("""{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"query\":"}}""");
        }

        sse += Sse("""{"type":"content_block_stop","index":1}""", MessageDelta);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), updates));

        AssertPartialUpdates(updates, "partial");
        Assert.HasCount(2, updates);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task DelayedEof_DeliversTextBeforeBodyClosesThenThrowsOnPendingMove()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(TextPrefix());
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()).GetAsyncEnumerator();
        Task<bool>? pendingMove = null;
        try
        {
            pendingMove = stream.MoveNextAsync().AsTask();
            Assert.IsTrue(await pendingMove.WaitAsync(WaitTimeout), "Text must arrive while the body is still open.");
            ChatResponseUpdate partial = stream.Current;
            AssertPartialUpdates([partial], "partial");

            pendingMove = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pendingMove.IsCompleted, "The next update must wait for more body data or EOF.");
            body.Complete();
            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => pendingMove.WaitAsync(WaitTimeout));
            AssertPrematureEof(failure, client.ModelInfo);
            AssertPartialUpdates([partial], "partial");
            Assert.IsTrue(body.Disposed);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            body.Complete();
            if (pendingMove is not null && !pendingMove.IsCompleted)
            {
                await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => pendingMove.WaitAsync(WaitTimeout));
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MessageStop_CompletesWithOneTerminalUpdateAndPreservesAggregatedMetadata(bool withDelta)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(CompleteStream(withDelta: withDelta))));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), updates);

        Assert.HasCount(3, updates);
        AssertPartialUpdates(updates[..^1], "ok");
        Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        ChatResponseUpdate terminal = updates[^1];
        Assert.HasCount(1, terminal.Contents);
        Assert.IsInstanceOfType<UsageContent>(terminal.Contents[0]);
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            Assert.AreEqual("ok", response.Text);
            Assert.AreEqual(withDelta ? ChatFinishReason.Stop : (ChatFinishReason?)null, response.FinishReason);
            Assert.AreEqual(response.FinishReason, terminal.FinishReason);
            if (withDelta)
            {
                Assert.AreEqual("end_turn", response.AdditionalProperties!["anthropic.stop_reason"]);
                Assert.AreEqual("end_turn", terminal.AdditionalProperties!["anthropic.stop_reason"]);
            }
            else
            {
                Assert.AreNotEqual(true, response.AdditionalProperties?.ContainsKey("anthropic.stop_reason"));
                Assert.IsNull(terminal.AdditionalProperties);
            }

            Assert.AreEqual("msg1", response.ResponseId);
            Assert.AreEqual("test-model", response.ModelId);
            Assert.IsTrue(response.CreatedAt >= before && response.CreatedAt <= DateTimeOffset.UtcNow);
            Assert.AreEqual(terminal.CreatedAt, response.CreatedAt);
            Assert.AreEqual(35L, response.Usage!.InputTokenCount);
            Assert.AreEqual(withDelta ? 99L : 11L, response.Usage.OutputTokenCount);
            Assert.AreEqual(withDelta ? 134L : 46L, response.Usage.TotalTokenCount);
            Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
            Assert.AreEqual(11L, response.Usage.ReasoningTokenCount);
        }

        Assert.IsTrue(updates.All(update => update.Role == ChatRole.Assistant && update.ResponseId == "msg1" &&
                                            update.ModelId == "test-model" && update.CreatedAt == terminal.CreatedAt));
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EarlyBreakOrExplicitDisposal_ReleasesResponseWithoutPrematureEof(bool explicitDisposal)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(TextPrefix());
        using HttpResponseMessage response = StreamResponse(body);
        TrackingSseContent content = (TrackingSseContent)response.Content;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(response));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        IAsyncEnumerable<ChatResponseUpdate> enumerable = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget());
        List<ChatResponseUpdate> updates = [];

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

        AssertPartialUpdates(updates, "partial");
        Assert.IsTrue(content.Disposed, "Disposing enumeration must release the SDK response content.");
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task CancellationWhileWaitingAfterText_PropagatesOriginalCancellation()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(TextPrefix());
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        using CancellationTokenSource cancellation = new();
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget(), cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
        ChatResponseUpdate partial = stream.Current;
        Task<bool> pendingMove = stream.MoveNextAsync().AsTask();
        try
        {
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pendingMove.IsCompleted);
            cancellation.Cancel();
            OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => pendingMove.WaitAsync(WaitTimeout));
            Assert.AreSame(body.CancellationFailure, failure, "The SDK's linked-token cancellation must propagate unchanged.");
            Assert.IsTrue(failure.CancellationToken.IsCancellationRequested);
            AssertPartialUpdates([partial], "partial");
            Assert.IsTrue(body.Disposed);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
            if (!pendingMove.IsCompleted)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => pendingMove.WaitAsync(WaitTimeout));
            }
        }
    }

    [TestMethod]
    public async Task ReadFailureAfterText_PropagatesOriginalTransportException()
    {
        AnthropicIOException original = new("Body read failed.");
        using ControlledAnthropicSseStream body = new();
        body.Append(TextPrefix());
        body.Fail(original);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        AnthropicIOException failure = await Assert.ThrowsExactlyAsync<AnthropicIOException>(() => Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), updates));

        Assert.AreSame(original, failure);
        AssertPartialUpdates(updates, "partial");
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SdkSseFailure_PropagatesEvenAfterMessageStop(bool afterStop)
    {
        string sse = (afterStop ? CompleteStream("partial") : TextPrefix()) + Sse(SseError);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        AnthropicSseException failure = await Assert.ThrowsExactlyAsync<AnthropicSseException>(() => Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), updates));

        StringAssert.Contains(failure.Message, "Overloaded");
        Assert.AreEqual("partial", string.Concat(updates.Select(update => update.Text)));
        if (afterStop)
        {
            Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        }
        else
        {
            AssertPartialUpdates(updates, "partial");
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task MessageStop_RetainsSourceEnumerationUntilBodyCloses()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(CompleteStream());
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()).GetAsyncEnumerator();
        Task<bool>? pendingMove = null;
        try
        {
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            }

            Assert.HasCount(1, stream.Current.Contents.OfType<UsageContent>());
            pendingMove = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pendingMove.IsCompleted, "message_stop must not short-circuit SDK source enumeration.");
            body.Complete();
            Assert.IsFalse(await pendingMove.WaitAsync(WaitTimeout));
            Assert.IsTrue(body.Disposed);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            body.Complete();
            if (pendingMove is not null && !pendingMove.IsCompleted)
            {
                await pendingMove.WaitAsync(WaitTimeout);
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConsecutiveEnumerations_KeepCompletionStateLocal(bool completeFirst)
    {
        Queue<bool> completions = new(completeFirst ? [true, false, true] : [false, true, false]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(
            completions.Dequeue() ? CompleteStream() : IncompleteStream(5))));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        IAsyncEnumerable<ChatResponseUpdate> enumerable = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget());

        for (int i = 0; i < 3; i++)
        {
            bool complete = i % 2 == 0 ? completeFirst : !completeFirst;
            List<ChatResponseUpdate> updates = [];
            if (complete)
            {
                await Collect(enumerable, updates);
                Assert.HasCount(3, updates);
                Assert.AreEqual(ChatFinishReason.Stop, updates[^1].FinishReason);
                Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<UsageContent>());
            }
            else
            {
                SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(enumerable, updates));
                AssertPrematureEof(failure, client.ModelInfo);
                AssertPartialUpdates(updates, "partial");
            }

            Assert.HasCount(i + 1, handler.Requests, "Every enumeration must issue exactly one request.");
        }

        Assert.IsEmpty(completions);
    }
}