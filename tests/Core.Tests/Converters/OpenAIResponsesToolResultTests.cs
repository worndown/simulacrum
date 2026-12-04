using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesToolResultTests
{
    private const string Location = """{"city":"Seattle","region":"Washington","country":"US"}""";
    private const string CallId = "call_location";

    private const string Reasoning = """
                                     {"type":"reasoning","id":"rs1","summary":[{"type":"summary_text","text":"Look up the location."}],"encrypted_content":"signed-reasoning"}
                                     """;

    private const string FunctionCall = """
                                        {"type":"function_call","id":"fc1","call_id":"call_location","name":"location","arguments":"{\"query\":\"Seattle\"}"}
                                        """;

    [TestMethod]
    [DataRow(false, "string")]
    [DataRow(true, "string")]
    [DataRow(false, "text")]
    [DataRow(true, "text")]
    [DataRow(false, "one-text")]
    [DataRow(true, "one-text")]
    [DataRow(false, "multiple-text")]
    [DataRow(true, "multiple-text")]
    [DataRow(false, "duplicated-text")]
    [DataRow(true, "duplicated-text")]
    [DataRow(false, "empty-content")]
    [DataRow(true, "empty-content")]
    [DataRow(false, "null")]
    [DataRow(true, "null")]
    [DataRow(false, "null-error")]
    [DataRow(true, "null-error")]
    [DataRow(false, "error-diagnostic")]
    [DataRow(true, "error-diagnostic")]
    [DataRow(false, "object")]
    [DataRow(true, "object")]
    [DataRow(false, "dictionary")]
    [DataRow(true, "dictionary")]
    [DataRow(false, "primitive")]
    [DataRow(true, "primitive")]
    [DataRow(false, "collection")]
    [DataRow(true, "collection")]
    [DataRow(false, "json-string")]
    [DataRow(true, "json-string")]
    [DataRow(false, "json-object")]
    [DataRow(true, "json-object")]
    [DataRow(false, "json-array")]
    [DataRow(true, "json-array")]
    [DataRow(false, "json-number")]
    [DataRow(true, "json-number")]
    [DataRow(false, "json-true")]
    [DataRow(true, "json-true")]
    [DataRow(false, "json-false")]
    [DataRow(true, "json-false")]
    [DataRow(false, "json-null")]
    [DataRow(true, "json-null")]
    [DataRow(false, "document-string")]
    [DataRow(true, "document-string")]
    [DataRow(false, "document-object")]
    [DataRow(true, "document-object")]
    [DataRow(false, "document-array")]
    [DataRow(true, "document-array")]
    [DataRow(false, "document-number")]
    [DataRow(true, "document-number")]
    [DataRow(false, "document-null")]
    [DataRow(true, "document-null")]
    public async Task Requests_RenderCurrentResultAsOneCorrelatedOutput(bool streaming, string testCase)
    {
        (object? Value, string Expected) testValue = testCase switch
        {
            "string" => ("  plain text\n", "  plain text\n"),
            "text" => (new TextContent(Location), Location),
            "one-text" => (new List<AIContent> { new TextContent(Location) }, Location),
            "multiple-text" => (new AIContent[] { new TextContent("first"), new TextContent("second"), new TextContent("first") }, "first\nsecond\nfirst"),
            "duplicated-text" => (new List<AIContent> { new TextContent(Location), new TextContent(Location) }, Location + "\n" + Location),
            "empty-content" => (new List<AIContent>(), "[]"),
            "null" or "null-error" => (null, testCase == "null" ? "null" : "Location service unavailable."),
            "error-diagnostic" => ("Tool diagnostic.", "Tool diagnostic."),
            "object" => (new LocationResult(), """{"city":"Seattle","country":"US"}"""),
            "dictionary" => (new Dictionary<string, object?> { ["city"] = "Seattle", ["count"] = 2, ["empty"] = null }, """{"city":"Seattle","count":2,"empty":null}"""),
            "primitive" => (42, "42"),
            "collection" => (new object?[] { "Seattle", 2, true, null }, """["Seattle",2,true,null]"""),
            "json-string" => (JsonElement.Parse("\"Seattle\\nWA\""), "Seattle\nWA"),
            "json-object" => (JsonElement.Parse(Location), Location),
            "json-array" => (JsonElement.Parse("[1, \"Seattle\", null]"), "[1, \"Seattle\", null]"),
            "json-number" => (JsonElement.Parse("12.5"), "12.5"),
            "json-true" => (JsonElement.Parse("true"), "true"),
            "json-false" => (JsonElement.Parse("false"), "false"),
            "json-null" => (JsonElement.Parse("null"), "null"),
            "document-string" => (JsonDocument.Parse("\"Seattle\""), "\"Seattle\""),
            "document-object" => (JsonDocument.Parse(Location), Location),
            "document-array" => (JsonDocument.Parse("[1, 2]"), "[1, 2]"),
            "document-number" => (JsonDocument.Parse("12.5"), "12.5"),
            "document-null" => (JsonDocument.Parse("null"), "null"),
            _ => throw new ArgumentOutOfRangeException(nameof(testCase))
        };
        (object? value, string expected) = testValue;
        using ScriptedHttpHandler handler = Handler(streaming);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        FunctionResultContent result = new(CallId, value);
        if (testCase is "null-error" or "error-diagnostic")
        {
            result.Exception = new InvalidOperationException("Location service unavailable.");
        }

        try
        {
            await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);
            AssertOutput(handler.Requests.Single(), CallId, expected, streaming,
                jsonValue: testCase is "object" or "dictionary" or "collection");
            Assert.AreSame(value, result.Result);
            Assert.IsNull(result.RawRepresentation);
            if (testCase == "one-text")
            {
                using JsonDocument location = JsonDocument.Parse(Output(handler.Requests.Single()));
                Assert.AreEqual("Seattle", location.RootElement.GetProperty("city").GetString());
            }
        }
        finally
        {
            (value as JsonDocument)?.Dispose();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Requests_SerializeMixedContentInOrderWithoutChangingSource(bool streaming)
    {
        TextContent text = new("before")
        {
            Annotations = [new CitationAnnotation { Url = new Uri("https://example.com/source"), Title = "Source" }],
            AdditionalProperties = new AdditionalPropertiesDictionary { ["chatterbox.structuredResult"] = true }
        };
        DataContent image = new(new byte[] { 1, 2, 3 }, "image/png") { Name = "map.png" };
        UriContent uri = new(new Uri("https://example.com/map.png"), "image/png");
        List<AIContent> contents = [text, image, uri, new TextContent("after"), text];
        object raw = new();
        InvalidOperationException exception = new("Tool warning.");
        FunctionResultContent result = new(CallId, contents)
        {
            RawRepresentation = raw,
            Exception = exception,
            Annotations = [new CitationAnnotation { Title = "Result source" }],
            AdditionalProperties = new AdditionalPropertiesDictionary { ["source"] = "tool" }
        };
        using ScriptedHttpHandler handler = Handler(streaming);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);

        string output = Output(handler.Requests.Single());
        AssertOutput(handler.Requests.Single(), CallId, output, streaming);
        using JsonDocument json = JsonDocument.Parse(output);
        Assert.AreEqual(JsonValueKind.Array, json.RootElement.ValueKind);
        AIContent[] restored = JsonSerializer.Deserialize<AIContent[]>(output, AIJsonUtilities.DefaultOptions)!;
        Assert.HasCount(5, restored);
        Assert.AreEqual("before", ((TextContent)restored[0]).Text);
        CollectionAssert.AreEqual(image.Data.ToArray(), ((DataContent)restored[1]).Data.ToArray());
        Assert.AreEqual("image/png", ((DataContent)restored[1]).MediaType);
        Assert.AreEqual("map.png", ((DataContent)restored[1]).Name);
        Assert.AreEqual(uri.Uri, ((UriContent)restored[2]).Uri);
        Assert.AreEqual("image/png", ((UriContent)restored[2]).MediaType);
        Assert.AreEqual("after", ((TextContent)restored[3]).Text);
        Assert.AreEqual("before", ((TextContent)restored[4]).Text);
        Assert.AreEqual(new Uri("https://example.com/source"), ((CitationAnnotation)restored[0].Annotations!.Single()).Url);
        Assert.IsTrue(((JsonElement)restored[0].AdditionalProperties!["chatterbox.structuredResult"]!).GetBoolean());
        Assert.AreSame(contents, result.Result);
        Assert.AreSame(raw, result.RawRepresentation);
        Assert.AreSame(exception, result.Exception);
        Assert.HasCount(5, contents);
        Assert.AreSame(text, contents[0]);
        Assert.AreSame(text, contents[4]);
        Assert.IsNull(text.RawRepresentation);
        Assert.IsNull(image.RawRepresentation);
        Assert.HasCount(1, text.Annotations!);
        Assert.IsTrue((bool)text.AdditionalProperties!["chatterbox.structuredResult"]!);
        Assert.AreEqual("tool", result.AdditionalProperties!["source"]);
        Assert.AreEqual("Result source", ((CitationAnnotation)result.Annotations!.Single()).Title);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Requests_SerializeSingleNonTextContentPolymorphically(bool streaming)
    {
        UriContent value = new(new Uri("https://example.com/map.png"), "image/png");
        using ScriptedHttpHandler handler = Handler(streaming);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [new FunctionResultContent(CallId, value)])]);

        string output = Output(handler.Requests.Single());
        AssertOutput(handler.Requests.Single(), CallId, output, streaming);
        UriContent restored = (UriContent)JsonSerializer.Deserialize<AIContent>(output, AIJsonUtilities.DefaultOptions)!;
        Assert.AreEqual(value.Uri, restored.Uri);
        Assert.AreEqual(value.MediaType, restored.MediaType);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Requests_EmitExactlyOneOutputForEachSuppliedResult(bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(streaming);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        await SendAsync(client, streaming, [
            new ChatMessage(ChatRole.Tool,
                [new FunctionResultContent("call_first", null), new FunctionResultContent("call_second", new List<AIContent>())])
        ]);

        using JsonDocument request = JsonDocument.Parse(handler.Requests.Single().Body!);
        JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        Assert.HasCount(2, input);
        CollectionAssert.AreEqual(new[] { "function_call_output", "function_call_output" },
            input.Select(item => item.GetProperty("type").GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "call_first", "call_second" },
            input.Select(item => item.GetProperty("call_id").GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "null", "[]" },
            input.Select(item => item.GetProperty("output").GetString()).ToArray());
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task Requests_EnumerateLazyContentOncePerConversion(bool streaming, bool mixed)
    {
        CountingContentEnumerable values = new(mixed
            ? [new TextContent("before"), new UriContent(new Uri("https://example.com/map.png"), "image/png")]
            : [new TextContent(Location)]);
        FunctionResultContent result = new(CallId, values);
        using ScriptedHttpHandler handler = Handler(streaming);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        for (int i = 1; i <= 2; i++)
        {
            await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);
            Assert.AreEqual(i, values.EnumerationCount);
            if (mixed)
            {
                AIContent[] restored = JsonSerializer.Deserialize<AIContent[]>(Output(handler.Requests[i - 1]), AIJsonUtilities.DefaultOptions)!;
                Assert.HasCount(2, restored);
                Assert.AreEqual("before", ((TextContent)restored[0]).Text);
                Assert.IsInstanceOfType<UriContent>(restored[1]);
            }
            else
            {
                AssertOutput(handler.Requests[i - 1], CallId, Location, streaming);
            }
        }
    }

    [TestMethod]
    [DataRow(false, "enumeration")]
    [DataRow(true, "enumeration")]
    [DataRow(false, "serialization")]
    [DataRow(true, "serialization")]
    [DataRow(false, "cycle")]
    [DataRow(true, "cycle")]
    [DataRow(false, "unsupported")]
    [DataRow(true, "unsupported")]
    [DataRow(false, "undefined-json")]
    [DataRow(true, "undefined-json")]
    [DataRow(false, "disposed-document")]
    [DataRow(true, "disposed-document")]
    public async Task Requests_FailPreparationBeforeDispatch(bool streaming, string testCase)
    {
        JsonDocument disposed = JsonDocument.Parse("{}");
        disposed.Dispose();
        Dictionary<string, object> cycle = [];
        cycle["self"] = cycle;
        object value = testCase switch
        {
            "enumeration" => new CountingContentEnumerable([new TextContent("partial")], fail: true),
            "serialization" => new ThrowingResult(),
            "cycle" => cycle,
            "unsupported" => (Action)(() => { }),
            "undefined-json" => default(JsonElement),
            "disposed-document" => disposed,
            _ => throw new ArgumentOutOfRangeException(nameof(testCase))
        };
        using ScriptedHttpHandler handler = Handler(streaming);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        FunctionResultContent result = new(CallId, value)
        {
            RawRepresentation = ResponseItem.CreateFunctionCallOutputItem(CallId, "cached")
        };

        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call_valid", "valid"), result])]));

        StringAssert.Contains(error.Message, CallId);
        StringAssert.Contains(error.Message, "prepare");
        Assert.IsNotNull(error.InnerException);
        Assert.HasCount(0, handler.Requests);
        Assert.AreSame(value, result.Result);
        if (value is CountingContentEnumerable enumerable)
        {
            Assert.AreEqual(1, enumerable.EnumerationCount);
        }
    }

    [TestMethod]
    [DataRow(false, "System.Collections.Generic.List`1[Microsoft.Extensions.AI.AIContent]")]
    [DataRow(true, "System.Collections.Generic.List`1[Microsoft.Extensions.AI.AIContent]")]
    [DataRow(false, "arbitrary stale output")]
    [DataRow(true, "arbitrary stale output")]
    public async Task Requests_RegenerateResultsAfterValueTextAndCallIdChanges(bool streaming, string cachedOutput)
    {
        FunctionCallOutputResponseItem raw = ResponseItem.CreateFunctionCallOutputItem("old_call", cachedOutput);
        FunctionResultContent result = new(CallId, "first") { RawRepresentation = raw };
        using ScriptedHttpHandler handler = Handler(streaming);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);
        AssertOutput(handler.Requests[0], CallId, "first", streaming);

        TextContent text = new(Location);
        List<AIContent> values = [text];
        result.Result = values;
        await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);
        AssertOutput(handler.Requests[1], CallId, Location, streaming);

        text.Text = "changed";
        await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);
        AssertOutput(handler.Requests[2], CallId, "changed", streaming);

        // The abstractions expose a read-only CallId; replacing the canonical result
        // must still ignore an SDK output cached for the previous correlation.
        result = new FunctionResultContent("new_call", values) { RawRepresentation = raw };
        await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);
        AssertOutput(handler.Requests[3], "new_call", "changed", streaming);

        result.Result = null;
        await SendAsync(client, streaming, [new ChatMessage(ChatRole.Tool, [result])]);
        AssertOutput(handler.Requests[4], "new_call", "null", streaming);
        Assert.AreSame(raw, result.RawRepresentation);
        Assert.IsNull(text.RawRepresentation);
        Assert.AreEqual("changed", text.Text);
        Assert.AreSame(text, values.Single());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Requests_ReplaySignedReasoningAndFunctionCallBesideRegeneratedResult(bool streaming)
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(Reply(streaming,
            ++requests == 1 ? $"[{Reasoning},{FunctionCall}]" : "[]")));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        ChatMessage assistant = (await SendAsync(client, streaming, [new ChatMessage(ChatRole.User, "Find Seattle.")])).Messages.Single();
        TextReasoningContent reasoning = assistant.Contents.OfType<TextReasoningContent>().Single();
        FunctionCallContent call = assistant.Contents.OfType<FunctionCallContent>().Single();
        object reasoningRaw = reasoning.RawRepresentation!;
        object callRaw = call.RawRepresentation!;
        FunctionResultContent result = new(call.CallId, new List<AIContent> { new TextContent(Location), new TextContent(Location) })
        {
            RawRepresentation = ResponseItem.CreateFunctionCallOutputItem("stale_call", "stale")
        };

        await SendAsync(client, streaming, [assistant, new ChatMessage(ChatRole.Tool, [result])]);

        AssertOutput(handler.Requests[1], CallId, Location + "\n" + Location, streaming);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        Assert.HasCount(3, input);
        JsonElement replayedReasoning = input.Single(item => item.GetProperty("type").GetString() == "reasoning");
        Assert.AreEqual("rs1", replayedReasoning.GetProperty("id").GetString());
        Assert.AreEqual("signed-reasoning", replayedReasoning.GetProperty("encrypted_content").GetString());
        Assert.AreEqual("Look up the location.", replayedReasoning.GetProperty("summary")[0].GetProperty("text").GetString());
        JsonElement replayedCall = input.Single(item => item.GetProperty("type").GetString() == "function_call");
        Assert.AreEqual("fc1", replayedCall.GetProperty("id").GetString());
        Assert.AreEqual(CallId, replayedCall.GetProperty("call_id").GetString());
        Assert.AreEqual("location", replayedCall.GetProperty("name").GetString());
        Assert.AreEqual("Seattle", JsonElement.Parse(replayedCall.GetProperty("arguments").GetString()!).GetProperty("query").GetString());
        Assert.AreSame(reasoningRaw, reasoning.RawRepresentation);
        Assert.AreSame(callRaw, call.RawRepresentation);
    }

