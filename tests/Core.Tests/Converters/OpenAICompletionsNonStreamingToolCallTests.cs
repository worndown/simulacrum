using System.ClientModel;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
public sealed class OpenAICompletionsNonStreamingToolCallTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "look it up")];

    public static IEnumerable<object?[]> UnusableCalls()
    {
        foreach (string reason in new[] { "stop", "tool_calls", "length", "content_filter" })
        {
            foreach (string? arguments in new string?[]
                         { null, "", " \t\r\n ", "{bad}", " \t{\"city\":\"東京 🧪\r\n", "[]", "[{}]", "42", "true", "false", "\"scalar\"" })
            {
                yield return [reason, "call1", "lookup", arguments];
            }

            foreach (string? metadata in new string?[] { null, "", " \t" })
            {
                yield return [reason, metadata, "lookup", "{}"];
                yield return [reason, "call1", metadata, "{}"];
            }

            yield return [reason, null, null, null];
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReportedReproduction_TruncatedLengthCallRetainsTextUsageAndValidSiblings(bool validSibling)
    {
        const string arguments = "{\"query\":\"Pa";
        string calls = Calls(ToolFragment(9, "bad", "lookup", arguments),
            validSibling ? ToolFragment(2, "good", "lookup", "{}") : "[]");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse(
            Completion("partial answer", finishReason: "length", toolCalls: calls))));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        Assert.AreEqual("partial answer", response.Text);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        AssertUsage(response.Usage);
        ChatMessage message = response.Messages.Single();
        ChatCompletion native = (ChatCompletion)message.RawRepresentation!;
        AssertDiagnostic(message.Contents.OfType<ErrorContent>().Single(), 0, "bad", "lookup", arguments, native.ToolCalls[0]);
        Assert.HasCount(validSibling ? 1 : 0, message.Contents.OfType<FunctionCallContent>().ToArray());
        if (validSibling)
        {
            FunctionCallContent call = message.Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual("good", call.CallId);
            Assert.IsEmpty(call.Arguments!);
            Assert.AreSame(native.ToolCalls[1], call.RawRepresentation);
        }
    }

    [TestMethod]
    public async Task EmptyObjectControl_RemainsExecutable()
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse(
            Completion(toolCalls: ToolFragment(id: "call1", name: "lookup", arguments: "{}")))));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        FunctionCallContent call = response.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.IsEmpty(call.Arguments!);
        Assert.IsEmpty(response.Messages.Single().Contents.OfType<ErrorContent>());
        Assert.AreSame(((ChatCompletion)response.Messages.Single().RawRepresentation!).ToolCalls[0], call.RawRepresentation);
    }

    [TestMethod]
    [DynamicData(nameof(UnusableCalls))]
    public async Task UnusableCall_PreservesExactDiagnosticAndOriginalNativeCall(
        string reason, string? id, string? name, string? arguments)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion("marker", finishReason: reason,
            toolCalls: ToolFragment(7, id, name, arguments), reasoning: "thinking"));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        ChatCompletion native = (ChatCompletion)message.RawRepresentation!;
        Assert.HasCount(1, native.ToolCalls);
        AssertDiagnostic(message.Contents.OfType<ErrorContent>().Single(), 0, id, name, arguments ?? "", native.ToolCalls[0]);
        Assert.IsEmpty(message.Contents.OfType<FunctionCallContent>());
        if (arguments is null)
        {
            Assert.IsNull(native.ToolCalls[0].FunctionArguments);
        }
        else
        {
            Assert.AreEqual(arguments, native.ToolCalls[0].FunctionArguments.ToString());
        }

        Assert.AreEqual("marker", response.Text);
        Assert.AreEqual("thinking", message.ReasoningText);
        AssertMetadata(response, reason);
        AssertUsage(response.Usage);
    }

    [TestMethod]
    [DataRow("[{\"id\":\"call1\",\"type\":\"function\"}]", "call1")]
    [DataRow("[{\"id\":\"call1\",\"type\":\"function\",\"function\":null}]", "call1")]
    [DataRow("[{\"id\":null,\"type\":\"function\",\"function\":{\"name\":null}}]", null)]
    public async Task MissingFunctionOrExplicitNullMetadata_RetainsOriginalNativeCall(string calls, string? id)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion(toolCalls: calls));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        ChatToolCall original = ((ChatCompletion)message.RawRepresentation!).ToolCalls.Single();
        AssertDiagnostic(message.Contents.OfType<ErrorContent>().Single(), 0, id, null, "", original);
        Assert.IsNull(original.FunctionArguments);
        Assert.IsEmpty(message.Contents.OfType<FunctionCallContent>());
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    [DataRow("length")]
    [DataRow("content_filter")]
    public async Task MixedCalls_PreserveProviderOrderContentAnnotationsAndArgumentConversion(string reason)
    {
        const string nested = " \t{\"city\":\"東京 🧪\",\"n\":42,\"fraction\":1.25,\"yes\":true,\"missing\":null,\"nested\":{\"x\":1},\"array\":[1,\"二\"]}\r\n ";
        const string malformed = " \t{\"query\":\"Pa\r\n ";
        const string nullArguments = " \tnull\r\n ";
        const string annotations = """
                                   [{"type":"url_citation","url_citation":{"start_index":0,"end_index":6,"title":"Source","url":"https://example.com/source"}}]
                                   """;
        string calls = Calls(ToolFragment(8, "nested", "lookup", nested), ToolFragment(3, "bad", "lookup", malformed),
            ToolFragment(2, "null", "lookup", nullArguments), ToolFragment(7, "absent", "lookup"),
            ToolFragment(1, "empty-object", "lookup", "{}"));
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion("answer", "Cannot assist.\r\n",
            reason, calls, " thinking 東京 🧪\r\n ", annotations: annotations));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        ChatCompletion native = (ChatCompletion)message.RawRepresentation!;
        AIContent[] converted = message.Contents.Where(content => content is FunctionCallContent ||
                                                                  content is ErrorContent { ErrorCode: "openai_completions_function_call_unusable" }).ToArray();
        Assert.HasCount(5, converted);
        for (int index = 0; index < converted.Length; index++)
        {
            Assert.AreSame(native.ToolCalls[index], converted[index].RawRepresentation);
        }

        FunctionCallContent first = (FunctionCallContent)converted[0];
        Assert.AreEqual("nested", first.CallId);
        Assert.AreEqual("lookup", first.Name);
        Assert.AreEqual(nested, ((ChatToolCall)first.RawRepresentation!).FunctionArguments.ToString());
        IDictionary<string, object?> arguments = first.Arguments!;
        Assert.AreEqual("東京 🧪", arguments["city"]);
        Assert.AreEqual(42d, arguments["n"]);
        Assert.AreEqual(1.25, arguments["fraction"]);
        Assert.AreEqual(true, arguments["yes"]);
        Assert.IsNull(arguments["missing"]);
        Assert.AreEqual(1, ((JsonElement)arguments["nested"]!).GetProperty("x").GetInt32());
        Assert.AreEqual("二", ((JsonElement)arguments["array"]!)[1].GetString());
        AssertDiagnostic((ErrorContent)converted[1], 1, "bad", "lookup", malformed, native.ToolCalls[1]);
        Assert.AreEqual("null", ((FunctionCallContent)converted[2]).CallId);
        Assert.IsNull(((FunctionCallContent)converted[2]).Arguments);
        Assert.AreEqual(nullArguments, native.ToolCalls[2].FunctionArguments.ToString());
        AssertDiagnostic((ErrorContent)converted[3], 3, "absent", "lookup", "", native.ToolCalls[3]);
        Assert.IsNull(native.ToolCalls[3].FunctionArguments);
        Assert.AreEqual("empty-object", ((FunctionCallContent)converted[4]).CallId);
        Assert.IsEmpty(((FunctionCallContent)converted[4]).Arguments!);
        Assert.AreEqual("answer", response.Text);
        Assert.AreEqual("thinking 東京 🧪", message.ReasoningText);
        AssertRefusal(message.Contents.OfType<ErrorContent>().Single(error => error.ErrorCode == "Refusal"), "Cannot assist.\r\n");
        CitationAnnotation citation = (CitationAnnotation)message.Contents.OfType<TextContent>().Single().Annotations!.Single();
        Assert.AreEqual("Source", citation.Title);
        Assert.AreEqual(new Uri("https://example.com/source"), citation.Url);
        TextSpanAnnotatedRegion region = (TextSpanAnnotatedRegion)citation.AnnotatedRegions!.Single();
        Assert.AreEqual(0, region.StartIndex);
        Assert.AreEqual(6, region.EndIndex);
