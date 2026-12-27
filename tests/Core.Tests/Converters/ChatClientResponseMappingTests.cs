using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class ChatClientResponseMappingTests
{
    private const string CitedMessage = """
                                        {"type":"message","id":"msg1","role":"assistant","status":"completed",
                                         "content":[{"type":"output_text","text":"North Bend news.",
                                         "annotations":[{"type":"url_citation","url":"https://example.com/news","title":"North Bend news","start_index":0,"end_index":16}]}]}
                                        """;

    private const string AnswerMessage = """
                                         {"type":"message","id":"msg2","role":"assistant","status":"completed",
                                          "content":[{"type":"output_text","text":"Cloudy, 16 C.","annotations":[]}]}
                                         """;

    private const string FirstReasoning = """
                                          {"type":"reasoning","id":"rs1","summary":[{"type":"summary_text","text":"first"}],"encrypted_content":"signature-one"}
                                          """;

    private const string SecondReasoning = """
                                           {"type":"reasoning","id":"rs2","summary":[{"type":"summary_text","text":"second"}],"encrypted_content":"signature-two"}
                                           """;

    private const string FunctionCall = """
                                        {"type":"function_call","id":"fc1","call_id":"call1","name":"lookup","arguments":"{\"query\":\"North Bend\"}"}
                                        """;

    private const string CompletionAnswer = """
                                            {"id":"chat2","object":"chat.completion","created":1700000000,"model":"test-model",
                                             "choices":[{"index":0,"message":{"role":"assistant","content":"Cloudy, 16 C."},"finish_reason":"stop"}],
                                             "usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12}}
                                            """;

    private const string CreatedEvent = """
                                        {"type":"response.created","sequence_number":0,"response":{"id":"resp1","object":"response","created_at":1700000000,"status":"in_progress","model":"test-model","output":[]}}
                                        """;

    private const string AnthropicMessageStart = """
                                                 {"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":0}}}
                                                 """;

    private const string AnthropicMessageStop = """{"type":"message_stop"}""";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Responses_PreserveKnownCitationsWithoutDuplicatingText(bool streaming)
    {
        string json = ResponseEnvelope($"[{CitedMessage}]");
        string sse = Sse(
            CreatedEvent,
            """{"type":"response.output_text.delta","sequence_number":1,"item_id":"msg1","output_index":0,"content_index":0,"delta":"North "}""",
            """{"type":"response.output_text.delta","sequence_number":2,"item_id":"msg1","output_index":0,"content_index":0,"delta":"Bend news."}""",
            $$"""{"type":"response.output_item.done","sequence_number":3,"output_index":0,"item":{{CitedMessage}}}""",
            $$"""{"type":"response.completed","sequence_number":4,"response":{{json}}}""");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            streaming ? EventStream(sse) : ScriptedHttpHandler.JsonResponse(json)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = new(Sdk(http).GetResponsesClient(), ModelRegistry.OpenAI.Gpt61Sol);

        ChatResponse response = streaming
            ? (await CollectUpdatesAsync(client)).ToChatResponseWithRawRepresentation()
            : await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Search for North Bend news.")], RequestOptions(client));

        Assert.HasCount(1, response.Messages);
        Assert.AreEqual(ChatRole.Assistant, response.Messages[0].Role);
        Assert.AreEqual("North Bend news.", response.Text);
        CitationAnnotation citation = response.Messages[0].Contents.OfType<TextContent>()
            .SelectMany(content => content.Annotations ?? []).OfType<CitationAnnotation>().Single();
        Assert.AreEqual(new Uri("https://example.com/news"), citation.Url);
        Assert.AreEqual("North Bend news", citation.Title);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Responses_FunctionCallsAndSignedReasoningSurviveReplay(bool streaming)
    {
        string initial = ResponseEnvelope($"[{FirstReasoning},{SecondReasoning},{FunctionCall}]");
        string sse = Sse(
            CreatedEvent,
            """{"type":"response.reasoning_summary_text.delta","sequence_number":1,"item_id":"rs1","output_index":0,"summary_index":0,"delta":"first"}""",
            $$"""{"type":"response.output_item.done","sequence_number":2,"output_index":0,"item":{{FirstReasoning}}}""",
            """{"type":"response.reasoning_summary_text.delta","sequence_number":3,"item_id":"rs2","output_index":1,"summary_index":0,"delta":"second"}""",
            $$"""{"type":"response.output_item.done","sequence_number":4,"output_index":1,"item":{{SecondReasoning}}}""",
            """{"type":"response.output_item.added","sequence_number":5,"output_index":2,"item":{"type":"function_call","id":"fc1","call_id":"call1","name":"lookup","arguments":""}}""",
            """{"type":"response.function_call_arguments.delta","sequence_number":6,"item_id":"fc1","output_index":2,"delta":"{\"query\":\"North"}""",
            """{"type":"response.function_call_arguments.delta","sequence_number":7,"item_id":"fc1","output_index":2,"delta":" Bend\"}"}""",
            """{"type":"response.function_call_arguments.done","sequence_number":8,"item_id":"fc1","output_index":2,"arguments":"{\"query\":\"North Bend\"}"}""",
            $$"""{"type":"response.output_item.done","sequence_number":9,"output_index":2,"item":{{FunctionCall}}}""",
            $$"""{"type":"response.completed","sequence_number":10,"response":{{initial}}}""");
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? streaming ? EventStream(sse) : ScriptedHttpHandler.JsonResponse(initial)
            : ScriptedHttpHandler.JsonResponse(ResponseEnvelope($"[{AnswerMessage}]"))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = new(Sdk(http).GetResponsesClient(), ModelRegistry.OpenAI.Gpt61Sol);
        StreamingFunctionCallAccumulator functions = new();
        ChatResponse response = streaming
            ? (await CollectUpdatesAsync(client, functions)).ToChatResponseWithRawRepresentation()
            : await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Look up the weather.")], RequestOptions(client));

        Assert.HasCount(1, response.Messages);
        ChatMessage assistant = response.Messages[0];
        Assert.AreEqual(ChatRole.Assistant, assistant.Role);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.AreEqual("North Bend", call.Arguments!["query"]);
        if (streaming)
        {
            AssertCollectedCallsMatch(functions, response);
        }

        TextReasoningContent[] signed = assistant.Contents.OfType<TextReasoningContent>()
            .Where(content => content.ProtectedData is not null).ToArray();
        CollectionAssert.AreEqual(new[] { "signature-one", "signature-two" },
            signed.Select(content => content.ProtectedData).ToArray());
        Assert.IsTrue(signed.All(content => content.RawRepresentation is not null));

        ChatResponse final = await client.GetResponseAsync([
            new ChatMessage(ChatRole.User, "Look up the weather."), assistant,
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])
        ], RequestOptions(client));
        Assert.AreEqual("Cloudy, 16 C.", final.Text);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        JsonElement[] reasoning = input.Where(item => item.GetProperty("type").GetString() == "reasoning").ToArray();
        CollectionAssert.AreEqual(new[] { "rs1", "rs2" }, reasoning.Select(item => item.GetProperty("id").GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "signature-one", "signature-two" },
            reasoning.Select(item => item.GetProperty("encrypted_content").GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "first", "second" },
            reasoning.Select(item => item.GetProperty("summary")[0].GetProperty("text").GetString()).ToArray());
        JsonElement replayedCall = input.Single(item => item.GetProperty("type").GetString() == "function_call");
        Assert.AreEqual("call1", replayedCall.GetProperty("call_id").GetString());
        Assert.AreEqual("lookup", replayedCall.GetProperty("name").GetString());
        using JsonDocument arguments = JsonDocument.Parse(replayedCall.GetProperty("arguments").GetString()!);
        Assert.AreEqual("North Bend", arguments.RootElement.GetProperty("query").GetString());
        JsonElement result = input.Single(item => item.GetProperty("type").GetString() == "function_call_output");
        Assert.AreEqual("call1", result.GetProperty("call_id").GetString());
        Assert.AreEqual("Cloudy, 16 C.", result.GetProperty("output").GetString());
    }

    [TestMethod]
    public async Task StreamingCompletions_ReassembleFunctionArgumentsAndReplayAssistantAndToolResult()
    {
        string sse = Sse(
            """{"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"checking","tool_calls":[{"index":0,"id":"call1","type":"function","function":{"name":"lookup","arguments":"{\"query\":\"North"}}]},"finish_reason":null}]}""",
            """{"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":" Bend\"}"}}]},"finish_reason":null}]}""",
            """{"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12}}""",
            "[DONE]");
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? EventStream(sse)
            : ScriptedHttpHandler.JsonResponse(CompletionAnswer)));
        using HttpClient http = new(handler);
        ModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax, ModelPublishers.DeepSeek);
        using OpenAICompletionsChatClient client = new(Sdk(http).GetChatClient(model.Id), model);
        StreamingFunctionCallAccumulator functions = new();
        ChatResponse response = (await CollectUpdatesAsync(client, functions)).ToChatResponseWithRawRepresentation();
        AssertCollectedCallsMatch(functions, response);

        Assert.HasCount(1, response.Messages);
        ChatMessage assistant = response.Messages[0];
        Assert.AreEqual(ChatRole.Assistant, assistant.Role);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.AreEqual("checking", assistant.ReasoningText);
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.AreEqual("North Bend", call.Arguments!["query"]);

        ChatResponse final = await client.GetResponseAsync([
            new ChatMessage(ChatRole.User, "Look up the weather."), assistant,
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])
        ], RequestOptions(client));
        Assert.AreEqual("Cloudy, 16 C.", final.Text);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        JsonElement replayedAssistant = messages.Single(message => message.GetProperty("role").GetString() == "assistant");
        Assert.AreEqual("checking", replayedAssistant.GetProperty("reasoning_content").GetString());
        JsonElement replayedCall = replayedAssistant.GetProperty("tool_calls")[0];
        Assert.AreEqual("call1", replayedCall.GetProperty("id").GetString());
        Assert.AreEqual("lookup", replayedCall.GetProperty("function").GetProperty("name").GetString());
        using JsonDocument arguments = JsonDocument.Parse(replayedCall.GetProperty("function").GetProperty("arguments").GetString()!);
        Assert.AreEqual("North Bend", arguments.RootElement.GetProperty("query").GetString());
        JsonElement result = messages.Single(message => message.GetProperty("role").GetString() == "tool");
        Assert.AreEqual("call1", result.GetProperty("tool_call_id").GetString());
        Assert.AreEqual("Cloudy, 16 C.", result.GetProperty("content").GetString());
    }

    [TestMethod]
    [DataRow("first")]
    [DataRow(" first ")]
    [DataRow("\tfirst\r\n")]
    [DataRow("\u00A0first\u2003")]
    [DataRow(" \t\r\n")]
    [DataRow("")]
    public async Task Anthropic_NonStreamingPreservesSignedThinkingThroughToolExchange(string thinking)
    {
        string content = $$$"""
                            [{"type":"thinking","thinking":{{{JsonSerializer.Serialize(thinking)}}},"signature":"signature-one"},
                             {"type":"thinking","thinking":"second","signature":"signature-two"},
                             {"type":"redacted_thinking","data":"encrypted"},
                             {"type":"tool_use","id":"call1","name":"lookup","input":{"query":"North Bend"}}]
                            """;
        string answer = AnthropicResponseEnvelope("""[{"type":"text","text":"Cloudy, 16 C."}]""");
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            AnthropicResponseEnvelope(content, "tool_use"), answer);
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Look up the weather.")], RequestOptions(client));

        ChatMessage assistant = response.Messages.Single();
        Assert.AreEqual(ChatRole.Assistant, assistant.Role);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.AreEqual(thinking + "second", assistant.ReasoningText);
        TextReasoningContent[] reasoning = assistant.Contents.OfType<TextReasoningContent>().ToArray();
        Assert.HasCount(3, reasoning);
        CollectionAssert.AreEqual(new[] { thinking, "second" }, reasoning.Take(2).Select(item => item.Text).ToArray());
        CollectionAssert.AreEqual(new[] { "signature-one", "signature-two", "encrypted" },
            reasoning.Select(item => item.ProtectedData).ToArray());
        AssertAnthropicRawBlocks(assistant, content);
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.AreEqual("North Bend", call.Arguments!["query"]);

        ChatResponse final = await client.GetResponseAsync([
            new ChatMessage(ChatRole.User, "Look up the weather."), assistant,
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])
        ], RequestOptions(client));
        Assert.AreEqual("Cloudy, 16 C.", final.Text);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        JsonElement replayedAssistant = messages.Single(message => message.GetProperty("role").GetString() == "assistant");
        using JsonDocument original = JsonDocument.Parse(content);
        Assert.IsTrue(JsonElement.DeepEquals(original.RootElement, replayedAssistant.GetProperty("content")),
            "Thinking text, signatures, redacted data, tool input, and block order must survive replay unchanged.");
        JsonElement result = messages.SelectMany(message => message.GetProperty("content").EnumerateArray())
            .Single(block => block.GetProperty("type").GetString() == "tool_result");
        Assert.AreEqual("call1", result.GetProperty("tool_use_id").GetString());
        Assert.AreEqual("Cloudy, 16 C.", result.GetProperty("content").GetString());
    }

    [TestMethod]
    [DataRow("first ", "second")]
    [DataRow(" first", "second ")]
    [DataRow("\tfirst\r\n", "\nsecond\t")]
    [DataRow("\u00A0first\u2003", "\u2003second\u00A0")]
    public async Task Anthropic_NonStreamingPreservesTextAndBlockBoundariesThroughReplay(string first, string second)
    {
        string content = $$"""
                           [{"type":"text","text":{{JsonSerializer.Serialize(first)}}},
                            {"type":"text","text":{{JsonSerializer.Serialize(second)}}}]
                           """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            AnthropicResponseEnvelope(content), AnthropicResponseEnvelope("""[{"type":"text","text":"ok"}]"""));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], RequestOptions(client));

        ChatMessage assistant = response.Messages.Single();
        Assert.AreEqual(first + second, response.Text);
        CollectionAssert.AreEqual(new[] { first, second },
            assistant.Contents.OfType<TextContent>().Select(item => item.Text).ToArray());
        AssertAnthropicRawBlocks(assistant, content);

        ChatResponse final = await client.GetResponseAsync([
            new ChatMessage(ChatRole.User, "question"), assistant, new ChatMessage(ChatRole.User, "follow up")
        ], RequestOptions(client));
        Assert.AreEqual("ok", final.Text);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement replayedAssistant = request.RootElement.GetProperty("messages").EnumerateArray()
            .Single(message => message.GetProperty("role").GetString() == "assistant");
        using JsonDocument original = JsonDocument.Parse(content);
        Assert.IsTrue(JsonElement.DeepEquals(original.RootElement, replayedAssistant.GetProperty("content")),
            "Each text block must retain its original whitespace and position during replay.");
    }

    [TestMethod]
    [DataRow("", false)]
    [DataRow(" \t\r\n", false)]
    [DataRow("\u00A0\u2003", false)]
    [DataRow("", true)]
    [DataRow(" \t\r\n", true)]
    [DataRow("\u00A0\u2003", true)]
    public async Task Anthropic_NonStreamingFiltersOnlyUncitedEmptyText(string text, bool withCitations)
    {
        const string citation = """
                                {"type":"web_search_result_location","url":"https://example.com/news","title":"North Bend news",
                                 "cited_text":"North Bend","encrypted_index":"encrypted-index"}
                                """;
        string citations = withCitations ? $",\"citations\":[{citation}]" : string.Empty;
        string content = $$"""[{"type":"text","text":{{JsonSerializer.Serialize(text)}}{{citations}}}]""";
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(AnthropicResponseEnvelope(content));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], RequestOptions(client));

        ChatMessage assistant = response.Messages.Single();
        Assert.HasCount(withCitations ? 1 : 0, assistant.Contents);
        if (!withCitations)
        {
            return;
        }

        TextContent retained = (TextContent)assistant.Contents.Single();
        Assert.AreEqual(text, retained.Text);
        Assert.AreEqual(text, response.Text);
        ContentBlockParam raw = (ContentBlockParam)retained.RawRepresentation!;
        Assert.IsTrue(raw.TryPickText(out TextBlockParam? block));
        Assert.AreEqual(text, block.Text);
        CitationAnnotation annotation = retained.Annotations!.OfType<CitationAnnotation>().Single();
        Assert.AreEqual(new Uri("https://example.com/news"), annotation.Url);
        Assert.AreEqual("North Bend news", annotation.Title);
        Assert.AreEqual("North Bend", annotation.Snippet);
    }

    [TestMethod]
    public async Task StreamingAnthropic_ReplaysOnlyOriginalSignedThinkingBlocks()
    {
        string sse = Sse(
            """{"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":0}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":" first "}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"signature-one"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"thinking","thinking":"","signature":""}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"thinking_delta","thinking":"second"}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"signature_delta","signature":"signature-two"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"call1","name":"lookup","input":{}}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"query\":\"North"}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":" Bend\"}"}}""",
            """{"type":"content_block_stop","index":2}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use","stop_sequence":null},"usage":{"input_tokens":10,"output_tokens":2}}""",
            """{"type":"message_stop"}""");
        const string answer = """
                              {"id":"msg2","type":"message","role":"assistant","model":"test-model",
                               "content":[{"type":"text","text":"Cloudy, 16 C."}],"stop_reason":"end_turn","stop_sequence":null,
                               "usage":{"input_tokens":10,"output_tokens":2}}
                              """;
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? EventStream(sse)
            : ScriptedHttpHandler.JsonResponse(answer)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = new(new Anthropic.AnthropicClient
        {
            ApiKey = "test-key", HttpClient = http, MaxRetries = 0
        }, ModelRegistry.Anthropic.ClaudeHaiku55);
        StreamingFunctionCallAccumulator functions = new();
        ChatResponse response = (await CollectUpdatesAsync(client, functions)).ToChatResponseWithRawRepresentation();
        AssertCollectedCallsMatch(functions, response);

        Assert.HasCount(1, response.Messages);
        ChatMessage assistant = response.Messages[0];
        Assert.AreEqual(ChatRole.Assistant, assistant.Role);
        Assert.AreEqual(" first second", assistant.ReasoningText);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.AreEqual("North Bend", call.Arguments!["query"]);
        ChatResponse final = await client.GetResponseAsync([
            new ChatMessage(ChatRole.User, "Look up the weather."), assistant,
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])
        ], RequestOptions(client));
        Assert.AreEqual("Cloudy, 16 C.", final.Text);

        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement replayedAssistant = request.RootElement.GetProperty("messages").EnumerateArray()
            .Single(message => message.GetProperty("role").GetString() == "assistant");
        JsonElement[] thinking = replayedAssistant.GetProperty("content").EnumerateArray()
            .Where(block => block.GetProperty("type").GetString() == "thinking").ToArray();
        Assert.HasCount(2, thinking, "Unsigned display deltas must not become additional thinking blocks during replay.");
        CollectionAssert.AreEqual(new[] { " first ", "second" },
            thinking.Select(block => block.GetProperty("thinking").GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "signature-one", "signature-two" },
            thinking.Select(block => block.GetProperty("signature").GetString()).ToArray());
    }

    [TestMethod]
    public async Task StreamingAnthropic_TruncatedToolInputPreservesTextAndCompletionMetadata()
    {
        const string partialJson = """{"location":"Pa""";
        string sse = Sse(
            AnthropicMessageStart,
            """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Checking the weather. "}}""",
            AnthropicBlockStop(0),
            AnthropicToolStart(1, "call1", "lookup", "{}"),
            AnthropicInputDelta(1, partialJson),
            AnthropicBlockStop(1),
            AnthropicMessageDelta("max_tokens"),
            AnthropicMessageStop);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(EventStream(sse)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        List<ChatResponseUpdate> updates = await CollectUpdatesAsync(client);

        ChatResponseUpdate terminal = updates[^1];
        Assert.AreEqual(ChatRole.Assistant, terminal.Role);
        Assert.AreEqual(ChatFinishReason.Length, terminal.FinishReason);
        Assert.AreEqual("msg1", terminal.ResponseId);
        Assert.AreEqual("test-model", terminal.ModelId);
        Assert.IsNotNull(terminal.CreatedAt);
        Assert.IsTrue(terminal.CreatedAt >= before && terminal.CreatedAt <= DateTimeOffset.UtcNow);
        UsageDetails usage = terminal.Contents.OfType<UsageContent>().Single().Details;
        Assert.AreEqual(10L, usage.InputTokenCount);
        Assert.AreEqual(2L, usage.OutputTokenCount);
        Assert.AreEqual(12L, usage.TotalTokenCount);
        ErrorContent error = terminal.Contents.OfType<ErrorContent>().Single();
        Assert.IsEmpty(terminal.Contents.OfType<FunctionCallContent>());
        AssertAnthropicToolInputError(error, 1, "call1", "lookup", "{}", partialJson);

        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual("Checking the weather. ", response.Text);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual(terminal.ResponseId, response.ResponseId);
        Assert.AreEqual(terminal.ModelId, response.ModelId);
        Assert.AreEqual(terminal.CreatedAt, response.CreatedAt);
        Assert.AreEqual(usage.InputTokenCount, response.Usage!.InputTokenCount);
        Assert.AreEqual(usage.OutputTokenCount, response.Usage.OutputTokenCount);
        Assert.AreEqual(usage.TotalTokenCount, response.Usage.TotalTokenCount);
        ChatMessage assistant = response.Messages.Single();
        Assert.AreEqual(ChatRole.Assistant, assistant.Role);
        Assert.AreSame(error, assistant.Contents.OfType<ErrorContent>().Single());
        Assert.IsEmpty(assistant.Contents.OfType<FunctionCallContent>());
    }

    [TestMethod]
    [DataRow("{", "")]
    [DataRow("{\"location\":\"", "Pa")]
    [DataRow("{\"value\":", "truX}")]
    [DataRow("{}", " trailing")]
    [DataRow(" \t", "\r\n")]
    [DataRow("[1,", "{\"value\":true}]")]
    [DataRow("\"val", "ue\"")]
    [DataRow("1", ".25")]
    [DataRow("tr", "ue")]
    [DataRow("fal", "se")]
    [DataRow("nu", "ll")]
    public async Task StreamingAnthropic_UnusableToolInputIsDiagnosticAndPreservesExactFragments(string first, string second)
    {
        const string startInput = """{"placeholder":"must not execute"}""";
        string sse = AnthropicToolStream(startInput, "max_tokens", first, second);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(EventStream(sse)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);
        StreamingFunctionCallAccumulator functions = new();

        List<ChatResponseUpdate> updates = await CollectUpdatesAsync(client, functions);

        ChatResponseUpdate terminal = updates.Single();
        Assert.AreEqual(ChatFinishReason.Length, terminal.FinishReason);
        ErrorContent error = terminal.Contents.OfType<ErrorContent>().Single();
        AssertAnthropicToolInputError(error, 0, "call1", "lookup", startInput, first + second);
        Assert.IsEmpty(terminal.Contents.OfType<FunctionCallContent>());
        Assert.IsEmpty(functions.Calls);
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual("msg1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        Assert.AreSame(error, response.Messages.Single().Contents.OfType<ErrorContent>().Single());
        Assert.IsEmpty(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>());
    }

    [TestMethod]
    [DataRow("tool_use")]
    [DataRow("max_tokens")]
    public async Task StreamingAnthropic_CompleteToolInputNormalizesArgumentsRegardlessOfStopReason(string stopReason)
    {
        const string first = """{"query":"weather","pastDays":7,"fraction":1.25,"enabled":true,"disabled":false,"empty":null,"options":{"region":"US","days":[""";
        const string second = """1,2]},"items":["a",{"value":false},null]}""";
        string sse = AnthropicToolStream("""{"placeholder":"replace me"}""", stopReason, first, second);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(EventStream(sse)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);
        StreamingFunctionCallAccumulator functions = new();

        List<ChatResponseUpdate> updates = await CollectUpdatesAsync(client, functions);
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();

        Assert.AreEqual(stopReason == "max_tokens" ? ChatFinishReason.Length : ChatFinishReason.ToolCalls, response.FinishReason);
        AssertCollectedCallsMatch(functions, response);
        ChatMessage assistant = response.Messages.Single();
        Assert.IsEmpty(assistant.Contents.OfType<ErrorContent>());
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.IsNotNull(call.Arguments);
        Assert.HasCount(8, call.Arguments);
        Assert.AreEqual("weather", call.Arguments["query"]);
        Assert.AreEqual(7d, call.Arguments["pastDays"]);
        Assert.AreEqual(1.25d, call.Arguments["fraction"]);
        Assert.AreEqual(true, call.Arguments["enabled"]);
        Assert.AreEqual(false, call.Arguments["disabled"]);
        Assert.IsNull(call.Arguments["empty"]);
        JsonElement options = (JsonElement)call.Arguments["options"]!;
        Assert.AreEqual("US", options.GetProperty("region").GetString());
        Assert.AreEqual(2, options.GetProperty("days")[1].GetInt32());
        JsonElement items = (JsonElement)call.Arguments["items"]!;
        Assert.AreEqual("a", items[0].GetString());
        Assert.IsFalse(items[1].GetProperty("value").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, items[2].ValueKind);
    }

    [TestMethod]
    [DataRow("{}", null, null, "{}")]
    [DataRow("{}", "", "", "{}")]
    [DataRow("{\"query\":\"start\",\"count\":2,\"options\":{\"enabled\":true}}", null, null,
        "{\"query\":\"start\",\"count\":2,\"options\":{\"enabled\":true}}")]
    [DataRow("{\"query\":\"start\",\"count\":2,\"options\":{\"enabled\":true}}", "", "",
        "{\"query\":\"start\",\"count\":2,\"options\":{\"enabled\":true}}")]
    [DataRow("{\"placeholder\":true}", "{", "}", "{}")]
    [DataRow("{\"placeholder\":true}", "{\"query\":", "\"delta\"}", "{\"query\":\"delta\"}")]
    public async Task StreamingAnthropic_EmptyFragmentsPreserveStartInputAndUsableFragmentsReplaceIt(
        string startInput, string? first, string? second, string expectedInput)
    {
        string sse = AnthropicToolStream(startInput, "tool_use", first is null ? [] : [first, second!]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(EventStream(sse)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);
        StreamingFunctionCallAccumulator functions = new();

        List<ChatResponseUpdate> updates = await CollectUpdatesAsync(client, functions);
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();

        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        AssertCollectedCallsMatch(functions, response);
        ChatMessage assistant = response.Messages.Single();
        Assert.IsEmpty(assistant.Contents.OfType<ErrorContent>());
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.IsNotNull(call.Arguments);
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expectedInput), JsonSerializer.SerializeToElement(call.Arguments)));
        if (expectedInput == "{}")
        {
            Assert.IsEmpty(call.Arguments);
        }

        if (call.Arguments.TryGetValue("count", out object? count))
        {
            Assert.AreEqual(2d, count);
        }

        if (call.Arguments.TryGetValue("options", out object? options))
        {
            Assert.IsInstanceOfType<JsonElement>(options);
        }
    }

    [TestMethod]
    public async Task StreamingAnthropic_MixedToolBlocksCompleteIndependentlyInCompletionOrder()
    {
        string sse = Sse(
            AnthropicMessageStart,
            AnthropicToolStart(0, "call0", "first", "{}"),
            AnthropicInputDelta(0, """{"value":"""),
            AnthropicToolStart(1, "call1", "truncated", """{"placeholder":true}"""),
            AnthropicInputDelta(1, """{"cut":"""),
            AnthropicToolStart(2, "call2", "second", "{}"),
            AnthropicInputDelta(2, """{"value":2}"""),
            AnthropicToolStart(3, "call3", "array", "{}"),
            AnthropicInputDelta(3, "["),
            AnthropicInputDelta(0, "0}"),
            AnthropicInputDelta(3, "3]"),
            AnthropicBlockStop(2),
            AnthropicBlockStop(1),
            AnthropicBlockStop(0),
            AnthropicBlockStop(3),
            AnthropicMessageDelta("max_tokens"),
            AnthropicMessageStop);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(EventStream(sse)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);
        StreamingFunctionCallAccumulator functions = new();

        List<ChatResponseUpdate> updates = await CollectUpdatesAsync(client, functions);

        ChatResponseUpdate terminal = updates.Single();
        AIContent[] tools = terminal.Contents.Where(content => content is not UsageContent).ToArray();
        Assert.HasCount(4, tools);
        FunctionCallContent second = (FunctionCallContent)tools[0];
        ErrorContent truncated = (ErrorContent)tools[1];
        FunctionCallContent first = (FunctionCallContent)tools[2];
        ErrorContent array = (ErrorContent)tools[3];
        Assert.AreEqual("call2", second.CallId);
        Assert.AreEqual("second", second.Name);
        Assert.AreEqual(2d, second.Arguments!["value"]);
        Assert.AreEqual("call0", first.CallId);
        Assert.AreEqual("first", first.Name);
        Assert.AreEqual(0d, first.Arguments!["value"]);
        AssertAnthropicToolInputError(truncated, 1, "call1", "truncated", """{"placeholder":true}""", """{"cut":""");
        AssertAnthropicToolInputError(array, 3, "call3", "array", "{}", "[3]");
        CollectionAssert.AreEqual(new[] { second, first }, functions.Calls.ToArray());
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        CollectionAssert.AreEqual(tools, response.Messages.Single().Contents.ToArray());
        AssertCollectedCallsMatch(functions, response);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StreamingAnthropic_ToolInputErrorsSurviveHistoryAndSerializationWithoutReplayingTools(bool replayDeserialized)
    {
        const string originalBlock = """
                                     {"type":"tool_use","id":"call1","name":"lookup","input":{"placeholder":true},
                                      "caller":{"type":"direct"},"toolset_name":"weather","provider_extra":{"value":7}}
                                     """;
        const string partialJson = """{"location":"Pa""";
        string start = $$$"""{"type":"content_block_start","index":1,"content_block":{{{originalBlock}}}}""";
        string sse = Sse(
            AnthropicMessageStart,
            """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Checking the weather."}}""",
            AnthropicBlockStop(0), start, AnthropicInputDelta(1, partialJson), AnthropicBlockStop(1),
            AnthropicMessageDelta("max_tokens"), AnthropicMessageStop);
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? EventStream(sse)
            : ScriptedHttpHandler.JsonResponse(AnthropicResponseEnvelope("""[{"type":"text","text":"Please try again."}]"""))));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);
        Conversation conversation = new(client);
        List<ChatResponseUpdate> updates = [];

        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "question"), RequestOptions(client)))
        {
            updates.Add(update);
        }

        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        ChatMessage assistant = conversation.Messages[1];
        Assert.HasCount(2, conversation.Messages);
        Assert.AreEqual("Checking the weather.", assistant.Text);
        Assert.IsEmpty(assistant.Contents.OfType<FunctionCallContent>());
        ErrorContent error = assistant.Contents.OfType<ErrorContent>().Single();
        Assert.AreSame(error, response.Messages.Single().Contents.OfType<ErrorContent>().Single());
        AssertAnthropicToolInputError(error, 1, "call1", "lookup", """{"placeholder":true}""", partialJson);
        JsonElement snapshot = (JsonElement)error.AdditionalProperties!["anthropic.tool_use_start"]!;
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(originalBlock), snapshot));

        ChatResponse restored = JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response))!;
        ChatMessage restoredAssistant = restored.Messages.Single();
        Assert.AreEqual(assistant.Text, restoredAssistant.Text);
        Assert.IsEmpty(restoredAssistant.Contents.OfType<FunctionCallContent>());
        ErrorContent restoredError = restoredAssistant.Contents.OfType<ErrorContent>().Single();
        Assert.AreEqual(error.ErrorCode, restoredError.ErrorCode);
        Assert.AreEqual(error.Message, restoredError.Message);
        Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(error.AdditionalProperties),
            JsonSerializer.SerializeToElement(restoredError.AdditionalProperties)));
        Assert.AreEqual(ChatFinishReason.Length, restored.FinishReason);
        StreamingFunctionCallAccumulator restoredFunctions = new();
        restoredFunctions.Add(new ChatResponseUpdate(ChatRole.Assistant, restoredAssistant.Contents));
        Assert.IsEmpty(restoredFunctions.Calls);

        ChatResponse final = await client.GetResponseAsync([
            conversation.Messages[0], replayDeserialized ? restoredAssistant : assistant,
            new ChatMessage(ChatRole.User, "continue")
        ], RequestOptions(client));

        Assert.AreEqual("Please try again.", final.Text);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        JsonElement replayedAssistant = messages.Single(message => message.GetProperty("role").GetString() == "assistant");
        JsonElement[] replayedContent = replayedAssistant.GetProperty("content").EnumerateArray().ToArray();
        Assert.HasCount(1, replayedContent);
        Assert.AreEqual("text", replayedContent[0].GetProperty("type").GetString());
        Assert.AreEqual("Checking the weather.", replayedContent[0].GetProperty("text").GetString());
        Assert.IsFalse(messages.SelectMany(message => message.GetProperty("content").EnumerateArray())
            .Any(block => block.GetProperty("type").GetString() == "tool_use"));
        Assert.IsInstanceOfType<ToolUseBlock>(error.RawRepresentation);
    }

    [TestMethod]
    public async Task StreamingAnthropic_SseErrorAfterUnusableToolInputStillPropagates()
    {
        const string providerError = """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""";
        string sse = Sse(
            AnthropicMessageStart,
            """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Checking."}}""",
            AnthropicBlockStop(0), AnthropicToolStart(1, "call1", "lookup", "{}"),
            AnthropicInputDelta(1, "{"), AnthropicBlockStop(1), providerError);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(EventStream(sse)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = AnthropicChatClient(http);
        List<ChatResponseUpdate> updates = [];
        StreamingFunctionCallAccumulator functions = new();

        Anthropic.Exceptions.AnthropicSseException failure =
            await Assert.ThrowsExactlyAsync<Anthropic.Exceptions.AnthropicSseException>(async () =>
            {
                await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")], RequestOptions(client)))
                {
                    updates.Add(update);
                    functions.Add(update);
                }
            });

        StringAssert.Contains(failure.Message, "Overloaded");
        Assert.HasCount(2, updates);
        Assert.AreEqual("Checking.", string.Concat(updates.Select(update => update.Text)));
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(functions.Calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Google_NormalizesFunctionArgumentsAndPreservesSignedReplay(bool streaming)
    {
        const string args = """
                            {"query":"weather","pastDays":7,"sort":"date","numResults":3,"fraction":1.25,
                             "enabled":true,"disabled":false,"empty":null,
                             "options":{"region":"US","days":[1,2]},"items":["a",{"value":false},null]}
                            """;
        string initial = GoogleTestSupport.Response($$"""
                                                      [{"functionCall":{"id":"call1","name":"lookup","args":{{args}}},"thoughtSignature":"c2lnbmF0dXJl"}]
                                                      """);
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? streaming ? EventStream(Sse(initial)) : ScriptedHttpHandler.JsonResponse(initial)
            : ScriptedHttpHandler.JsonResponse(GoogleTestSupport.Response("""[{"text":"Cloudy, 16 C."}]"""))));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        StreamingFunctionCallAccumulator functions = new();

        ChatResponse response = streaming
            ? (await CollectUpdatesAsync(client, functions)).ToChatResponseWithRawRepresentation()
            : await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Look up the weather.")], RequestOptions(client));

        ChatMessage assistant = response.Messages.Single();
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.IsNotNull(call.Arguments);
        Assert.AreEqual("weather", call.Arguments["query"]);
        Assert.AreEqual("date", call.Arguments["sort"]);
        Assert.AreEqual(7d, call.Arguments["pastDays"]);
        Assert.AreEqual(3d, call.Arguments["numResults"]);
        Assert.AreEqual(1.25d, call.Arguments["fraction"]);
        Assert.AreEqual(true, call.Arguments["enabled"]);
        Assert.AreEqual(false, call.Arguments["disabled"]);
        Assert.IsNull(call.Arguments["empty"]);
        JsonElement options = (JsonElement)call.Arguments["options"]!;
        Assert.AreEqual("US", options.GetProperty("region").GetString());
        Assert.AreEqual(2, options.GetProperty("days")[1].GetInt32());
        JsonElement items = (JsonElement)call.Arguments["items"]!;
        Assert.AreEqual("a", items[0].GetString());
        Assert.IsFalse(items[1].GetProperty("value").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, items[2].ValueKind);
        if (streaming)
        {
            AssertCollectedCallsMatch(functions, response);
        }

        Google.GenAI.Types.Part raw = (Google.GenAI.Types.Part)call.RawRepresentation!;
        Assert.IsNotNull(raw.FunctionCall!.Args);
        Assert.AreNotSame<object>(raw.FunctionCall.Args, call.Arguments);
        Assert.IsInstanceOfType<JsonElement>(raw.FunctionCall.Args["query"]);
        Assert.AreEqual("weather", ((JsonElement)raw.FunctionCall.Args["query"]).GetString());
        Assert.AreEqual("c2lnbmF0dXJl", assistant.Contents.OfType<TextReasoningContent>().Single().ProtectedData);
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("signature"), raw.ThoughtSignature!);

        ChatResponse final = await client.GetResponseAsync([
            new ChatMessage(ChatRole.User, "Look up the weather."), assistant,
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])
        ], RequestOptions(client));
        Assert.AreEqual("Cloudy, 16 C.", final.Text);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] contents = request.RootElement.GetProperty("contents").EnumerateArray().ToArray();
        JsonElement[] replayedParts = contents.Single(content => content.GetProperty("role").GetString() == "model")
            .GetProperty("parts").EnumerateArray().ToArray();
        Assert.HasCount(1, replayedParts, "The signature must stay attached to the original function-call part.");
        Assert.AreEqual("c2lnbmF0dXJl", replayedParts[0].GetProperty("thoughtSignature").GetString());
        JsonElement replayedCall = replayedParts[0].GetProperty("functionCall");
        Assert.AreEqual("call1", replayedCall.GetProperty("id").GetString());
        Assert.AreEqual("lookup", replayedCall.GetProperty("name").GetString());
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(args), replayedCall.GetProperty("args")));
        JsonElement result = contents.SelectMany(content => content.GetProperty("parts").EnumerateArray())
            .Single(part => part.TryGetProperty("functionResponse", out _)).GetProperty("functionResponse");
        Assert.AreEqual("call1", result.GetProperty("id").GetString());
        Assert.AreEqual("lookup", result.GetProperty("name").GetString());
        Assert.AreEqual("Cloudy, 16 C.", result.GetProperty("response").GetProperty("result").GetString());
    }

    [TestMethod]
    [DataRow(false, null)]
    [DataRow(true, null)]
    [DataRow(false, "null")]
    [DataRow(true, "null")]
    [DataRow(false, "{}")]
    [DataRow(true, "{}")]
    public async Task Google_PreservesNullAndEmptyFunctionArguments(bool streaming, string? args)
    {
        string argsProperty = args is null ? string.Empty : $",\"args\":{args}";
        string json = GoogleTestSupport.Response("""[{"functionCall":{"name":"lookup"ARGS}}]"""
            .Replace("ARGS", argsProperty, StringComparison.Ordinal));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? EventStream(Sse(json))
            : ScriptedHttpHandler.JsonResponse(json)));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);

        ChatResponse response = streaming
            ? (await CollectUpdatesAsync(client)).ToChatResponseWithRawRepresentation()
            : await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Look up the weather.")], RequestOptions(client));

        FunctionCallContent call = response.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        Assert.IsFalse(string.IsNullOrEmpty(call.CallId));
        Assert.AreEqual("lookup", call.Name);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        if (args == "{}")
        {
            Assert.IsNotNull(call.Arguments);
            Assert.IsEmpty(call.Arguments);
        }
        else
        {
            Assert.IsNull(call.Arguments);
        }
    }

    private static string AnthropicMessageDelta(string stopReason) => $$$"""
                                                                         {"type":"message_delta","delta":{"stop_reason":{{{JsonSerializer.Serialize(stopReason)}}},"stop_sequence":null},"usage":{"input_tokens":10,"output_tokens":2}}
                                                                         """;

    private static string AnthropicToolStart(long index, string id, string name, string input) => $$$"""
                                                                                                     {"type":"content_block_start","index":{{{index}}},"content_block":{"type":"tool_use","id":{{{JsonSerializer.Serialize(id)}}},"name":{{{JsonSerializer.Serialize(name)}}},"input":{{{input}}}}}
                                                                                                     """;

    private static string AnthropicInputDelta(long index, string fragment) => $$$"""
                                                                                 {"type":"content_block_delta","index":{{{index}}},"delta":{"type":"input_json_delta","partial_json":{{{JsonSerializer.Serialize(fragment)}}}}}
                                                                                 """;

    private static string AnthropicBlockStop(long index) => $$"""{"type":"content_block_stop","index":{{index}}}""";

    private static string AnthropicToolStream(string startInput, string stopReason, params string[] fragments)
    {
        List<string> events = [AnthropicMessageStart, AnthropicToolStart(0, "call1", "lookup", startInput)];
        events.AddRange(fragments.Select(fragment => AnthropicInputDelta(0, fragment)));
        events.AddRange([AnthropicBlockStop(0), AnthropicMessageDelta(stopReason), AnthropicMessageStop]);
        return Sse(events.ToArray());
    }

    private static void AssertAnthropicToolInputError(
        ErrorContent error, long index, string id, string name, string startInput, string partialJson)
    {
        Assert.AreEqual("anthropic_tool_input_unusable", error.ErrorCode);
        Assert.AreEqual("Tool input did not form a complete JSON object.", error.Message);
        Assert.IsInstanceOfType<ToolUseBlock>(error.RawRepresentation);
        ToolUseBlock raw = (ToolUseBlock)error.RawRepresentation!;
        Assert.AreEqual(id, raw.ID);
        Assert.AreEqual(name, raw.Name);
        Assert.IsNotNull(error.AdditionalProperties);
        Assert.AreEqual(id, error.AdditionalProperties["anthropic.tool_use_id"]);
        Assert.AreEqual(name, error.AdditionalProperties["anthropic.tool_name"]);
        Assert.AreEqual(index, error.AdditionalProperties["anthropic.content_block_index"]);
        Assert.AreEqual(partialJson, error.AdditionalProperties["anthropic.partial_json"]);
        JsonElement snapshot = (JsonElement)error.AdditionalProperties["anthropic.tool_use_start"]!;
        Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(startInput), snapshot.GetProperty("input")));
        Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(raw), snapshot));
    }

    private static AnthropicMessagesChatClient AnthropicChatClient(HttpClient http)
        => new(new Anthropic.AnthropicClient { ApiKey = "test-key", HttpClient = http, MaxRetries = 0 },
            ModelRegistry.Anthropic.ClaudeHaiku55);

    private static string AnthropicResponseEnvelope(string content, string stopReason = "end_turn") => $$$"""
                                                                                                          {"id":"msg1","type":"message","role":"assistant","model":"test-model","content":{{{content}}},
                                                                                                           "stop_reason":"{{{stopReason}}}","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":2}}
                                                                                                          """;

    private static void AssertAnthropicRawBlocks(ChatMessage message, string content)
    {
        using JsonDocument original = JsonDocument.Parse(content);
        Assert.HasCount(original.RootElement.GetArrayLength(), message.Contents);
        for (int i = 0; i < message.Contents.Count; i++)
        {
            Assert.IsInstanceOfType<ContentBlockParam>(message.Contents[i].RawRepresentation);
            ContentBlockParam raw = (ContentBlockParam)message.Contents[i].RawRepresentation!;
            Assert.IsTrue(JsonElement.DeepEquals(original.RootElement[i], raw.Json), $"Raw block {i} must be preserved.");
        }
    }

    private static string ResponseEnvelope(string output) => """
                                                             {"id":"resp1","object":"response","created_at":1700000000,"status":"completed","model":"test-model","output":OUTPUT,
                                                              "usage":{"input_tokens":10,"output_tokens":2,"total_tokens":12,"input_tokens_details":{"cached_tokens":0},"output_tokens_details":{"reasoning_tokens":1}}}
                                                             """.Replace("OUTPUT", output, StringComparison.Ordinal);

    private static string Sse(params string[] events) => string.Concat(events.Select(json =>
    {
        if (json == "[DONE]")
        {
            return "data: [DONE]\n\n";
        }

        using JsonDocument document = JsonDocument.Parse(json);
        string eventHeader = document.RootElement.TryGetProperty("type", out JsonElement type)
            ? $"event: {type.GetString()}\n"
            : string.Empty;
        return $"{eventHeader}data: {JsonSerializer.Serialize(document.RootElement)}\n\n";
    }));

    private static HttpResponseMessage EventStream(string sse) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
    };

    private static OpenAIClient Sdk(HttpClient http)
        => new(new ApiKeyCredential("test-key"), new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(http) });

    private static void AssertCollectedCallsMatch(StreamingFunctionCallAccumulator functions, ChatResponse response)
    {
        FunctionCallContent[] aggregated = response.Messages.SelectMany(message => message.Contents)
            .OfType<FunctionCallContent>().ToArray();
        Assert.HasCount(aggregated.Length, functions.Calls);
        for (int i = 0; i < aggregated.Length; i++)
        {
            Assert.AreSame(aggregated[i], functions.Calls[i]);
        }
    }

    private static async Task<List<ChatResponseUpdate>> CollectUpdatesAsync(
        IChatClient client, StreamingFunctionCallAccumulator? functions = null)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Look up the weather.")], RequestOptions(client)))
        {
            functions?.Add(update);
            updates.Add(update);
        }

        return updates;
    }
}