#if OPENAI_RESPONSES_PACKAGE_CONSUMER
    [TestMethod]
    public void PackageConsumer_LoadsQualifiedClientBinary()
    {
        string expected = Environment.GetEnvironmentVariable("SIMULACRUM_CLIENT_SHA256")
            ?? throw new InvalidOperationException("Run this consumer through scripts/Test-OpenAIResponsesPackage.ps1.");
        string path = typeof(OpenAIResponsesChatClient).Assembly.Location;
        Assert.AreEqual(Path.GetFullPath(AppContext.BaseDirectory), Path.GetDirectoryName(path) + Path.DirectorySeparatorChar);
        string actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        Assert.AreEqual(expected, actual, "Loaded client binary must match the qualified NuGet package.");
    }
#endif

    private static string Envelope(string output) => """
                                                     {"id":"resp1","object":"response","created_at":1700000000,"status":"completed","model":"test-model","output":OUTPUT,
                                                      "usage":{"input_tokens":10,"output_tokens":2,"total_tokens":12,"input_tokens_details":{"cached_tokens":0},"output_tokens_details":{"reasoning_tokens":1}}}
                                                     """.Replace("OUTPUT", output, StringComparison.Ordinal);

    private static HttpResponseMessage Reply(bool streaming, string output = "[]")
    {
        string envelope = Envelope(output);
        if (!streaming)
        {
            return ScriptedHttpHandler.JsonResponse(envelope);
        }

        List<string> events = [$$"""{"type":"response.created","sequence_number":0,"response":{{Envelope("[]")}}}"""];
        int sequence = 1;
        foreach (JsonElement item in JsonElement.Parse(output).EnumerateArray())
        {
            events.Add($$"""{"type":"response.output_item.done","sequence_number":{{sequence}},"output_index":{{sequence - 1}},"item":{{item.GetRawText()}}}""");
            sequence++;
        }

        events.Add($$"""{"type":"response.completed","sequence_number":{{sequence}},"response":{{envelope}}}""");
        string sse = string.Concat(events.Select(json => $"event: {JsonElement.Parse(json).GetProperty("type").GetString()}\ndata: {JsonSerializer.Serialize(JsonElement.Parse(json))}\n\n"));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
    }

    private static ScriptedHttpHandler Handler(bool streaming) => new((_, _) => Task.FromResult(Reply(streaming)));

    private static OpenAIResponsesChatClient Client(HttpClient http)
        => new(new OpenAIClient(new ApiKeyCredential("test-key"),
            new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(http) }).GetResponsesClient(), ModelRegistry.OpenAI.Gpt61Sol);

    private static async Task<ChatResponse> SendAsync(IChatClient client, bool streaming, ChatMessage[] messages)
    {
        if (!streaming)
        {
            return await client.GetResponseAsync(messages);
        }

        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages))
        {
            updates.Add(update);
        }

        return updates.ToChatResponseWithRawRepresentation();
    }

    private static string Output(RecordedRequest request)
    {
        using JsonDocument document = JsonDocument.Parse(request.Body!);
        JsonElement[] outputs = document.RootElement.GetProperty("input").EnumerateArray()
            .Where(item => item.GetProperty("type").GetString() == "function_call_output").ToArray();
        Assert.HasCount(1, outputs);
        Assert.AreEqual(JsonValueKind.String, outputs[0].GetProperty("output").ValueKind);
        return outputs[0].GetProperty("output").GetString()!;
    }

    private static void AssertOutput(RecordedRequest request, string callId, string expected, bool streaming, bool jsonValue = false)
    {
        if (jsonValue)
        {
            Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expected), JsonElement.Parse(Output(request))));
        }
        else
        {
            Assert.AreEqual(expected, Output(request));
        }

        using JsonDocument document = JsonDocument.Parse(request.Body!);
        JsonElement output = document.RootElement.GetProperty("input").EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == "function_call_output");
        Assert.AreEqual(callId, output.GetProperty("call_id").GetString());
        Assert.AreEqual(HttpMethod.Post, request.Method);
        Assert.IsTrue(request.Uri!.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal));
        if (streaming)
        {
            Assert.IsTrue(document.RootElement.GetProperty("stream").GetBoolean());
        }
        else if (document.RootElement.TryGetProperty("stream", out JsonElement stream))
        {
            Assert.IsFalse(stream.GetBoolean());
        }
    }

    private sealed class LocationResult
    {
        public string City => "Seattle";
        public string Country => "US";
        public override string ToString() => throw new InvalidOperationException("Do not use object ToString().");
    }

    private sealed class ThrowingResult
    {
        public string Value => throw new InvalidOperationException("Cannot read tool value.");
    }

    private sealed class CountingContentEnumerable(AIContent[] values, bool fail = false) : IEnumerable<AIContent>
    {
        public int EnumerationCount { get; private set; }

        public IEnumerator<AIContent> GetEnumerator()
        {
            this.EnumerationCount++;
            foreach (AIContent value in values)
            {
                yield return value;
            }

            if (fail)
            {
                throw new InvalidOperationException("Cannot enumerate tool content.");
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}