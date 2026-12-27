using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
public sealed class AnthropicCitationTests
{
    private const string MessageDelta = """{"type":"message_delta","delta":{"stop_reason":"max_tokens","stop_sequence":null},"usage":{"output_tokens":99}}""";
    private const string MessageStop = """{"type":"message_stop"}""";

    private static readonly string MessageStart = $$$"""
                                                     {"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model",
                                                      "content":[],"stop_reason":null,"stop_sequence":null,"usage":{{{CanonicalStartUsage}}}}}
                                                     """;

    [TestMethod]
    [DataRow(false, "char_location")]
    [DataRow(true, "char_location")]
    [DataRow(false, "page_location")]
    [DataRow(true, "page_location")]
    [DataRow(false, "content_block_location")]
    [DataRow(true, "content_block_location")]
    [DataRow(false, "search_result_location")]
    [DataRow(true, "search_result_location")]
    [DataRow(false, "web_search_result_location")]
    [DataRow(true, "web_search_result_location")]
    public async Task AllVariants_PreserveStandardFieldsSourceMetadataAndNativeReplay(bool streaming, string type)
    {
        string citation = Citation(type);
        string expected = NativeText("Initial. More.", Array(citation));
        string sse = Sse(MessageStart, BlockStart(0, NativeText("Initial. ")),
            CitationDelta(0, citation), TextDelta(0, "More."), BlockStop(0), MessageDelta, MessageStop);
        using ScriptedHttpHandler handler = Handler(streaming, [expected], sse);
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        DateTimeOffset before = DateTimeOffset.UtcNow;

        ChatResponse response = await ReadResponse(client, streaming, updates);

        AssertMetadata(response, before);
        TextContent text = (TextContent)response.Messages.Single().Contents.Single();
        Assert.AreEqual("Initial. More.", text.Text);
        AssertAnnotation(text.Annotations!.Single(), citation);
        AssertNative(text, expected);
        if (streaming)
        {
            Assert.HasCount(4, updates, "Citation deltas must not emit display updates.");
            CollectionAssert.AreEqual(new[] { "Initial. ", "More.", "" },
                updates.Take(3).Select(update => update.Text).ToArray());
            Assert.AreSame(text.Annotations, updates[2].Contents.Single().Annotations);
            AssertStreamingMetadata(updates, response);
            AssertSdkAggregation(updates, "Initial. More.", [citation]);
        }

        await AssertReplay(client, handler, response, [expected]);
    }

    [TestMethod]
    [DataRow(false, "char_location")]
    [DataRow(true, "char_location")]
    [DataRow(false, "page_location")]
    [DataRow(true, "page_location")]
    [DataRow(false, "content_block_location")]
    [DataRow(true, "content_block_location")]
    [DataRow(false, "search_result_location")]
    [DataRow(true, "search_result_location")]
    [DataRow(false, "web_search_result_location")]
    [DataRow(true, "web_search_result_location")]
    public async Task NullFieldsAndUnparseableSources_PreserveAttributionAndNativeData(bool streaming, string type)
    {
        string citation = Citation(type, nullFields: true, invalidSource: true);
        string block = NativeText("Answer", Array(citation));
        using ScriptedHttpHandler handler = Handler(streaming, [block],
            Sse(MessageStart, BlockStart(0, block), BlockStop(0), MessageDelta, MessageStop));
        using AnthropicMessagesChatClient client = ChatClient(handler);

        ChatResponse response = await ReadResponse(client, streaming, []);

        TextContent text = response.Messages.Single().Contents.OfType<TextContent>().Single();
        CitationAnnotation annotation = (CitationAnnotation)text.Annotations!.Single();
        AssertAnnotation(annotation, citation);
        Assert.IsNull(annotation.Title);
        Assert.IsNull(annotation.FileId);
        Assert.IsNull(annotation.Url);
        AssertNative(text, block);
        await AssertReplay(client, handler, response, [block]);
    }

