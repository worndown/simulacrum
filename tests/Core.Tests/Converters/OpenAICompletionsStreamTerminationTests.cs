using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAICompletionsStreamTerminationTests
{
    private const string PrematureEofMessage = "OpenAI Chat Completions stream ended before receiving a finish reason.";
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "question")];

    [TestMethod]
    public async Task ReportedReproduction_PartialTextThenEofThrowsWithoutFinalUpdate()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial")));
        body.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        Assert.HasCount(1, updates);
        Assert.AreEqual("partial", updates[0].Text);
        AssertDeliveredUpdates(updates);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("empty", false)]
    [DataRow("empty", true)]
    [DataRow("role", false)]
    [DataRow("role", true)]
    [DataRow("reasoning", false)]
    [DataRow("reasoning", true)]
    [DataRow("refusal", false)]
    [DataRow("refusal", true)]
    [DataRow("tool", false)]
    [DataRow("tool", true)]
    [DataRow("unusable tool", false)]
    [DataRow("unusable tool", true)]
    [DataRow("usage", false)]
    [DataRow("usage", true)]
    [DataRow("mixed", false)]
    [DataRow("mixed", true)]
    [DataRow("text", false)]
    [DataRow("text", true)]
    public async Task MissingFinishReason_RejectsEveryContentShapeWithoutFlushingBuffers(string shape, bool withDone)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(PrematureStream(shape) + (withDone ? Done : ""));
        body.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        Assert.AreEqual(shape is "text" or "mixed" ? "partial" : "", string.Concat(updates.Select(update => update.Text)));
        Assert.AreEqual(shape is "reasoning" or "mixed" ? "thinking" : "",
            string.Concat(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.HasCount(shape == "mixed" ? 2 : shape is "text" or "reasoning" ? 1 : 0, updates);
        AssertDeliveredUpdates(updates);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SdkDoneMarker_StopsBeforeTrailingFinishEvidenceOrParsingFailure(bool finishBeforeDone)
    {
        using MemoryStream body = new(Encoding.UTF8.GetBytes(Sse(Chunk(text: "partial"))
                                                             + (finishBeforeDone ? Sse(Chunk(finishReason: "stop")) : "") + Done
                                                             + Sse(Chunk(finishReason: "stop"), UsageChunk()) + "data: {invalid\n\n"));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        if (finishBeforeDone)
        {
            await Collect(client.GetStreamingResponseAsync(Messages), updates);
            Assert.HasCount(2, updates);
            Assert.AreEqual(ChatFinishReason.Stop, updates[^1].FinishReason);
            AssertUsage(updates[^1].Contents.OfType<UsageContent>().Single().Details, false);
        }
        else
        {
            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
            AssertPrematureEof(failure, client.ModelInfo);
            Assert.HasCount(1, updates);
            AssertDeliveredUpdates(updates);
        }

        Assert.AreEqual("partial", updates[0].Text);
        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task DelayedEof_DeliversPartialTextThenFailsOnlyWhenBodyCloses()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            ChatResponseUpdate partial = stream.Current;
            Assert.AreEqual("partial", partial.Text);
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted);
            Assert.IsFalse(body.Disposed);

            body.Complete();

            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => pending.WaitAsync(WaitTimeout));
            AssertPrematureEof(failure, client.ModelInfo);
            AssertDeliveredUpdates([partial]);
            Assert.IsTrue(body.Disposed);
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
    [DataRow("stop", false)]
    [DataRow("stop", true)]
    [DataRow("tool_calls", false)]
    [DataRow("tool_calls", true)]
    [DataRow("length", false)]
    [DataRow("length", true)]
    [DataRow("content_filter", false)]
    [DataRow("content_filter", true)]
    public async Task FinishWithoutDone_PreservesMixedContentOrderingMetadataAndBothAggregations(string reason, bool withUsage)
    {
        string sse = Sse(Chunk(text: " first ", reasoning: "sec", refusal: "Cannot ", toolCalls: ToolCall),
                         Chunk(text: "last\r\n", reasoning: "ret", refusal: "assist.\r\n", finishReason: reason), Chunk())
                     + (withUsage ? Sse(UsageChunk()) : "");
        using MemoryStream body = new(Encoding.UTF8.GetBytes(sse));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(5, updates);
        CollectionAssert.AreEqual(new[] { "sec", " first ", "ret", "last\r\n" }, updates.Take(4)
            .Select(update => update.Contents.Single() switch { TextReasoningContent reasoning => reasoning.Text, TextContent text => text.Text, _ => null }).ToArray());
        AssertDeliveredUpdates(updates.Take(4).ToList());
        Assert.HasCount(1, updates.Where(update => update.FinishReason is not null));
        ChatResponseUpdate final = updates[^1];
        Assert.AreEqual(new ChatFinishReason(reason), final.FinishReason);
        AssertUsage(final.Contents.OfType<UsageContent>().Single().Details, withUsage);
        bool toolsAllowed = reason is "stop" or "tool_calls";
        CollectionAssert.AreEqual(toolsAllowed ? new[] { typeof(FunctionCallContent), typeof(ErrorContent), typeof(UsageContent) }
            : reason == "length" ? new[] { typeof(ErrorContent), typeof(ErrorContent), typeof(UsageContent) }
            : new[] { typeof(ErrorContent), typeof(UsageContent) }, final.Contents.Select(content => content.GetType()).ToArray());
        AssertRefusal(final.Contents.OfType<ErrorContent>().Last(), "Cannot assist.\r\n");
        if (reason == "length")
        {
            Assert.AreEqual("Token limit exceeded.", final.Contents.OfType<ErrorContent>().First().Message);
        }

        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            ChatMessage message = response.Messages.Single();
            Assert.AreEqual(" first last\r\n", response.Text);
            Assert.AreEqual("secret", message.ReasoningText);
            Assert.AreEqual(ChatRole.Assistant, message.Role);
            Assert.AreEqual(final.FinishReason, response.FinishReason);
            Assert.AreEqual("chat1", response.ResponseId);
            Assert.AreEqual("test-model", response.ModelId);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
            Assert.AreEqual(response.CreatedAt, message.CreatedAt);
            AssertUsage(response.Usage, withUsage);
            AssertRefusal(message.Contents.OfType<ErrorContent>().Last(), "Cannot assist.\r\n");
            Assert.HasCount(toolsAllowed ? 1 : 0, message.Contents.OfType<FunctionCallContent>());
            if (toolsAllowed)
            {
                FunctionCallContent call = message.Contents.OfType<FunctionCallContent>().Single();
                Assert.AreEqual("call1", call.CallId);
                Assert.AreEqual("echo", call.Name);
                Assert.AreEqual(42d, call.Arguments!["value"]);
            }
        }

        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    [DataRow("length")]
    [DataRow("content_filter")]
    public async Task ValidFinish_WaitsForTrailingUsageAndSuccessfulExhaustion(string reason)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial"), Chunk(finishReason: reason)));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.AreEqual("partial", stream.Current.Text);
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted);
            Assert.IsFalse(body.Disposed);

            body.Append(Sse(UsageChunk()));
            body.Complete();

            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            Assert.AreEqual(new ChatFinishReason(reason), stream.Current.FinishReason);
            AssertUsage(stream.Current.Contents.OfType<UsageContent>().Single().Details);
            Assert.IsFalse(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.IsTrue(body.Disposed);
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
    [DataRow(false, "transport")]
    [DataRow(true, "transport")]
    [DataRow(false, "parsing")]
    [DataRow(true, "parsing")]
    [DataRow(false, "cancellation")]
    [DataRow(true, "cancellation")]
    public async Task InterruptedRead_PropagatesOriginalFailureBeforeOrAfterFinish(bool withFinish, string interruption)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial", refusal: "Cannot assist.", toolCalls: ToolCall))
                    + (withFinish ? Sse(Chunk(finishReason: "stop")) : "") + Sse(UsageChunk()));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        Task collection = Collect(client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates);
        IOException original = new("transport interrupted");
        try
        {
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(collection.IsCompleted);
            if (interruption == "cancellation")
            {
                cancellation.Cancel();
            }
            else if (interruption == "parsing")
            {
                body.Append("data: {invalid\n\n");
                body.Complete();
            }
            else
            {
                body.Fail(original);
            }

            if (interruption == "cancellation")
            {
                OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
                Assert.IsNotNull(body.CancellationFailure);
                Assert.IsTrue(failure.CancellationToken.IsCancellationRequested);
            }
            else if (interruption == "parsing")
            {
                await Assert.ThrowsAsync<JsonException>(() => collection.WaitAsync(WaitTimeout));
            }
            else
            {
                Assert.AreSame(original, await Assert.ThrowsExactlyAsync<IOException>(() => collection.WaitAsync(WaitTimeout)));
            }

            Assert.HasCount(1, updates);
            Assert.AreEqual("partial", updates[0].Text);
            AssertDeliveredUpdates(updates);
            Assert.IsTrue(body.Disposed);
        }
        finally
        {
            cancellation.Cancel();
            body.Complete();
            if (!collection.IsCompleted)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
            }
        }
    }

    [TestMethod]
    public async Task CancellationAsEofIsReported_TakesPrecedenceOverPrematureEof()
    {
        using CancellationTokenSource cancellation = new();
        using CancelOnEofStream body = new(PrematureStream("mixed"), cancellation);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => Collect(client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates));

        Assert.IsTrue(body.EofReported);
        Assert.AreEqual(cancellation.Token, failure.CancellationToken);
        Assert.HasCount(2, updates);
        AssertDeliveredUpdates(updates);
        Assert.IsFalse(body.CanRead);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EarlyBreakOrExplicitDisposal_ReleasesResourcesWithoutEofFailure(bool explicitDisposal)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(refusal: "Cannot assist.", toolCalls: ToolFragment(id: "call1", name: "echo", arguments: "{")),
            UsageChunk(), Chunk(text: "partial")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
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

        Assert.HasCount(1, updates);
        Assert.AreEqual("partial", updates[0].Text);
        AssertDeliveredUpdates(updates);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DisposalFailure_PropagatesBeforeEofGuardOrFinalUpdate(bool withFinish)
    {
        IOException original = new("body disposal failed");
        using DisposeFailureStream body = new(Sse(Chunk(text: "partial"))
                                              + (withFinish ? Sse(Chunk(finishReason: "stop")) : ""), original);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        IOException failure = await Assert.ThrowsExactlyAsync<IOException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        Assert.AreSame(original, failure);
        Assert.HasCount(1, updates);
        AssertDeliveredUpdates(updates);
        Assert.IsTrue(body.Disposed);
        Assert.IsFalse(body.CanRead);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RepeatedEnumerations_KeepFinishEvidenceLocal(bool completeFirst)
    {
        bool[] completed = completeFirst ? [true, false, true] : [false, true, false];
        using MemoryStream first = new(Encoding.UTF8.GetBytes(completed[0] ? CompleteStream() : PrematureStream("text")));
        using MemoryStream second = new(Encoding.UTF8.GetBytes(completed[1] ? CompleteStream() : PrematureStream("text")));
        using MemoryStream third = new(Encoding.UTF8.GetBytes(completed[2] ? CompleteStream() : PrematureStream("text")));
        MemoryStream[] bodies = [first, second, third];
        Queue<HttpResponseMessage> replies = new(bodies.Select(StreamResponse));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        IAsyncEnumerable<ChatResponseUpdate> enumerable = client.GetStreamingResponseAsync(Messages);

        for (int i = 0; i < completed.Length; i++)
        {
            List<ChatResponseUpdate> updates = [];
            if (completed[i])
            {
                await Collect(enumerable, updates);
                Assert.HasCount(2, updates);
                Assert.AreEqual("ok", updates[0].Text);
                Assert.AreEqual(ChatFinishReason.Stop, updates[^1].FinishReason);
                AssertUsage(updates[^1].Contents.OfType<UsageContent>().Single().Details);
            }
            else
            {
                SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(enumerable, updates));
                AssertPrematureEof(failure, client.ModelInfo);
                Assert.HasCount(1, updates);
                Assert.AreEqual("partial", updates[0].Text);
                AssertDeliveredUpdates(updates);
            }

            Assert.IsFalse(bodies[i].CanRead);
            Assert.HasCount(i + 1, handler.Requests);
        }

        Assert.IsEmpty(replies);
    }

    private static string PrematureStream(string shape) => shape switch
    {
        "empty" => "",
        "role" => Sse(Chunk()),
        "reasoning" => Sse(Chunk(reasoning: "thinking")),
        "refusal" => Sse(Chunk(refusal: "Cannot assist.")),
        "tool" => Sse(Chunk(toolCalls: ToolCall)),
        "unusable tool" => Sse(Chunk(toolCalls: ToolFragment(id: "call1", name: "echo", arguments: "{"))),
        "usage" => Sse(UsageChunk()),
        "text" => Sse(Chunk(text: "partial")),
        "mixed" => Sse(Chunk(text: "partial", reasoning: "thinking", refusal: "Cannot assist.", toolCalls: ToolCall),
            Chunk(toolCalls: ToolFragment(index: 1, id: "call2", name: "echo", arguments: "{")), UsageChunk()),
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    private static void AssertPrematureEof(SimulacrumChatException failure, IModelInfo model)
    {
        Assert.AreEqual(PrematureEofMessage, failure.Message);
        Assert.AreSame(model, failure.Model);
        Assert.AreEqual(Provider.OpenAI, failure.Provider);
        Assert.IsNull(failure.InnerException);
    }

    private static void AssertDeliveredUpdates(List<ChatResponseUpdate> updates)
    {
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        foreach (ChatResponseUpdate update in updates)
        {
            Assert.AreEqual(ChatRole.Assistant, update.Role);
            Assert.AreEqual("chat1", update.ResponseId);
            Assert.AreEqual("test-model", update.ModelId);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), update.CreatedAt);
        }
    }

    // Cancel at the zero-byte read so the adapter sees cancellation after normal SDK exhaustion.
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

    private sealed class DisposeFailureStream(string sse, IOException failure) : MemoryStream(Encoding.UTF8.GetBytes(sse))
    {
        internal bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && !this.Disposed)
            {
                this.Disposed = true;
                throw failure;
            }
        }
    }
}