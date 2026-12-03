using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class AnthropicHostedWebSearchErrorTests
{
    private const string MessageStop = """{"type":"message_stop"}""";

    private static readonly string MessageStart = $$$"""
                                                     {"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model",
                                                      "content":[],"stop_reason":null,"stop_sequence":null,"usage":{{{CanonicalStartUsage}}}}}
                                                     """;

    [TestMethod]
    [DataRow(false, "invalid_tool_input")]
    [DataRow(true, "invalid_tool_input")]
    [DataRow(false, "unavailable")]
    [DataRow(true, "unavailable")]
    [DataRow(false, "max_uses_exceeded")]
    [DataRow(true, "max_uses_exceeded")]
    [DataRow(false, "too_many_requests")]
    [DataRow(true, "too_many_requests")]
    [DataRow(false, "query_too_long")]
    [DataRow(true, "query_too_long")]
    [DataRow(false, "request_too_large")]
    [DataRow(true, "request_too_large")]
    public async Task SearchError_PreservesTextMetadataAndNativeReplay(bool streaming, string code)
    {
        string[] blocks = [TextBlock("Before. "), ErrorBlock("srvtoolu1", code), TextBlock(" After.")];
        using ScriptedHttpHandler handler = ResponseHandler(streaming, blocks, "max_tokens");
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await GetResponseAsync(client, streaming, updates);

        AssertMetadata(response, ChatFinishReason.Length, before);
        ChatMessage assistant = response.Messages.Single();
        Assert.AreEqual(ChatRole.Assistant, assistant.Role);
        Assert.AreEqual("Before.  After.", response.Text);
        Assert.HasCount(3, assistant.Contents);
        Assert.AreEqual("Before. ", ((TextContent)assistant.Contents[0]).Text);
        AssertError(assistant.Contents[1], blocks[1]);
        Assert.AreEqual(" After.", ((TextContent)assistant.Contents[2]).Text);
        Assert.IsEmpty(assistant.Contents.OfType<FunctionCallContent>());
        Assert.HasCount(1, handler.Requests);
        AssertSearchConfiguration(handler);

        if (streaming)
        {
            Assert.HasCount(6, updates);
            Assert.AreSame(assistant.Contents[1], updates[2].Contents.Single());
            AssertStreamingMetadata(updates, response);
        }

        await AssertReplayAsync(client, handler, response, blocks);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ErrorOnlyResponse_PreservesCompletionAndReplay(bool streaming)
    {
        string[] blocks = [ErrorBlock("srvtoolu_only", "max_uses_exceeded")];
        using ScriptedHttpHandler handler = ResponseHandler(streaming, blocks);
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await GetResponseAsync(client, streaming, updates);

        AssertMetadata(response, ChatFinishReason.Stop, before);
        Assert.AreEqual(string.Empty, response.Text);
        AssertError(response.Messages.Single().Contents.Single(), blocks[0]);
        if (streaming)
        {
            Assert.HasCount(2, updates);
            AssertStreamingMetadata(updates, response);
        }

        await AssertReplayAsync(client, handler, response, blocks);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultipleErrors_PreserveOrderDistinctIdsAndOneErrorPerBlock(bool streaming)
    {
        string[] blocks =
        [
            TextBlock("First."), ErrorBlock("srvtoolu_first", "invalid_tool_input"),
            TextBlock("Middle."), ErrorBlock("srvtoolu_second", "unavailable"), TextBlock("Last.")
        ];
        using ScriptedHttpHandler handler = ResponseHandler(streaming, blocks);
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await GetResponseAsync(client, streaming, updates);

        AssertMetadata(response, ChatFinishReason.Stop, before);
        Assert.AreEqual("First.Middle.Last.", response.Text);
        IList<AIContent> contents = response.Messages.Single().Contents;
        Assert.HasCount(5, contents);
        Assert.HasCount(2, contents.OfType<ErrorContent>());
        Assert.AreEqual("First.", ((TextContent)contents[0]).Text);
        AssertError(contents[1], blocks[1]);
        Assert.AreEqual("Middle.", ((TextContent)contents[2]).Text);
        AssertError(contents[3], blocks[3]);
        Assert.AreEqual("Last.", ((TextContent)contents[4]).Text);
        Assert.IsEmpty(contents.OfType<FunctionCallContent>());
        if (streaming)
        {
            Assert.HasCount(9, updates);
            Assert.AreSame(contents[1], updates[2].Contents.Single());
            Assert.AreSame(contents[3], updates[5].Contents.Single());
            AssertStreamingMetadata(updates, response);
        }

        await AssertReplayAsync(client, handler, response, blocks);
    }

    [TestMethod]
    public async Task StreamingError_IsEmittedAtBlockStopBeforeFurtherEvents()
    {
        string block = ErrorBlock("srvtoolu1", "unavailable");
        using ControlledSseStream body = new();
        body.Append(Sse(MessageStart, BlockStart(0, block)));
        using ScriptedHttpHandler handler = StreamHandler(body);
        using AnthropicMessagesChatClient client = ChatClient(handler);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "Search.")], SearchOptions()).GetAsyncEnumerator();
        Task<bool> firstUpdate = stream.MoveNextAsync().AsTask();

        await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(firstUpdate.IsCompleted, "An error must not be emitted from content_block_start.");
        body.Append(Sse(BlockStop(0)));
        Assert.IsTrue(await firstUpdate.WaitAsync(TimeSpan.FromSeconds(10)),
            "The error must be emitted without waiting for text or terminal metadata.");
        ChatResponseUpdate errorUpdate = stream.Current;
        AssertError(errorUpdate.Contents.Single(), block);
        Assert.IsNull(errorUpdate.FinishReason);

        body.Append(Sse(BlockStart(1, TextBlock(string.Empty)), TextDelta(1, "After."), BlockStop(1),
            MessageDelta("end_turn"), MessageStop));
        body.Complete();
        List<ChatResponseUpdate> updates = [errorUpdate];
        while (await stream.MoveNextAsync())
        {
            updates.Add(stream.Current);
        }

        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.HasCount(4, updates);
        Assert.AreEqual("After.", response.Text);
        Assert.AreSame(errorUpdate.Contents.Single(), response.Messages.Single().Contents[0]);
        AssertStreamingMetadata(updates, response);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SuccessfulNonStreamingSearch_PreservesResultsAnnotationsAndEncryptedReplay(bool empty)
    {
        const string results = """
                               [{"type":"web_search_result","url":"https://example.com/one","title":"One",
                                 "encrypted_content":"encrypted-one","page_age":"2 days"},
                                {"type":"web_search_result","url":"https://example.com/two","title":"Two",
                                 "encrypted_content":"encrypted-two","page_age":null}]
                               """;
        string resultContent = empty ? "[]" : results;
        string block = $$"""
                         {"type":"web_search_tool_result","tool_use_id":"srvtoolu_success","caller":{"type":"direct"},"content":{{resultContent}}}
                         """;
        string[] blocks = [TextBlock("Before."), block, TextBlock("After.")];
        using ScriptedHttpHandler handler = ResponseHandler(false, blocks);
        using AnthropicMessagesChatClient client = ChatClient(handler);

        ChatResponse response = await GetResponseAsync(client, false, []);

        Assert.AreEqual("Before.After.", response.Text);
        IList<AIContent> contents = response.Messages.Single().Contents;
        Assert.HasCount(3, contents);
        Assert.IsInstanceOfType<WebSearchToolResultContent>(contents[1]);
        Assert.IsEmpty(contents.OfType<ErrorContent>());
        Assert.IsEmpty(contents.OfType<FunctionCallContent>());
        Assert.HasCount(empty ? 0 : 2, contents[1].Annotations!);
        if (!empty)
        {
            CitationAnnotation[] annotations = contents[1].Annotations!.Cast<CitationAnnotation>().ToArray();
            Assert.AreEqual("One", annotations[0].Title);
            Assert.AreEqual(new Uri("https://example.com/one"), annotations[0].Url);
            Assert.AreEqual("Two", annotations[1].Title);
            Assert.AreEqual(new Uri("https://example.com/two"), annotations[1].Url);
        }

        ContentBlockParam raw = (ContentBlockParam)contents[1].RawRepresentation!;
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(resultContent), raw.Json.GetProperty("content")));

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Search."), response.Messages.Single(), new ChatMessage(ChatRole.User, "Continue.")]);
        Assert.HasCount(2, handler.Requests);
        JsonElement replayed = ReplayedBlocks(handler)[1];
        Assert.AreEqual("srvtoolu_success", replayed.GetProperty("tool_use_id").GetString());
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(resultContent), replayed.GetProperty("content")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HttpFailure_StillPropagates(bool streaming)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse(
            """{"type":"error","error":{"type":"invalid_request_error","message":"Invalid request"}}""",
            HttpStatusCode.BadRequest)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        await Assert.ThrowsExactlyAsync<AnthropicBadRequestException>(() => GetResponseAsync(client, streaming, updates));

        Assert.IsEmpty(updates);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task SseFailureAfterSearchError_PropagatesWithPreviouslyEmittedContent()
    {
        string block = ErrorBlock("srvtoolu1", "unavailable");
        string sse = Sse(MessageStart, BlockStart(0, TextBlock(string.Empty)), TextDelta(0, "Before."),
            BlockStop(0), BlockStart(1, block), BlockStop(1),
            """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        AnthropicSseException failure = await Assert.ThrowsExactlyAsync<AnthropicSseException>(() => GetResponseAsync(client, true, updates));

        StringAssert.Contains(failure.Message, "Overloaded");
        Assert.HasCount(3, updates);
        Assert.AreEqual("Before.", updates[0].Text);
        AssertError(updates[2].Contents.Single(), block);
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancellationDuringResponseRead_StillPropagates(bool streaming)
    {
        using BlockingReadStream body = new();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body,
            streaming ? "text/event-stream" : "application/json")));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        Task<ChatResponse> pending = GetResponseAsync(client, streaming, updates, cancellation.Token);

        await body.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.IsEmpty(updates);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task StreamingCancellationAfterSearchError_StillPropagates()
    {
        string block = ErrorBlock("srvtoolu1", "unavailable");
        using ControlledSseStream body = new();
        body.Append(Sse(MessageStart, BlockStart(0, block), BlockStop(0)));
        using ScriptedHttpHandler handler = StreamHandler(body);
        using AnthropicMessagesChatClient client = ChatClient(handler);
        using CancellationTokenSource cancellation = new();
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "Search.")], SearchOptions(), cancellation.Token).GetAsyncEnumerator();

        Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        AssertError(stream.Current.Contents.Single(), block);
        Task<bool> pending = stream.MoveNextAsync().AsTask();
        await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.HasCount(1, handler.Requests);
    }

    private static ChatOptions SearchOptions() => new() { Tools = [new HostedWebSearchTool()], ToolMode = ChatToolMode.Auto };

    private static async Task<ChatResponse> GetResponseAsync(AnthropicMessagesChatClient client, bool streaming,
        List<ChatResponseUpdate> updates, CancellationToken cancellationToken = default)
    {
        if (!streaming)
        {
            return await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Search.")], SearchOptions(), cancellationToken);
        }

        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                           [new ChatMessage(ChatRole.User, "Search.")], SearchOptions(), cancellationToken))
        {
            updates.Add(update);
        }

        return updates.ToChatResponseWithRawRepresentation();
    }

    private static void AssertError(AIContent content, string original)
    {
        Assert.IsInstanceOfType<ErrorContent>(content);
        ErrorContent error = (ErrorContent)content;
        JsonElement block = JsonElement.Parse(original);
        string code = block.GetProperty("content").GetProperty("error_code").GetString()!;
        Assert.AreEqual(code, error.ErrorCode);
        Assert.AreEqual($"Hosted web search failed: {code}.", error.Message);
        Assert.IsNotNull(error.AdditionalProperties);
        Assert.AreEqual(block.GetProperty("tool_use_id").GetString(), error.AdditionalProperties["anthropic.tool_use_id"]);
        Assert.IsInstanceOfType<ContentBlockParam>(error.RawRepresentation);
        Assert.IsTrue(JsonElement.DeepEquals(block, ((ContentBlockParam)error.RawRepresentation).Json),
            "The complete native error block, including caller and provider fields, must survive.");
    }

    private static void AssertMetadata(ChatResponse response, ChatFinishReason finishReason, DateTimeOffset before)
    {
        Assert.AreEqual("msg1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(finishReason, response.FinishReason);
        Assert.IsNotNull(response.CreatedAt);
        Assert.IsTrue(response.CreatedAt >= before && response.CreatedAt <= DateTimeOffset.UtcNow);
        Assert.IsNotNull(response.Usage);
        Assert.AreEqual(35L, response.Usage.InputTokenCount);
        Assert.AreEqual(99L, response.Usage.OutputTokenCount);
        Assert.AreEqual(134L, response.Usage.TotalTokenCount);
        Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
        Assert.AreEqual(11L, response.Usage.ReasoningTokenCount);
        Assert.AreEqual(7L, response.Usage.AdditionalCounts![nameof(Usage.CacheCreationInputTokens)]);
        Assert.AreEqual(3L, response.Usage.AdditionalCounts[nameof(Usage.CacheReadInputTokens)]);
    }

    private static void AssertStreamingMetadata(List<ChatResponseUpdate> updates, ChatResponse response)
    {
        foreach (ChatResponseUpdate update in updates)
        {
            Assert.AreEqual(ChatRole.Assistant, update.Role);
            Assert.AreEqual(response.ResponseId, update.ResponseId);
            Assert.AreEqual(response.ModelId, update.ModelId);
            Assert.AreEqual(response.CreatedAt, update.CreatedAt);
        }

        Assert.IsTrue(updates.Take(updates.Count - 1).All(update => update.FinishReason is null));
        Assert.AreEqual(response.FinishReason, updates[^1].FinishReason);
        Assert.IsInstanceOfType<UsageContent>(updates[^1].Contents.Single());
        Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
    }

    private static async Task AssertReplayAsync(AnthropicMessagesChatClient client, ScriptedHttpHandler handler,
        ChatResponse response, string[] originalBlocks)
    {
        Assert.HasCount(1, handler.Requests, "Search failures must not cause additional requests.");
        ChatResponse replay = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "Search."), response.Messages.Single(), new ChatMessage(ChatRole.User, "Continue.")], SearchOptions());
        Assert.AreEqual("ok", replay.Text);
        Assert.HasCount(2, handler.Requests);
        JsonElement[] replayed = ReplayedBlocks(handler);
        Assert.HasCount(originalBlocks.Length, replayed);
        for (int i = 0; i < originalBlocks.Length; i++)
        {
            JsonElement original = JsonElement.Parse(originalBlocks[i]);
            Assert.AreEqual(original.GetProperty("type").GetString(), replayed[i].GetProperty("type").GetString());
            if (original.GetProperty("type").GetString() == "web_search_tool_result")
            {
                Assert.IsTrue(JsonElement.DeepEquals(original, replayed[i]), $"Replayed error block {i} must remain unchanged.");
            }
        }
    }

    private static JsonElement[] ReplayedBlocks(ScriptedHttpHandler handler)
    {
        JsonElement request = JsonElement.Parse(handler.Requests[1].Body!);
        return request.GetProperty("messages").EnumerateArray()
            .Single(message => message.GetProperty("role").GetString() == "assistant")
            .GetProperty("content").EnumerateArray().ToArray();
    }

    private static void AssertSearchConfiguration(ScriptedHttpHandler handler)
    {
        JsonElement request = JsonElement.Parse(handler.Requests[0].Body!);
        JsonElement tool = request.GetProperty("tools").EnumerateArray().Single();
        Assert.AreEqual("web_search_20250305", tool.GetProperty("type").GetString());
        Assert.AreEqual(3, tool.GetProperty("max_uses").GetInt32());
    }

    private static ScriptedHttpHandler ResponseHandler(bool streaming, string[] blocks, string stopReason = "end_turn")
    {
        int requests = 0;
        return new ScriptedHttpHandler((_, _) => Task.FromResult(++requests == 1
            ? streaming
                ? SseResponse(MessageStreamForBlocks(blocks, stopReason))
                : ScriptedHttpHandler.JsonResponse(Response(blocks, stopReason))
            : ScriptedHttpHandler.JsonResponse(MessageResponse(CanonicalUsage))));
    }

    private static string Response(string[] blocks, string stopReason) => $$"""
                                                                            {"id":"msg1","type":"message","role":"assistant","model":"test-model","content":[{{string.Join(",", blocks)}}],
                                                                             "stop_reason":{{JsonSerializer.Serialize(stopReason)}},"stop_sequence":null,"usage":{{CanonicalUsage}}}
                                                                            """;

    private static string TextBlock(string text) => $$"""{"type":"text","text":{{JsonSerializer.Serialize(text)}}}""";

    private static string ErrorBlock(string id, string code) => $$$"""
                                                                   {"type":"web_search_tool_result","tool_use_id":{{{JsonSerializer.Serialize(id)}}},"caller":{"type":"direct"},
                                                                    "content":{"type":"web_search_tool_result_error","error_code":{{{JsonSerializer.Serialize(code)}}},
                                                                               "provider_details":{"retryable":true,"attempt":3}},
                                                                    "provider_context":{"region":"local","opaque":"native-data"}}
                                                                   """;

    private static string MessageDelta(string stopReason) => $$$"""
                                                                {"type":"message_delta","delta":{"stop_reason":{{{JsonSerializer.Serialize(stopReason)}}},"stop_sequence":null},"usage":{"output_tokens":99}}
                                                                """;

    private static string BlockStart(int index, string block) => $$$"""
                                                                    {"type":"content_block_start","index":{{{index}}},"content_block":{{{block}}}}
                                                                    """;

    private static string BlockStop(int index) => $$"""{"type":"content_block_stop","index":{{index}}}""";

    private static string TextDelta(int index, string text) => $$$"""
                                                                  {"type":"content_block_delta","index":{{{index}}},"delta":{"type":"text_delta","text":{{{JsonSerializer.Serialize(text)}}}}}
                                                                  """;

    private static string MessageStreamForBlocks(string[] blocks, string stopReason)
    {
        List<string> events = [MessageStart];
        for (int i = 0; i < blocks.Length; i++)
        {
            JsonElement block = JsonElement.Parse(blocks[i]);
            if (block.GetProperty("type").GetString() == "text")
            {
                events.Add(BlockStart(i, TextBlock(string.Empty)));
                events.Add(TextDelta(i, block.GetProperty("text").GetString()!));
            }
            else
            {
                events.Add(BlockStart(i, blocks[i]));
            }

            events.Add(BlockStop(i));
        }

        events.AddRange([MessageDelta(stopReason), MessageStop]);
        return Sse(events.ToArray());
    }

    private static string Sse(params string[] events) => string.Concat(events.Select(json =>
    {
        JsonElement value = JsonElement.Parse(json);
        return $"event: {value.GetProperty("type").GetString()}\ndata: {JsonSerializer.Serialize(value)}\n\n";
    }));

    private static ScriptedHttpHandler StreamHandler(Stream body)
        => new((_, _) => Task.FromResult(StreamResponse(body, "text/event-stream")));

    private static HttpResponseMessage StreamResponse(Stream body, string mediaType)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(body) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return response;
    }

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