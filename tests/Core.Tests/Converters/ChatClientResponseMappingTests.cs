using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Tests.Providers;
using Simulacrum.AI.Tests.Utilities;

#pragma warning disable OPENAI001

namespace Simulacrum.AI.Tests.Converters;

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
            : await client.GetResponseAsync([new(ChatRole.User, "Search for North Bend news.")]);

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
            : await client.GetResponseAsync([new(ChatRole.User, "Look up the weather.")]);

        Assert.HasCount(1, response.Messages);
        ChatMessage assistant = response.Messages[0];
        Assert.AreEqual(ChatRole.Assistant, assistant.Role);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.AreEqual("North Bend", call.Arguments!["query"]);
        if (streaming) AssertCollectedCallsMatch(functions, response);
        TextReasoningContent[] signed = assistant.Contents.OfType<TextReasoningContent>()
            .Where(content => content.ProtectedData is not null).ToArray();
        CollectionAssert.AreEqual(new[] { "signature-one", "signature-two" },
            signed.Select(content => content.ProtectedData).ToArray());
        Assert.IsTrue(signed.All(content => content.RawRepresentation is not null));

        ChatResponse final = await client.GetResponseAsync([
            new(ChatRole.User, "Look up the weather."), assistant,
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])]);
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
            ? EventStream(sse) : ScriptedHttpHandler.JsonResponse(CompletionAnswer)));
        using HttpClient http = new(handler);
        IModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax, ModelPublishers.DeepSeek);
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
            new(ChatRole.User, "Look up the weather."), assistant,
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])]);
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

        ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "Look up the weather.")]);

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
            new(ChatRole.User, "Look up the weather."), assistant,
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])]);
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

        ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "question")]);

        ChatMessage assistant = response.Messages.Single();
        Assert.AreEqual(first + second, response.Text);
        CollectionAssert.AreEqual(new[] { first, second },
            assistant.Contents.OfType<TextContent>().Select(item => item.Text).ToArray());
        AssertAnthropicRawBlocks(assistant, content);

        ChatResponse final = await client.GetResponseAsync([
            new(ChatRole.User, "question"), assistant, new(ChatRole.User, "follow up")]);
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

        ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "question")]);

        ChatMessage assistant = response.Messages.Single();
        Assert.HasCount(withCitations ? 1 : 0, assistant.Contents);
        if (!withCitations) return;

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
            ? EventStream(sse) : ScriptedHttpHandler.JsonResponse(answer)));
        using HttpClient http = new(handler);
        using AnthropicMessagesChatClient client = new(new global::Anthropic.AnthropicClient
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
            new(ChatRole.User, "Look up the weather."), assistant,
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])]);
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

    private const string CreatedEvent = """
        {"type":"response.created","sequence_number":0,"response":{"id":"resp1","object":"response","created_at":1700000000,"status":"in_progress","model":"test-model","output":[]}}
        """;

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
            : await client.GetResponseAsync([new(ChatRole.User, "Look up the weather.")]);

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
        if (streaming) AssertCollectedCallsMatch(functions, response);

        global::Google.GenAI.Types.Part raw = (global::Google.GenAI.Types.Part)call.RawRepresentation!;
        Assert.IsNotNull(raw.FunctionCall!.Args);
        Assert.AreNotSame<object>(raw.FunctionCall.Args, call.Arguments);
        Assert.IsInstanceOfType<JsonElement>(raw.FunctionCall.Args["query"]);
        Assert.AreEqual("weather", ((JsonElement)raw.FunctionCall.Args["query"]).GetString());
        Assert.AreEqual("c2lnbmF0dXJl", assistant.Contents.OfType<TextReasoningContent>().Single().ProtectedData);
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("signature"), raw.ThoughtSignature!);

        ChatResponse final = await client.GetResponseAsync([
            new(ChatRole.User, "Look up the weather."), assistant,
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "Cloudy, 16 C.")])]);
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
            ? EventStream(Sse(json)) : ScriptedHttpHandler.JsonResponse(json)));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);

        ChatResponse response = streaming
            ? (await CollectUpdatesAsync(client)).ToChatResponseWithRawRepresentation()
            : await client.GetResponseAsync([new(ChatRole.User, "Look up the weather.")]);

        FunctionCallContent call = response.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual(string.Empty, call.CallId);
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

    private static AnthropicMessagesChatClient AnthropicChatClient(HttpClient http)
        => new(new global::Anthropic.AnthropicClient { ApiKey = "test-key", HttpClient = http, MaxRetries = 0 },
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
        if (json == "[DONE]") return "data: [DONE]\n\n";
        using JsonDocument document = JsonDocument.Parse(json);
        string eventHeader = document.RootElement.TryGetProperty("type", out JsonElement type)
            ? $"event: {type.GetString()}\n" : string.Empty;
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
            Assert.AreSame(aggregated[i], functions.Calls[i]);
    }

    private static async Task<List<ChatResponseUpdate>> CollectUpdatesAsync(
        IChatClient client, StreamingFunctionCallAccumulator? functions = null)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new(ChatRole.User, "Look up the weather.")]))
        {
            functions?.Add(update);
            updates.Add(update);
        }
        return updates;
    }
}