    [TestMethod]
    public async Task StartCitationsAndInterleavedRepeatedDeltas_PreserveEveryCitationInProviderOrder()
    {
        string first = Citation("char_location");
        string second = Citation("page_location");
        string third = Citation("content_block_location");
        string fourth = Citation("search_result_location");
        string fifth = Citation("web_search_result_location");
        string[] citations = [first, second, third, first, fourth, fifth, fifth];
        string expected = NativeText("Start one two", Array(citations));
        string sse = Sse(MessageStart, BlockStart(0, NativeText("Start ", Array(first, second))),
            CitationDelta(0, third), TextDelta(0, "one "), CitationDelta(0, first),
            CitationDelta(0, fourth), TextDelta(0, "two"), CitationDelta(0, fifth), CitationDelta(0, fifth),
            BlockStop(0), MessageDelta, MessageStop);
        using ScriptedHttpHandler handler = Handler(true, [expected], sse);
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await ReadResponse(client, true, updates);

        Assert.HasCount(5, updates);
        Assert.AreEqual("Start one two", string.Concat(updates.Select(update => update.Text)));
        TextContent text = response.Messages.Single().Contents.OfType<TextContent>().Single();
        AssertAnnotations(text, citations);
        AssertNative(text, expected);
        AssertSdkAggregation(updates, text.Text, citations);
        await AssertReplay(client, handler, response, [expected]);
    }

    [TestMethod]
    [DataRow(false, "")]
    [DataRow(true, "")]
    [DataRow(false, " \t\r\n")]
    [DataRow(true, " \t\r\n")]
    public async Task CitedEmptyAndWhitespaceBlocks_PreserveAnnotationsAndReplay(bool streaming, string text)
    {
        string citation = Citation("web_search_result_location");
        string block = NativeText(text, Array(citation));
        using ScriptedHttpHandler handler = Handler(streaming, [block],
            Sse(MessageStart, BlockStart(0, NativeText(text)), CitationDelta(0, citation), BlockStop(0), MessageDelta, MessageStop));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await ReadResponse(client, streaming, updates);

        TextContent content = (TextContent)response.Messages.Single().Contents.Single();
        Assert.AreEqual(text, content.Text);
        AssertAnnotations(content, [citation]);
        AssertNative(content, block);
        if (streaming)
        {
            Assert.HasCount(text.Length == 0 ? 2 : 3, updates);
            AssertSdkAggregation(updates, text, [citation]);
        }

        await AssertReplay(client, handler, response, [block]);
    }

    [TestMethod]
    [DataRow(false, "absent", false)]
    [DataRow(true, "absent", false)]
    [DataRow(false, "null", false)]
    [DataRow(true, "null", false)]
    [DataRow(false, "[]", false)]
    [DataRow(true, "[]", false)]
    [DataRow(true, "absent", true)]
    [DataRow(true, "null", true)]
    [DataRow(true, "[]", true)]
    public async Task CitationArrayStatesAndInitialText_PreserveNativeBlockShape(bool streaming, string state, bool deltas)
    {
        string initial = NativeText("Initial ", state == "absent" ? null : state);
        string expected = NativeText(deltas ? "Initial plus deltas" : "Initial ", state == "absent" ? null : state);
        List<string> events = [MessageStart, BlockStart(0, initial)];
        if (deltas)
        {
            events.AddRange([TextDelta(0, "plus "), TextDelta(0, "deltas")]);
        }

        events.AddRange([BlockStop(0), MessageDelta, MessageStop]);
        using ScriptedHttpHandler handler = Handler(streaming, [expected], Sse(events.ToArray()));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await ReadResponse(client, streaming, updates);

        TextContent text = (TextContent)response.Messages.Single().Contents.Single();
        Assert.AreEqual(deltas ? "Initial plus deltas" : "Initial ", text.Text);
        Assert.IsNull(text.Annotations);
        AssertNative(text, expected);
        if (streaming)
        {
            Assert.AreEqual(text.Text, string.Concat(updates.Select(update => update.Text)));
            Assert.AreEqual("Initial ", updates[0].Text);
            AssertSdkAggregation(updates, text.Text, []);
        }

        await AssertReplay(client, handler, response, [expected]);
    }

