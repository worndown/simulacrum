using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections;
using System.Net;
using System.Text;
using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class CloudToolResultTests
{
    private const string Location = """{"city":"Seattle","country":"US"}""";
    private const string CallId = "call_location";

    [TestMethod]
    [DataRow("Anthropic", false)]
    [DataRow("Anthropic", true)]
    [DataRow("Google", false)]
    [DataRow("Google", true)]
    [DataRow("Completions", false)]
    [DataRow("Completions", true)]
    public async Task Requests_PreserveListValuesOrderAndEmptyResult(string provider, bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(provider, streaming);
        using HttpClient http = new(handler);
        using IChatClient client = Client(provider, http);
        foreach ((object value, string expected) in new (object, string)[]
                 {
                     (new List<AIContent> { new TextContent(Location) }, Location),
                     (new List<AIContent> { new TextContent("first"), new TextContent("second"), new TextContent("first") }, "first\nsecond\nfirst"),
                     (new List<AIContent>(), "[]")
                 })
        {
            FunctionResultContent result = new(CallId, value);
            await SendAsync(client, streaming, Messages(result));
            AssertOutput(provider, handler.Requests[^1], CallId, expected, json: expected == "[]");
            Assert.IsNull(result.RawRepresentation);
        }
    }

    [TestMethod]
    [DataRow("Anthropic", false)]
    [DataRow("Anthropic", true)]
    [DataRow("Google", false)]
    [DataRow("Google", true)]
    [DataRow("Completions", false)]
    [DataRow("Completions", true)]
    public async Task Requests_PreserveStringJsonObjectAndNullDiagnostics(string provider, bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(provider, streaming);
        using HttpClient http = new(handler);
        using IChatClient client = Client(provider, http);
        foreach ((object? value, string expected, bool json) in new (object?, string, bool)[]
                 {
                     ("plain text", "plain text", false),
                     (new TextContent("plain text"), "plain text", false),
                     (JsonElement.Parse("\"Seattle\\nWA\""), "Seattle\nWA", false),
                     (JsonElement.Parse(Location), Location, true),
                     (JsonElement.Parse("[1,true,null]"), "[1,true,null]", true),
                     (JsonElement.Parse("false"), "false", true),
                     (JsonElement.Parse("null"), "null", true),
                     (new LocationResult(), Location, true),
                     (null, "null", true)
                 })
        {
            await SendAsync(client, streaming, Messages(new FunctionResultContent(CallId, value)));
            AssertOutput(provider, handler.Requests[^1], CallId, expected, json);
        }

        FunctionResultContent error = new(CallId, null) { Exception = new InvalidOperationException("Location unavailable.") };
        await SendAsync(client, streaming, Messages(error));
        AssertOutput(provider, handler.Requests[^1], CallId, "Location unavailable.", error: true);
        error.Result = "Detailed tool diagnostic.";
        await SendAsync(client, streaming, Messages(error));
        AssertOutput(provider, handler.Requests[^1], CallId, "Detailed tool diagnostic.", error: true);
    }

    [TestMethod]
    [DataRow("Anthropic", false)]
    [DataRow("Anthropic", true)]
    [DataRow("Google", false)]
    [DataRow("Google", true)]
    [DataRow("Completions", false)]
    [DataRow("Completions", true)]
    public async Task Requests_IgnoreStaleResultsAndReflectCurrentTextAndCallId(string provider, bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(provider, streaming);
        using HttpClient http = new(handler);
        using IChatClient client = Client(provider, http);
        TextContent text = new(Location);
        List<AIContent> contents = [text];
        object raw = StaleResult(provider);
        FunctionResultContent result = new(CallId, contents) { RawRepresentation = raw };
        ChatMessage[] messages = Messages(result);
        if (provider == "Completions")
        {
            messages[^1].RawRepresentation = raw;
        }

        await SendAsync(client, streaming, messages);
        AssertOutput(provider, handler.Requests[^1], CallId, Location);
        text.Text = "changed";
        await SendAsync(client, streaming, messages);
        AssertOutput(provider, handler.Requests[^1], CallId, "changed");
        result.Result = null;
        await SendAsync(client, streaming, messages);
        AssertOutput(provider, handler.Requests[^1], CallId, "null", json: true);
        messages[^1].Contents[0] = new FunctionResultContent("new_call", "new result") { RawRepresentation = raw };
        if (provider == "Google")
        {
            messages[0].Contents[0] = new FunctionCallContent("new_call", "location", new Dictionary<string, object?>());
        }

        await SendAsync(client, streaming, messages);
        AssertOutput(provider, handler.Requests[^1], "new_call", "new result");

        Assert.AreSame(raw, result.RawRepresentation);
        Assert.AreSame(text, contents.Single());
        Assert.IsNull(text.RawRepresentation);
    }

    [TestMethod]
    [DataRow("Anthropic", false)]
    [DataRow("Anthropic", true)]
    [DataRow("Google", false)]
    [DataRow("Google", true)]
    [DataRow("Completions", false)]
    [DataRow("Completions", true)]
    public async Task Requests_PreserveMixedContentAndNativeGoogleMedia(string provider, bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(provider, streaming);
        using HttpClient http = new(handler);
        using IChatClient client = Client(provider, http);
        DataContent image = new(new byte[] { 1, 2, 3 }, "image/png") { Name = "map.png" };
        UriContent uri = new(new Uri("https://example.com/map.png"), "image/png");
        List<AIContent> contents = [new TextContent("before"), image, uri, new TextContent("after")];
        await SendAsync(client, streaming, Messages(new FunctionResultContent(CallId, contents)));

        using JsonDocument request = JsonDocument.Parse(handler.Requests.Single().Body!);
        JsonElement output = FindOutput(provider, request.RootElement);
        if (provider == "Google")
        {
            Assert.AreEqual("before\nafter", output.GetProperty("response").GetProperty("result").GetString());
            JsonElement parts = output.GetProperty("parts");
            Assert.AreEqual("AQID", parts[0].GetProperty("inlineData").GetProperty("data").GetString());
            Assert.AreEqual("image/png", parts[0].GetProperty("inlineData").GetProperty("mimeType").GetString());
            Assert.AreEqual("map.png", parts[0].GetProperty("inlineData").GetProperty("displayName").GetString());
            Assert.AreEqual(uri.Uri.AbsoluteUri, parts[1].GetProperty("fileData").GetProperty("fileUri").GetString());
        }
        else
        {
            AIContent[] restored = JsonSerializer.Deserialize<AIContent[]>(output.GetProperty("content").GetString()!, AIJsonUtilities.DefaultOptions)!;
            Assert.HasCount(4, restored);
            Assert.AreEqual("before", ((TextContent)restored[0]).Text);
            CollectionAssert.AreEqual(image.Data.ToArray(), ((DataContent)restored[1]).Data.ToArray());
            Assert.AreEqual(image.Name, ((DataContent)restored[1]).Name);
            Assert.AreEqual(uri.Uri, ((UriContent)restored[2]).Uri);
            Assert.AreEqual("after", ((TextContent)restored[3]).Text);
        }

        Assert.HasCount(4, contents);
        Assert.IsTrue(contents.All(content => content.RawRepresentation is null));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Google_PreservesNativeMediaOnlyResultsAndCurrentContent(bool streaming)
    {
        using ScriptedHttpHandler handler = Handler("Google", streaming);
        using HttpClient http = new(handler);
        using IChatClient client = Client("Google", http);
        Google.GenAI.Types.FunctionResponsePart raw = new()
        {
            InlineData = new FunctionResponseBlob { MimeType = "image/jpeg", Data = new byte[] { 9 } }
        };
        DataContent image = new(new byte[] { 1, 2, 3 }, "image/png") { Name = "map.png", RawRepresentation = raw };
        FunctionResultContent result = new(CallId, image);
        ChatMessage[] messages = Messages(result);
        await SendAsync(client, streaming, messages);
        AssertOutput("Google", handler.Requests[^1], CallId, "null", json: true);
        using (JsonDocument request = JsonDocument.Parse(handler.Requests[^1].Body!))
        {
            JsonElement data = FindOutput("Google", request.RootElement).GetProperty("parts")[0].GetProperty("inlineData");
            Assert.AreEqual("AQID", data.GetProperty("data").GetString());
            Assert.AreEqual("image/png", data.GetProperty("mimeType").GetString());
            Assert.AreEqual("map.png", data.GetProperty("displayName").GetString());
        }

        image.Name = "updated.png";
        result.Result = new List<AIContent> { image };
        await SendAsync(client, streaming, messages);
        AssertOutput("Google", handler.Requests[^1], CallId, "null", json: true);
        using (JsonDocument request = JsonDocument.Parse(handler.Requests[^1].Body!))
        {
            Assert.AreEqual("updated.png", FindOutput("Google", request.RootElement).GetProperty("parts")[0]
                .GetProperty("inlineData").GetProperty("displayName").GetString());
        }

        result.Exception = new InvalidOperationException("Partial media failure.");
        await SendAsync(client, streaming, messages);
        AssertOutput("Google", handler.Requests[^1], CallId, "Partial media failure.", error: true);
        result.Result = new TextContent("canonical text") { RawRepresentation = raw };
        await SendAsync(client, streaming, messages);
        AssertOutput("Google", handler.Requests[^1], CallId, "canonical text", error: true);
        Assert.AreSame(raw, image.RawRepresentation);
        Assert.IsNull(result.RawRepresentation);
    }

    [TestMethod]
    [DataRow("Anthropic", false)]
    [DataRow("Anthropic", true)]
    [DataRow("Google", false)]
    [DataRow("Google", true)]
    [DataRow("Completions", false)]
    [DataRow("Completions", true)]
    public async Task Requests_EnumerateLazyContentOnceAndFailBeforeDispatch(string provider, bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(provider, streaming);
        using HttpClient http = new(handler);
        using IChatClient client = Client(provider, http);
        CountingContents values = new();
        FunctionResultContent result = new(CallId, values);
        ChatMessage[] messages = Messages(result);
        for (int i = 1; i <= 2; i++)
        {
            await SendAsync(client, streaming, messages);
            Assert.AreEqual(i, values.EnumerationCount);
            AssertOutput(provider, handler.Requests[^1], CallId, Location);
        }

        foreach (object unsupported in new object[] { (Action)(() => { }), default(JsonElement), new CountingContents(fail: true), new ThrowingResult() })
        {
            int sent = handler.Requests.Count;
            result.Result = unsupported;
            InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => SendAsync(client, streaming, messages));
            StringAssert.Contains(error.Message, CallId);
            Assert.IsNotNull(error.InnerException);
            Assert.HasCount(sent, handler.Requests);
        }
    }

    private static object StaleResult(string provider) => provider switch
    {
        "Anthropic" => new Anthropic.Models.Messages.ContentBlockParam(new Anthropic.Models.Messages.ToolResultBlockParam
        {
            ToolUseID = "stale_call", Content = new Anthropic.Models.Messages.ToolResultBlockParamContent("stale"), IsError = false
        }),
        "Google" => new Google.GenAI.Types.Part
        {
            FunctionResponse = new FunctionResponse { Id = "stale_call", Name = "stale", Response = new Dictionary<string, object> { ["result"] = "stale" } }
        },
        "Completions" => new global::OpenAI.Chat.ToolChatMessage("stale_call", "stale"),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    private static ChatMessage[] Messages(FunctionResultContent result) =>
        [new(ChatRole.Assistant, [new FunctionCallContent(result.CallId, "location", new Dictionary<string, object?>())]), new(ChatRole.Tool, [result])];

    private static IChatClient Client(string provider, HttpClient http) => provider switch
    {
        "Anthropic" => new AnthropicMessagesChatClient(new Anthropic.AnthropicClient { ApiKey = "test-key", HttpClient = http, MaxRetries = 0 }, ModelRegistry.Anthropic.ClaudeHaiku55),
        "Google" => new GoogleInteractionsChatClient(new Google.GenAI.Client(vertexAI: false, apiKey: "test-key",
            httpOptions: new HttpOptions { RetryOptions = new HttpRetryOptions { Attempts = 1 } }, clientOptions: new ClientOptions { HttpClientFactory = () => http }), ModelRegistry.Google.Gemini4Hydrogen),
        "Completions" => new OpenAICompletionsChatClient(new OpenAIClient(new ApiKeyCredential("test-key"),
            new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(http) }).GetChatClient("test-model"), ModelRegistry.OpenAI.Gpt61Sol),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    private static ScriptedHttpHandler Handler(string provider, bool streaming) => new((_, _) => Task.FromResult(Reply(provider, streaming)));

    private static HttpResponseMessage Reply(string provider, bool streaming)
    {
        string json = provider switch
        {
            "Anthropic" => """{"id":"msg1","type":"message","role":"assistant","model":"test-model","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":2}}""",
            "Google" => """{"responseId":"resp1","modelVersion":"test-model","candidates":[{"content":{"role":"model","parts":[{"text":"ok"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":2,"totalTokenCount":12}}""",
            "Completions" => """{"id":"chat1","object":"chat.completion","created":1700000000,"model":"test-model","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12}}""",
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        if (!streaming)
        {
            return ScriptedHttpHandler.JsonResponse(json);
        }

        string sse = provider switch
        {
            "Anthropic" => """
                           event: message_start
                           data: {"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":0}}}

                           event: content_block_start
                           data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

                           event: content_block_delta
                           data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"ok"}}

                           event: content_block_stop
                           data: {"type":"content_block_stop","index":0}

                           event: message_delta
                           data: {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"input_tokens":10,"output_tokens":2}}

                           event: message_stop
                           data: {"type":"message_stop"}

                           """ + "\n\n",
            "Google" => $"data: {json}\n\n",
            "Completions" => "data: {\"id\":\"chat1\",\"object\":\"chat.completion.chunk\",\"created\":1700000000,\"model\":\"test-model\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"ok\"},\"finish_reason\":null}]}\n\ndata: {\"id\":\"chat1\",\"object\":\"chat.completion.chunk\",\"created\":1700000000,\"model\":\"test-model\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n",
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
    }

    private static async Task SendAsync(IChatClient client, bool streaming, ChatMessage[] messages)
    {
        if (!streaming)
        {
            await client.GetResponseAsync(messages, RequestOptions(client));
            return;
        }

        await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(messages, RequestOptions(client)))
        {
        }
    }

    private static JsonElement FindOutput(string provider, JsonElement root) => provider switch
    {
        "Anthropic" => root.GetProperty("messages").EnumerateArray().SelectMany(message => message.GetProperty("content").EnumerateArray())
            .Single(block => block.GetProperty("type").GetString() == "tool_result"),
        "Google" => root.GetProperty("contents").EnumerateArray().SelectMany(content => content.GetProperty("parts").EnumerateArray())
            .Single(part => part.TryGetProperty("functionResponse", out _)).GetProperty("functionResponse"),
        "Completions" => root.GetProperty("messages").EnumerateArray().Single(message => message.GetProperty("role").GetString() == "tool"),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    private static void AssertOutput(string provider, RecordedRequest request, string callId, string expected, bool json = false, bool error = false)
    {
        using JsonDocument document = JsonDocument.Parse(request.Body!);
        JsonElement output = FindOutput(provider, document.RootElement);
        string idProperty = provider switch { "Anthropic" => "tool_use_id", "Google" => "id", _ => "tool_call_id" };
        Assert.AreEqual(callId, output.GetProperty(idProperty).GetString());
        if (provider == "Anthropic")
        {
            Assert.AreEqual(error, output.GetProperty("is_error").GetBoolean());
        }

        JsonElement value = provider == "Google" ? output.GetProperty("response").GetProperty(error ? "error" : "result") : output.GetProperty("content");
        if (json)
        {
            JsonElement actual = provider == "Google" ? value : JsonElement.Parse(value.GetString()!);
            Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expected), actual));
        }
        else
        {
            Assert.AreEqual(expected, value.GetString());
        }
    }

    private sealed class LocationResult
    {
        public string City => "Seattle";
        public string Country => "US";
        public override string ToString() => throw new InvalidOperationException("Do not use ToString().");
    }

    private sealed class CountingContents(bool fail = false) : IEnumerable<AIContent>
    {
        public int EnumerationCount { get; private set; }

        public IEnumerator<AIContent> GetEnumerator()
        {
            this.EnumerationCount++;
            yield return new TextContent(Location);
            if (fail)
            {
                throw new InvalidOperationException("Cannot enumerate tool content.");
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }

    private sealed class ThrowingResult
    {
        public string Value => throw new InvalidOperationException("Cannot read tool result.");
    }
}