#pragma warning disable OPENAI001
        Assert.AreSame(native.Annotations.Single(), citation.RawRepresentation);
#pragma warning restore OPENAI001
        AssertMetadata(response, reason);
        AssertUsage(response.Usage);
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
    public async Task MissingUsageAndNoCalls_PreserveCompletion(string reason, bool withCall)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion("marker", finishReason: reason,
            toolCalls: withCall ? ToolFragment(id: "bad", name: "lookup", arguments: "{") : null, includeUsage: false));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        Assert.AreEqual("marker", response.Text);
        AssertMetadata(response, reason);
        Assert.IsNull(response.Usage);
        Assert.HasCount(withCall ? 1 : 0, response.Messages.Single().Contents.OfType<ErrorContent>().ToArray());
        Assert.IsEmpty(response.Messages.Single().Contents.OfType<FunctionCallContent>());
    }

    [TestMethod]
    [DataRow("json")]
    [DataRow("arguments_type")]
    [DataRow("http")]
    public async Task SdkResponseEnvelopeFailures_StillPropagate(string failure)
    {
        string envelope = failure == "json"
            ? "{broken"
            : failure == "http"
                ? """{"error":{"message":"provider failure","type":"server_error"}}"""
                : Completion(toolCalls: """[{"id":"call1","type":"function","function":{"name":"lookup","arguments":42}}]""");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse(envelope,
            failure == "http" ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        if (failure == "json")
        {
            await Assert.ThrowsAsync<JsonException>(() => client.GetResponseAsync(Messages));
        }
        else if (failure == "http")
        {
            await Assert.ThrowsAsync<ClientResultException>(() => client.GetResponseAsync(Messages));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync(Messages));
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task CancellationDuringSdkRequest_StillPropagates()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse(Completion());
        });
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        Task<ChatResponse> pending = client.GetResponseAsync(Messages, cancellationToken: cancellation.Token);
        try
        {
            await started.Task.WaitAsync(WaitTimeout);
        }
        finally
        {
            cancellation.Cancel();
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(WaitTimeout));
        Assert.HasCount(1, handler.Requests);
    }

    private static void AssertMetadata(ChatResponse response, string reason)
    {
        Assert.AreEqual(new ChatFinishReason(reason), response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        ChatMessage message = response.Messages.Single();
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        Assert.AreEqual(response.ResponseId, message.MessageId);
        Assert.AreEqual(response.CreatedAt, message.CreatedAt);
    }

    private static string Calls(params string[] calls)
        => JsonSerializer.Serialize(calls.SelectMany(call => JsonElement.Parse(call).EnumerateArray()));
}