    [TestMethod]
    [DataRow("absent")]
    [DataRow("null")]
    [DataRow("[]")]
    public async Task CitationDeltas_AppendToAllInitialArrayStates(string state)
    {
        string citation = Citation("web_search_result_location");
        string expected = NativeText("Answer", Array(citation, citation));
        using ScriptedHttpHandler handler = Handler(true, [expected], Sse(MessageStart,
            BlockStart(0, NativeText("Answer", state == "absent" ? null : state)),
            CitationDelta(0, citation), CitationDelta(0, citation), BlockStop(0), MessageDelta, MessageStop));
        using AnthropicMessagesChatClient client = ChatClient(handler);

        ChatResponse response = await ReadResponse(client, true, []);

        TextContent text = (TextContent)response.Messages.Single().Contents.Single();
        AssertAnnotations(text, [citation, citation]);
        AssertNative(text, expected);
        await AssertReplay(client, handler, response, [expected]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultipleBlocksWithThinkingAndSearchErrors_PreserveTextBlockOrderAndCompletion(bool streaming)
    {
        string firstCitation = Citation("char_location");
        string secondCitation = Citation("web_search_result_location");
        string[] blocks =
        [
            NativeText("First ", Array(firstCitation)), NativeText("uncited "),
            """{"type":"thinking","thinking":" reason ","signature":"signed-native-thinking"}""",
            """{"type":"web_search_tool_result","tool_use_id":"srv1","content":{"type":"web_search_tool_result_error","error_code":"unavailable"},"provider_context":{"opaque":true}}""",
            NativeText("Last", Array(secondCitation)), NativeText(" trailing", "[]")
        ];
        List<string> events =
        [
            MessageStart, BlockStart(0, blocks[0]), BlockStop(0), BlockStart(1, blocks[1]), BlockStop(1),
            BlockStart(2, """{"type":"thinking","thinking":"","signature":""}"""),
            Delta(2, """{"type":"thinking_delta","thinking":" reason "}"""),
            Delta(2, """{"type":"signature_delta","signature":"signed-native-thinking"}"""), BlockStop(2),
            BlockStart(3, blocks[3]), BlockStop(3), BlockStart(4, blocks[4]), BlockStop(4),
            BlockStart(5, blocks[5]), BlockStop(5), MessageDelta, MessageStop
        ];
        using ScriptedHttpHandler handler = Handler(streaming, blocks, Sse(events.ToArray()));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        DateTimeOffset before = DateTimeOffset.UtcNow;

        ChatResponse response = await ReadResponse(client, streaming, updates);

        Assert.AreEqual("First uncited Last trailing", response.Text);
        Assert.AreEqual(" reason ", response.Messages.Single().ReasoningText);
        AssertMetadata(response, before);
        AIContent[] replayable = response.Messages.Single().Contents.Where(content => content.RawRepresentation is ContentBlockParam).ToArray();
        Assert.HasCount(6, replayable);
        for (int i = 0; i < blocks.Length; i++)
        {
            AssertNative(replayable[i], blocks[i]);
        }

        AssertAnnotations((TextContent)replayable[0], [firstCitation]);
        Assert.IsNull(replayable[1].Annotations);
        AssertAnnotations((TextContent)replayable[4], [secondCitation]);
        Assert.IsNull(replayable[5].Annotations);
        Assert.HasCount(1, response.Messages.Single().Contents.OfType<ErrorContent>());
        if (streaming)
        {
            AssertStreamingMetadata(updates, response);
            AssertSdkAggregation(updates, response.Text, [firstCitation, secondCitation]);
        }

        await AssertReplay(client, handler, response, blocks);
    }

    [TestMethod]
    public async Task CompletionAnnotations_ArriveBeforeLaterTextOrTerminalEvents()
    {
        string citation = Citation("web_search_result_location");
        string block = NativeText("Initial ", Array(citation));
        using ControlledSseStream body = new();
        body.Append(Sse(MessageStart, BlockStart(0, block)));
        using ScriptedHttpHandler handler = new((_, _) =>
        {
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(body) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return Task.FromResult(response);
        });
        using AnthropicMessagesChatClient client = ChatClient(handler);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Question")], Budget()).GetAsyncEnumerator();
        Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        ChatResponseUpdate initial = stream.Current;
        Assert.AreEqual("Initial ", initial.Text);
        Assert.IsNull(initial.Contents.Single().Annotations);
        body.Append(Sse(CitationDelta(0, citation)));
        Task<bool> completionPending = stream.MoveNextAsync().AsTask();
        await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(completionPending.IsCompleted, "Citation deltas must remain private until block completion.");

        body.Append(Sse(BlockStop(0)));

        Assert.IsTrue(await completionPending.WaitAsync(TimeSpan.FromSeconds(10)));
        ChatResponseUpdate completed = stream.Current;
        Assert.AreEqual("", completed.Text);
        AssertAnnotations((TextContent)completed.Contents.Single(), [citation, citation]);
        AssertNative(completed.Contents.Single(), NativeText("Initial ", Array(citation, citation)));
        Assert.IsNull(completed.FinishReason);
        Assert.IsEmpty(completed.Contents.OfType<UsageContent>());
        Assert.AreEqual(initial.CreatedAt, completed.CreatedAt);
        Assert.AreEqual(initial.ResponseId, completed.ResponseId);
        Assert.AreEqual(initial.ModelId, completed.ModelId);

        body.Append(Sse(BlockStart(1, NativeText("Later")), BlockStop(1), MessageDelta, MessageStop));
        body.Complete();
        List<ChatResponseUpdate> updates = [initial, completed];
        while (await stream.MoveNextAsync())
        {
            updates.Add(stream.Current);
        }

        Assert.AreEqual("Initial Later", updates.ToChatResponseWithRawRepresentation().Text);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task ConversationStreamingHistory_ReplaysEachCitationBearingBlockOnceOnNextRequest()
    {
        string citation = Citation("web_search_result_location");
        string[] blocks = [NativeText("First ", Array(citation)), NativeText("second", Array(citation))];
        string sse = Sse(MessageStart, BlockStart(0, NativeText("First ")), CitationDelta(0, citation), BlockStop(0),
            BlockStart(1, NativeText("sec", Array(citation))), TextDelta(1, "ond"), BlockStop(1), MessageDelta, MessageStop);
        using ScriptedHttpHandler handler = Handler(true, blocks, sse);
        using AnthropicMessagesChatClient client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = false };
        List<ChatResponseUpdate> updates = [];

        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "Question"), Budget()))
        {
            updates.Add(update);
        }

