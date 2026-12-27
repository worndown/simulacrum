using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class AnthropicBlockStartTests
{
    private const string MixedThinking = "\t first \r\n\u00A0second\u2003 ";
    private const string MessageStop = """{"type":"message_stop"}""";

    private static readonly string[] MixedBlocks =
    [
        Thinking("\t first \r\n", "signature-one"), Text("Answer "),
        """{"type":"redacted_thinking","data":"redacted+/="}""",
        Thinking("\u00A0second\u2003 ", "second-signature"), Thinking("", "signature-only"), Text("done"),
        """{"type":"tool_use","id":"call1","name":"lookup","input":{"query":"start input"}}"""
    ];

    private static readonly string MessageStart = $$$"""
                                                     {"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model",
                                                      "content":[],"stop_reason":null,"stop_sequence":null,"usage":{{{CanonicalStartUsage}}}}}
                                                     """;

    [TestMethod]
    [DataRow(" initial thinking ")]
    [DataRow(" \t\r\n")]
    [DataRow("\u00A0\u2003")]
    public async Task InitialOnlySignedThinking_DisplaysOnceAndRetainsCompleteReplay(string thinking)
    {
        string block = Thinking(thinking, "initial-signature+/=");
        using ScriptedHttpHandler handler = Handler(Sse(MessageStart, BlockStart(0, block), BlockStop(0), MessageDelta(), MessageStop));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        List<ChatResponseUpdate> updates = await Collect(client);

        Assert.HasCount(3, updates);
        AssertUnsigned((TextReasoningContent)updates[0].Contents.Single(), thinking);
        AssertSigned((TextReasoningContent)updates[1].Contents.Single(), block, "initial-signature+/=");
        ChatResponse response = AssertAggregations(updates, thinking, "", before);
        AssertNativeBlocks(response.Messages.Single(), [block]);
        await AssertReplay(client, handler, response, [block]);
    }

    [TestMethod]
    [DataRow(" first \t", "initial-")]
    [DataRow(" first \t", "")]
    [DataRow(" \t\r\n", "initial-")]
    [DataRow("", "initial-")]
    [DataRow("", "")]
    public async Task ThinkingAndSignatureDeltas_AppendToStartValuesInArrivalOrder(string initialThinking, string initialSignature)
    {
        const string first = "\r\nnext \u2003";
        const string second = "\u00A0last\t ";
        string thinking = initialThinking + first + second;
        string signature = initialSignature + "middle+/" + "end=";
        string block = Thinking(thinking, signature);
        using ScriptedHttpHandler handler = Handler(Sse(MessageStart,
            BlockStart(0, Thinking(initialThinking, initialSignature)), ThinkingDelta(0, first), SignatureDelta(0, "middle+/"),
            ThinkingDelta(0, second), SignatureDelta(0, "end="), BlockStop(0), MessageDelta(), MessageStop));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        List<ChatResponseUpdate> updates = await Collect(client);

        TextReasoningContent[] display = updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>()
            .Where(content => content.RawRepresentation is null).ToArray();
        CollectionAssert.AreEqual(initialThinking.Length > 0 ? new[] { initialThinking, first, "", second, "" } : [first, "", second, ""],
            display.Select(content => content.Text).ToArray());
        foreach (TextReasoningContent content in display)
        {
            AssertUnsigned(content, content.Text);
        }

        AssertSigned((TextReasoningContent)updates[^2].Contents.Single(), block, signature);
        ChatResponse response = AssertAggregations(updates, thinking, "", before);
        AssertNativeBlocks(response.Messages.Single(), [block]);
        await AssertReplay(client, handler, response, [block]);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("signature-only")]
    [DataRow(" \t\r\n")]
    public async Task EmptyThinkingStarts_EmitNoInitialDisplayAndRetainSuppliedSignatures(string signature)
    {
        string block = Thinking("", signature);
        using ScriptedHttpHandler handler = Handler(Sse(MessageStart, BlockStart(0, block), BlockStop(0), MessageDelta(), MessageStop));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        List<ChatResponseUpdate> updates = await Collect(client);

        Assert.HasCount(signature.Length == 0 ? 1 : 2, updates);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>()
            .Where(content => content.RawRepresentation is null));
        ChatResponse response = AssertAggregations(updates, "", "", before);
        if (signature.Length == 0)
        {
            Assert.IsEmpty(response.Messages.Single().Contents.OfType<TextReasoningContent>());
            Assert.HasCount(1, handler.Requests);
        }
        else
        {
            AssertSigned((TextReasoningContent)updates[0].Contents.Single(), block, signature);
            AssertNativeBlocks(response.Messages.Single(), [block]);
            await AssertReplay(client, handler, response, [block]);
        }
    }

    [TestMethod]
    public async Task MultipleThinkingBlocksMixedWithTextRedactionAndTools_RetainIndependentReplayInOrder()
    {
        using ScriptedHttpHandler handler = Handler(MixedStream());
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        List<ChatResponseUpdate> updates = await Collect(client);

        ChatResponse response = AssertAggregations(updates, MixedThinking, "Answer done", before, ChatFinishReason.ToolCalls);
        AssertMixedContent(response.Messages.Single());
        await AssertReplay(client, handler, response, MixedBlocks);
    }

    [TestMethod]
    public async Task ConversationStreamingHistory_ReplaysEveryCompletedSignedBlockOnceOnFollowUp()
    {
        using ScriptedHttpHandler handler = Handler(MixedStream());
        using AnthropicMessagesChatClient client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = false };
        List<ChatResponseUpdate> updates = [];
        DateTimeOffset before = DateTimeOffset.UtcNow;

        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "Question"), Budget()))
        {
            updates.Add(update);
        }

        AssertAggregations(updates, MixedThinking, "Answer done", before, ChatFinishReason.ToolCalls);
        Assert.HasCount(2, conversation.Messages);
        AssertMixedContent(conversation.Messages[1]);
        Assert.HasCount(1, handler.Requests);
        IReadOnlyList<ChatResponse> followUp = await conversation.CompleteAsync(new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call1", "result")]), Budget());
        Assert.AreEqual("ok", followUp.Single().Text);
        AssertReplayedBlocks(handler, MixedBlocks);
    }

    [TestMethod]
    public async Task ControlledDelivery_EmitsInitialThinkingBeforeDeltasAndSignatureAtBlockStop()
    {
        using ControlledSseStream body = new();
        body.Append(Sse(MessageStart, BlockStart(0, Thinking(" initial \t", "signature-"))));
        using ScriptedHttpHandler handler = new((_, _) =>
        {
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(body) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return Task.FromResult(response);
        });
        using AnthropicMessagesChatClient client = ChatClient(handler);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Question")], Budget()).GetAsyncEnumerator();
        DateTimeOffset before = DateTimeOffset.UtcNow;
        Task<bool>? pendingMove = null;
        try
        {
            Task<bool> initialPending = pendingMove = stream.MoveNextAsync().AsTask();
            await Task.WhenAny(initialPending, body.ReadPending.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(initialPending.IsCompleted, "Initial thinking must be emitted before waiting for another SSE event.");
            Assert.IsTrue(await initialPending);
            ChatResponseUpdate initial = stream.Current;
            AssertUnsigned((TextReasoningContent)initial.Contents.Single(), " initial \t");
            Assert.IsNull(initial.FinishReason);
            Assert.IsEmpty(initial.Contents.OfType<UsageContent>());

            Task<bool> deltaPending = pendingMove = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(deltaPending.IsCompleted);
            body.Append(Sse(ThinkingDelta(0, "\r\ndelta "), SignatureDelta(0, "end=")));
            Assert.IsTrue(await deltaPending.WaitAsync(TimeSpan.FromSeconds(10)));
            ChatResponseUpdate delta = stream.Current;
            AssertUnsigned((TextReasoningContent)delta.Contents.Single(), "\r\ndelta ");
            pendingMove = stream.MoveNextAsync().AsTask();
            Assert.IsTrue(await pendingMove.WaitAsync(TimeSpan.FromSeconds(10)));
            ChatResponseUpdate signatureDelta = stream.Current;
            AssertUnsigned((TextReasoningContent)signatureDelta.Contents.Single(), "");

            Task<bool> completionPending = pendingMove = stream.MoveNextAsync().AsTask();
            Assert.IsFalse(completionPending.IsCompleted);
            body.Append(Sse(BlockStop(0)));
            Assert.IsTrue(await completionPending.WaitAsync(TimeSpan.FromSeconds(10)));
            ChatResponseUpdate completed = stream.Current;
            string block = Thinking(" initial \t\r\ndelta ", "signature-end=");
            AssertSigned((TextReasoningContent)completed.Contents.Single(), block, "signature-end=");
            Assert.IsNull(completed.FinishReason);
            Assert.IsEmpty(completed.Contents.OfType<UsageContent>());
            Assert.IsNull(completed.AdditionalProperties);

            body.Append(Sse(MessageDelta(), MessageStop));
            body.Complete();
            List<ChatResponseUpdate> updates = [initial, delta, signatureDelta, completed];
            while (await stream.MoveNextAsync())
            {
                updates.Add(stream.Current);
            }

            ChatResponse response = AssertAggregations(updates, " initial \t\r\ndelta ", "", before);
            AssertNativeBlocks(response.Messages.Single(), [block]);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            body.Complete();
            if (pendingMove is not null)
            {
                await pendingMove.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    private static async Task<List<ChatResponseUpdate>> Collect(AnthropicMessagesChatClient client)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Question")], Budget()))
        {
            updates.Add(update);
        }

        return updates;
    }

    private static ChatResponse AssertAggregations(List<ChatResponseUpdate> updates, string thinking, string text,
        DateTimeOffset before, ChatFinishReason? finishReason = null)
    {
        finishReason ??= ChatFinishReason.Length;
        Assert.AreEqual(thinking, string.Concat(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.AreEqual(text, string.Concat(updates.Select(update => update.Text)));
        ChatResponse preserved = updates.ToChatResponseWithRawRepresentation();
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), preserved })
        {
            Assert.AreEqual(thinking, response.Messages.Single().ReasoningText);
            Assert.AreEqual(text, response.Text);
            Assert.AreEqual("msg1", response.ResponseId);
            Assert.AreEqual("test-model", response.ModelId);
            Assert.IsTrue(response.CreatedAt >= before && response.CreatedAt <= DateTimeOffset.UtcNow);
            Assert.AreEqual(finishReason, response.FinishReason);
            Assert.AreEqual(finishReason == ChatFinishReason.ToolCalls ? "tool_use" : "max_tokens", response.AdditionalProperties!["anthropic.stop_reason"]);
            Assert.AreEqual(35L, response.Usage!.InputTokenCount);
            Assert.AreEqual(99L, response.Usage.OutputTokenCount);
            Assert.AreEqual(134L, response.Usage.TotalTokenCount);
            Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
            Assert.AreEqual(11L, response.Usage.ReasoningTokenCount);
            Assert.AreEqual(7L, response.Usage.AdditionalCounts![nameof(Usage.CacheCreationInputTokens)]);
            Assert.AreEqual(3L, response.Usage.AdditionalCounts[nameof(Usage.CacheReadInputTokens)]);
        }

        foreach (ChatResponseUpdate update in updates)
        {
            Assert.AreEqual(ChatRole.Assistant, update.Role);
            Assert.AreEqual(preserved.ResponseId, update.ResponseId);
            Assert.AreEqual(preserved.ModelId, update.ModelId);
            Assert.AreEqual(preserved.CreatedAt, update.CreatedAt);
        }

        Assert.IsTrue(updates.Take(updates.Count - 1).All(update => update.FinishReason is null &&
                                                                    update.AdditionalProperties is null && !update.Contents.OfType<UsageContent>().Any()));
        Assert.AreEqual(finishReason, updates[^1].FinishReason);
        Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        return preserved;
    }

    private static void AssertUnsigned(TextReasoningContent content, string thinking)
    {
        Assert.AreEqual(thinking, content.Text);
        Assert.IsNull(content.ProtectedData);
        Assert.IsNull(content.RawRepresentation);
    }

    private static void AssertSigned(TextReasoningContent content, string block, string signature)
    {
        Assert.AreEqual("", content.Text, "Completion content must not repeat display thinking.");
        Assert.AreEqual(signature, content.ProtectedData);
        Assert.IsInstanceOfType<ContentBlockParam>(content.RawRepresentation);
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(block), ((ContentBlockParam)content.RawRepresentation).Json));
    }

    private static void AssertNativeBlocks(ChatMessage message, string[] expected)
    {
        AIContent[] actual = message.Contents.Where(content => content.RawRepresentation is ContentBlockParam).ToArray();
        Assert.HasCount(expected.Length, actual);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expected[i]), ((ContentBlockParam)actual[i].RawRepresentation!).Json), $"Native block {i} changed.");
        }
    }

    private static void AssertMixedContent(ChatMessage message)
    {
        Assert.AreEqual(MixedThinking, message.ReasoningText);
        Assert.AreEqual("Answer done", message.Text);
        AssertNativeBlocks(message, MixedBlocks[..^1]);
        TextReasoningContent[] signed = message.Contents.OfType<TextReasoningContent>().Where(content => content.RawRepresentation is ContentBlockParam).ToArray();
        CollectionAssert.AreEqual(new[] { "signature-one", "redacted+/=", "second-signature", "signature-only" }, signed.Select(content => content.ProtectedData).ToArray());
        Assert.IsTrue(signed.All(content => content.Text.Length == 0));
        FunctionCallContent call = message.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.AreEqual("start input", call.Arguments!["query"]);
        Assert.IsEmpty(message.Contents.OfType<ErrorContent>());
    }

    private static async Task AssertReplay(AnthropicMessagesChatClient client, ScriptedHttpHandler handler, ChatResponse response, string[] expected)
    {
        Assert.HasCount(1, handler.Requests);
        List<ChatMessage> messages = [new(ChatRole.User, "Question"), response.Messages.Single()];
        if (response.Messages.Single().Contents.OfType<FunctionCallContent>().Any())
        {
            messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call1", "result")]));
        }

        messages.Add(new ChatMessage(ChatRole.User, "Continue"));
        Assert.AreEqual("ok", (await client.GetResponseAsync(messages, Budget())).Text);
        AssertReplayedBlocks(handler, expected);
    }

    private static void AssertReplayedBlocks(ScriptedHttpHandler handler, string[] expected)
    {
        Assert.HasCount(2, handler.Requests);
        JsonElement[] actual = JsonElement.Parse(handler.Requests[1].Body!).GetProperty("messages").EnumerateArray()
            .Single(message => message.GetProperty("role").GetString() == "assistant").GetProperty("content").EnumerateArray().ToArray();
        Assert.HasCount(expected.Length, actual, "Each completed signed block must replay exactly once in block order.");
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expected[i]), actual[i]), $"Replay changed block {i}: {actual[i]}");
        }
    }

    private static string MixedStream() => Sse(MessageStart,
        BlockStart(0, Thinking("\t first ", "signature-")), ThinkingDelta(0, "\r\n"), SignatureDelta(0, "one"), BlockStop(0),
        BlockStart(1, MixedBlocks[1]), BlockStop(1), BlockStart(2, MixedBlocks[2]), BlockStop(2),
        BlockStart(3, Thinking("\u00A0second", "second-")), ThinkingDelta(3, "\u2003 "), SignatureDelta(3, "signature"), BlockStop(3),
        BlockStart(4, MixedBlocks[4]), BlockStop(4), BlockStart(5, MixedBlocks[5]), BlockStop(5),
        BlockStart(6, MixedBlocks[6]), BlockStop(6), MessageDelta("tool_use"), MessageStop);

    private static ScriptedHttpHandler Handler(string sse)
    {
        int requests = 0;
        return new ScriptedHttpHandler((_, _) => Task.FromResult(++requests == 1 ? SseResponse(sse) : ScriptedHttpHandler.JsonResponse(MessageResponse(CanonicalUsage))));
    }

    private static string Thinking(string thinking, string signature) => $$"""{"type":"thinking","thinking":{{JsonSerializer.Serialize(thinking)}},"signature":{{JsonSerializer.Serialize(signature)}}}""";
    private static string Text(string text) => $$"""{"type":"text","text":{{JsonSerializer.Serialize(text)}}}""";
    private static string MessageDelta(string reason = "max_tokens") => $$$"""{"type":"message_delta","delta":{"stop_reason":{{{JsonSerializer.Serialize(reason)}}},"stop_sequence":null},"usage":{"output_tokens":99}}""";
    private static string BlockStart(int index, string block) => $$$"""{"type":"content_block_start","index":{{{index}}},"content_block":{{{block}}}}""";
    private static string BlockStop(int index) => $$"""{"type":"content_block_stop","index":{{index}}}""";
    private static string ThinkingDelta(int index, string thinking) => Delta(index, $$"""{"type":"thinking_delta","thinking":{{JsonSerializer.Serialize(thinking)}}}""");
    private static string SignatureDelta(int index, string signature) => Delta(index, $$"""{"type":"signature_delta","signature":{{JsonSerializer.Serialize(signature)}}}""");
    private static string Delta(int index, string delta) => $$$"""{"type":"content_block_delta","index":{{{index}}},"delta":{{{delta}}}}""";

    private static string Sse(params string[] events) => string.Concat(events.Select(json =>
    {
        JsonElement value = JsonElement.Parse(json);
        return $"event: {value.GetProperty("type").GetString()}\ndata: {JsonSerializer.Serialize(value)}\n\n";
    }));

    private sealed class ControlledSseStream : Stream
    {
        private readonly Channel<byte[]> chunks = Channel.CreateUnbounded<byte[]>();
        private ReadOnlyMemory<byte> remaining;
        public TaskCompletionSource ReadPending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Append(string sse) => this.chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(sse));
        public void Complete() => this.chunks.Writer.TryComplete();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (this.remaining.IsEmpty)
            {
                byte[]? chunk;
                while (!this.chunks.Reader.TryRead(out chunk))
                {
                    this.ReadPending.TrySetResult();
                    if (!await this.chunks.Reader.WaitToReadAsync(cancellationToken))
                    {
                        return 0;
                    }
                }

                this.remaining = chunk;
            }

            int count = Math.Min(buffer.Length, this.remaining.Length);
            this.remaining[..count].CopyTo(buffer);
            this.remaining = this.remaining[count..];
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                this.Complete();
            }

            base.Dispose(disposing);
        }
    }
}