        Assert.AreEqual("First second", string.Concat(updates.Select(update => update.Text)));
        ChatMessage assistant = conversation.Messages[1];
        Assert.HasCount(2, assistant.Contents);
        for (int i = 0; i < blocks.Length; i++)
        {
            AssertNative(assistant.Contents[i], blocks[i]);
            AssertAnnotations((TextContent)assistant.Contents[i], [citation]);
        }

        await conversation.CompleteAsync(new ChatMessage(ChatRole.User, "Continue"), Budget());
        Assert.HasCount(2, handler.Requests);
        AssertReplayedBlocks(handler, blocks);
    }

    private static async Task<ChatResponse> ReadResponse(AnthropicMessagesChatClient client, bool streaming, List<ChatResponseUpdate> updates)
    {
        if (!streaming)
        {
            return await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Question")], Budget());
        }

        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Question")], Budget()))
        {
            updates.Add(update);
        }

        return updates.ToChatResponseWithRawRepresentation();
    }

    private static void AssertMetadata(ChatResponse response, DateTimeOffset before)
    {
        Assert.AreEqual("msg1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.IsTrue(response.CreatedAt >= before && response.CreatedAt <= DateTimeOffset.UtcNow);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual(35L, response.Usage!.InputTokenCount);
        Assert.AreEqual(99L, response.Usage.OutputTokenCount);
        Assert.AreEqual(134L, response.Usage.TotalTokenCount);
        Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
        Assert.AreEqual(11L, response.Usage.ReasoningTokenCount);
    }

    private static void AssertStreamingMetadata(List<ChatResponseUpdate> updates, ChatResponse response)
    {
        foreach (ChatResponseUpdate update in updates)
        {
            Assert.AreEqual(ChatRole.Assistant, update.Role);
            Assert.AreEqual(response.ResponseId, update.ResponseId);
            Assert.AreEqual(response.ModelId, update.ModelId);
            Assert.AreEqual(response.CreatedAt, update.CreatedAt);
            foreach (TextContent text in update.Contents.OfType<TextContent>())
            {
                Assert.IsInstanceOfType<long>(text.AdditionalProperties!["anthropic.content_block_index"]);
            }
        }

        Assert.IsTrue(updates.Take(updates.Count - 1).All(update => update.FinishReason is null));
        Assert.AreEqual(ChatFinishReason.Length, updates[^1].FinishReason);
        Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<UsageContent>());
    }

    private static void AssertSdkAggregation(List<ChatResponseUpdate> updates, string text, string[] citations)
    {
        ChatResponse response = updates.ToChatResponse();
        Assert.AreEqual(text, response.Text);
        AIAnnotation[] annotations = response.Messages.SelectMany(message => message.Contents)
            .OfType<TextContent>().SelectMany(content => content.Annotations ?? []).ToArray();
        Assert.HasCount(citations.Length, annotations);
        for (int i = 0; i < citations.Length; i++)
        {
            AssertAnnotation(annotations[i], citations[i]);
        }
    }

    private static void AssertAnnotations(TextContent content, string[] citations)
    {
        Assert.HasCount(citations.Length, content.Annotations!);
        for (int i = 0; i < citations.Length; i++)
        {
            AssertAnnotation(content.Annotations![i], citations[i]);
        }
    }

    private static void AssertAnnotation(AIAnnotation value, string citationJson)
    {
        Assert.IsInstanceOfType<CitationAnnotation>(value);
        CitationAnnotation annotation = (CitationAnnotation)value;
        JsonElement citation = JsonElement.Parse(citationJson);
        string type = citation.GetProperty("type").GetString()!;
        string? title = citation.TryGetProperty("title", out JsonElement titleValue)
            ? titleValue.GetString()
            : citation.GetProperty("document_title").GetString();
        Assert.AreEqual(title, annotation.Title);
        Assert.AreEqual(citation.GetProperty("cited_text").GetString(), annotation.Snippet);
        Assert.AreEqual(citation.TryGetProperty("file_id", out JsonElement file) ? file.GetString() : null, annotation.FileId);
        Assert.IsNull(annotation.AnnotatedRegions, "Source coordinates must not be mapped to answer spans.");
        string? source = citation.TryGetProperty("url", out JsonElement url) ? url.GetString()
            : citation.TryGetProperty("source", out JsonElement sourceValue) ? sourceValue.GetString() : null;
        Assert.AreEqual(Uri.TryCreate(source, UriKind.Absolute, out Uri? expectedUrl) ? expectedUrl : null, annotation.Url);
        Assert.IsInstanceOfType<TextCitation>(annotation.RawRepresentation);
        Assert.IsTrue(JsonElement.DeepEquals(citation, ((TextCitation)annotation.RawRepresentation).Json));
        Assert.AreEqual(type, annotation.AdditionalProperties!["anthropic.citation_type"]);
        string[] fields = type switch
        {
            "char_location" => ["document_index", "start_char_index", "end_char_index"],
            "page_location" => ["document_index", "start_page_number", "end_page_number"],
            "content_block_location" => ["document_index", "start_block_index", "end_block_index"],
            "search_result_location" => ["search_result_index", "source", "start_block_index", "end_block_index"],
            "web_search_result_location" => ["encrypted_index"],
            _ => throw new InvalidOperationException(type)
        };
        Assert.HasCount(fields.Length + 1, annotation.AdditionalProperties);
        foreach (string field in fields)
        {
            object? actual = annotation.AdditionalProperties["anthropic." + field];
            JsonElement expected = citation.GetProperty(field);
            if (expected.ValueKind == JsonValueKind.Number)
            {
                Assert.IsInstanceOfType<long>(actual);
                Assert.AreEqual(expected.GetInt64(), (long)actual);
            }
            else
            {
                Assert.AreEqual(expected.GetString(), actual);
            }
        }
    }

    private static void AssertNative(AIContent content, string expected)
    {
        Assert.IsInstanceOfType<ContentBlockParam>(content.RawRepresentation);
        JsonElement actual = JsonSerializer.SerializeToElement((ContentBlockParam)content.RawRepresentation);
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expected), actual),
            $"Expected native block: {expected}\nActual: {actual}");
    }

    private static async Task AssertReplay(AnthropicMessagesChatClient client, ScriptedHttpHandler handler, ChatResponse response, string[] blocks)
    {
        Assert.HasCount(1, handler.Requests);
        ChatResponse next = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Question"), response.Messages.Single(), new ChatMessage(ChatRole.User, "Continue")], Budget());
        Assert.AreEqual("ok", next.Text);
        Assert.HasCount(2, handler.Requests);
        AssertReplayedBlocks(handler, blocks);
    }

    private static void AssertReplayedBlocks(ScriptedHttpHandler handler, string[] expected)
    {
        JsonElement request = JsonElement.Parse(handler.Requests[1].Body!);
        JsonElement[] actual = request.GetProperty("messages").EnumerateArray()
            .Single(message => message.GetProperty("role").GetString() == "assistant")
            .GetProperty("content").EnumerateArray().ToArray();
        Assert.HasCount(expected.Length, actual, "Each completed block must replay exactly once.");
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expected[i]), actual[i]), $"Replay changed block {i}: {actual[i]}");
        }
    }

    private static string Citation(string type, bool nullFields = false, bool invalidSource = false)
    {
        const long index = (long)int.MaxValue + 17;
        JsonObject citation = new() { ["type"] = type, ["cited_text"] = "Source snippet", ["provider_details"] = new JsonObject { ["opaque"] = "kept", ["revision"] = 2 } };
        if (type is "char_location" or "page_location" or "content_block_location")
        {
            citation["document_index"] = index;
            citation["document_title"] = nullFields ? null : "Document title";
            citation["file_id"] = nullFields ? null : "file-native";
        }
        else
        {
            citation["title"] = nullFields ? null : "Search title";
        }

        switch (type)
        {
            case "char_location":
                citation["start_char_index"] = index + 1;
                citation["end_char_index"] = index + 4;
                break;
            case "page_location":
                citation["start_page_number"] = index + 1;
                citation["end_page_number"] = index + 4;
                break;
            case "content_block_location":
                citation["start_block_index"] = index + 1;
                citation["end_block_index"] = index + 4;
                break;
            case "search_result_location":
                citation["search_result_index"] = index;
                citation["source"] = invalidSource ? "unparseable source string" : "https://example.com/search";
                citation["start_block_index"] = index + 1;
                citation["end_block_index"] = index + 4;
                break;
            case "web_search_result_location":
                citation["encrypted_index"] = "encrypted-native-index+/=";
                citation["url"] = invalidSource ? "unparseable source string" : "https://example.com/web";
                break;
        }

        return citation.ToJsonString();
    }

    private static string NativeText(string text, string? citations = null) => $$"""
                                                                                 {"type":"text","text":{{JsonSerializer.Serialize(text)}},"provider_context":{"opaque":[1,"kept",null]}{{(citations is null ? "" : ",\"citations\":" + citations)}}}
                                                                                 """;

    private static string Array(params string[] values) => "[" + string.Join(",", values) + "]";

    private static ScriptedHttpHandler Handler(bool streaming, string[] blocks, string sse)
    {
        int requests = 0;
        return new ScriptedHttpHandler((_, _) => Task.FromResult(++requests == 1
            ? streaming ? SseResponse(sse) : ScriptedHttpHandler.JsonResponse(Response(blocks))
            : ScriptedHttpHandler.JsonResponse(MessageResponse(CanonicalUsage))));
    }

    private static string Response(string[] blocks) => $$"""
                                                         {"id":"msg1","type":"message","role":"assistant","model":"test-model","content":{{Array(blocks)}},
                                                          "stop_reason":"max_tokens","stop_sequence":null,"usage":{{CanonicalUsage}}}
                                                         """;

    private static string BlockStart(long index, string block) => $$$"""{"type":"content_block_start","index":{{{index}}},"content_block":{{{block}}}}""";
    private static string BlockStop(long index) => $$"""{"type":"content_block_stop","index":{{index}}}""";
    private static string TextDelta(long index, string text) => Delta(index, $$"""{"type":"text_delta","text":{{JsonSerializer.Serialize(text)}}}""");
    private static string CitationDelta(long index, string citation) => Delta(index, $$$"""{"type":"citations_delta","citation":{{{citation}}}}""");
    private static string Delta(long index, string delta) => $$$"""{"type":"content_block_delta","index":{{{index}}},"delta":{{{delta}}}}""";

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
