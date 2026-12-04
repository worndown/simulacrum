using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleFinishReasonTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleInteractionsFinishReasonTests
{
    public static IEnumerable<object[]> MappingCases() => RepresentableReasons.Select(pair => new object[] { pair.Native, pair.Expected.Value });

    public static IEnumerable<object[]> ResponseCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool vertex in new[] { false, true })
        foreach (string content in new[] { "empty", "text", "call" })
        foreach ((string Native, ChatFinishReason Expected) pair in RepresentableReasons)
        {
            if (!streaming || pair.Native is not ("FINISH_REASON_UNSPECIFIED" or "CONTINUATION"))
            {
                yield return [streaming, vertex, content, pair.Native, pair.Expected.Value];
            }
        }
    }

    public static IEnumerable<object?[]> SeparateEventCases()
    {
        foreach (bool vertex in new[] { false, true })
        foreach (string? provisional in new string?[] { null, "STOP", "FINISH_REASON_UNSPECIFIED", "CONTINUATION" })
        foreach ((string Native, ChatFinishReason Expected) pair in RepresentableReasons.Where(pair => pair.Native is not ("FINISH_REASON_UNSPECIFIED" or "CONTINUATION")))
        {
            yield return [vertex, provisional, pair.Native, pair.Expected.Value];
        }
    }

    [TestMethod]
    public void DefinedMapping_CoversEveryInstalledSdkValueExactlyOnce()
    {
        Assert.HasCount(24, DefinedReasons);
        Assert.HasCount(24, DefinedReasons.Select(pair => pair.Native).Distinct().ToArray());
        CollectionAssert.AreEquivalent(FinishReason.AllValues.Select(reason => reason.Value).ToArray(),
            DefinedReasons.Select(pair => pair.Native).ToArray());
    }

    [TestMethod]
    [DynamicData(nameof(MappingCases))]
    public void Converter_MapsExplicitContractAndExactCustomValues(string native, string expected)
        => AssertReason(GoogleInteractionsConverter.ConvertFinishReason(FinishReason.FromString(native)), new ChatFinishReason(expected));

    [TestMethod]
    public void Converter_MissingDefaultAndBlankValuesAreSafe()
    {
        AssertReason(GoogleInteractionsConverter.ConvertFinishReason(null), null);
        AssertReason(GoogleInteractionsConverter.ConvertFinishReason(default(FinishReason)), null);
        foreach (string blank in new[] { " ", "\t\r\n", "\u2003" })
        {
            AssertReason(GoogleInteractionsConverter.ConvertFinishReason(FinishReason.FromString(blank)), null);
        }

        AssertReason(GoogleInteractionsConverter.ConvertFinishReason(FinishReason.FromString("")), ChatFinishReason.Stop);
    }

    [TestMethod]
    [DynamicData(nameof(ResponseCases))]
    public async Task SdkResponse_PreservesProviderOutcomeBeforeFunctionCallsAndAllDiagnostics(
        bool streaming, bool vertex, string content, string native, string expected)
    {
        using ScriptedHttpHandler handler = Handler(streaming,
            Envelope(WithContent(native, content), Feedback("SAFETY"), Usage()));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertex);
        CapturedResponses captured = await Capture(client, streaming);
        ChatFinishReason resolved = content == "call" && native is "STOP" or "FINISH_REASON_UNSPECIFIED"
            ? ChatFinishReason.ToolCalls
            : new ChatFinishReason(expected);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertReason(response.FinishReason, resolved);
            Assert.AreEqual(native, response.AdditionalProperties![FinishReasonKey]);
            if (vertex)
            {
                Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
            }
            else
            {
                Assert.IsFalse(response.AdditionalProperties.ContainsKey(FinishMessageKey));
            }

            AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
            AssertFeedback(response, "SAFETY");
            AssertUsage(response.Usage);
            Assert.AreEqual(content == "text" ? "  answer\n" : "", response.Text);
            FunctionCallContent[] calls = response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray();
            Assert.HasCount(content == "call" ? 1 : 0, calls);
            if (content == "call")
            {
                Assert.AreEqual("call1", calls[0].CallId);
                Assert.AreEqual("echo", calls[0].Name);
                Assert.AreEqual("東京", calls[0].Arguments!["value"]);
                Assert.IsInstanceOfType<Part>(calls[0].RawRepresentation);
            }
        }

        if (streaming)
        {
            AssertTerminal(captured, resolved);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task MissingNullUnspecifiedAndEmptyWire_PreserveSuccessfulCallBehavior(bool vertex, bool call)
    {
        foreach (string status in new[] { "omitted", "null", "FINISH_REASON_UNSPECIFIED", "" })
        {
            JsonArray candidate = JsonNode.Parse(WithContent(null, call ? "call" : "empty"))!.AsArray();
            if (status != "omitted")
            {
                candidate[0]!["finishReason"] = status == "null" ? null : JsonValue.Create(status);
            }

            using ScriptedHttpHandler handler = Handler(false, Envelope(candidate.ToJsonString(), usage: Usage()));
            using GoogleInteractionsChatClient client = ChatClient(handler, vertex);
            ChatResponse response = (await Capture(client, false)).Responses.Single();
            AssertReason(response.FinishReason, call ? ChatFinishReason.ToolCalls : status is "omitted" or "null" ? null : ChatFinishReason.Stop);
            if (status is "omitted" or "null")
            {
                Assert.IsFalse(response.AdditionalProperties!.ContainsKey(FinishReasonKey));
            }
            else
            {
                Assert.AreEqual("FINISH_REASON_UNSPECIFIED", response.AdditionalProperties![FinishReasonKey]);
            }
        }
    }

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, false, false)]
    [DataRow(true, false, true)]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    public async Task BlankNativeReason_RetainsDiagnosticsWithoutInventingTerminalReason(bool streaming, bool vertex, bool call)
    {
        foreach (string native in new[] { " ", "\t\r\n", "\u2003" })
        {
            using ScriptedHttpHandler handler = Handler(streaming, Envelope(WithContent(native, call ? "call" : "empty"), usage: Usage()));
            using GoogleInteractionsChatClient client = ChatClient(handler, vertex);
            CapturedResponses captured = await Capture(client, streaming);
            foreach (ChatResponse response in captured.Responses)
            {
                AssertReason(response.FinishReason, null);
                Assert.AreEqual(native, response.AdditionalProperties![FinishReasonKey]);
                AssertUsage(response.Usage);
            }

            if (streaming)
            {
                Assert.IsNull(captured.Updates[^1].FinishReason);
                Assert.HasCount(1, captured.Updates.SelectMany(update => update.Contents).OfType<UsageContent>().ToArray());
                Assert.IsInstanceOfType<UsageContent>(captured.Updates[^1].Contents.Single());
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(SeparateEventCases))]
    public async Task Streaming_ProvisionalCallsCannotMaskLaterCompletion(bool vertex, string? provisional, string native, string expected)
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(WithContent(provisional, "call"), usage: Usage(3, 1, 4)),
            Envelope(Candidate(reason: native, message: FinishMessage, ratings: Ratings), usage: Usage()), Envelope());
        using GoogleInteractionsChatClient client = ChatClient(handler, vertex);
        CapturedResponses captured = await Capture(client, true);
        ChatFinishReason resolved = native == "STOP" ? ChatFinishReason.ToolCalls : new ChatFinishReason(expected);
        AssertTerminal(captured, resolved);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertReason(response.FinishReason, resolved);
            Assert.AreEqual(native, response.AdditionalProperties![FinishReasonKey]);
            Assert.HasCount(1, response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray());
            AssertUsage(response.Usage);
        }
    }

    [TestMethod]
    [DataRow("STOP", "OTHER")]
    [DataRow("OTHER", "MAX_TOKENS")]
    [DataRow("SAFETY", "STOP")]
    [DataRow("OTHER", "SAFETY")]
    [DataRow("SAFETY", "終わり_é_🙂")]
    [DataRow("STOP", " ")]
    public async Task Streaming_LatestCompletionWinsIncludingUnrepresentableValues(string first, string last)
    {
        using ScriptedHttpHandler handler = Handler(true, Envelope(Candidate(reason: first)),
            Envelope(Candidate(reason: last), usage: Usage()), Envelope());
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        ChatFinishReason? expected = last switch
        {
            "STOP" => ChatFinishReason.Stop,
            "MAX_TOKENS" => ChatFinishReason.Length,
            "SAFETY" => ChatFinishReason.ContentFilter,
            " " => null,
            _ => new ChatFinishReason(last)
        };
        foreach (ChatResponse response in captured.Responses)
        {
            AssertReason(response.FinishReason, expected);
        }

        AssertReason(captured.Updates[^1].FinishReason, expected);
        Assert.HasCount(1, captured.Updates);
        Assert.AreEqual(last, captured.Updates[^1].AdditionalProperties![FinishReasonKey]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Streaming_LatestBlockedCompletionOverridesCallsAndCanBeReplaced(bool laterSuccess)
    {
        List<string> events = [Envelope(WithContent("STOP", "call")), Envelope(feedback: Feedback("SAFETY"))];
        if (laterSuccess)
        {
            events.Add(Envelope(Candidate(reason: "STOP")));
        }

        events.Add(Envelope(usage: Usage()));
        using ScriptedHttpHandler handler = Handler(true, events.ToArray());
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        AssertTerminal(captured, laterSuccess ? ChatFinishReason.ToolCalls : ChatFinishReason.ContentFilter);
        AssertFeedback(captured.Responses[^1], "SAFETY");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Streaming_TrailingNonterminalStatusDoesNotEraseOutcomeOrDiagnostics(bool blocked)
    {
        string first = blocked
            ? Envelope(feedback: Feedback("SAFETY"))
            : Envelope(Candidate(reason: "MALFORMED_RESPONSE", message: FinishMessage, ratings: Ratings));
        using ScriptedHttpHandler handler = Handler(true, first,
            Envelope("""[{"finishReason":null,"finishMessage":null,"safetyRatings":null}]"""),
            Envelope(Candidate(reason: "FINISH_REASON_UNSPECIFIED", message: "", ratings: "[]")),
            Envelope(WithContent("CONTINUATION", "call")), Envelope(usage: Usage()), Envelope());
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, true);
        AssertTerminal(captured, blocked ? ChatFinishReason.ContentFilter : new ChatFinishReason("MALFORMED_RESPONSE"));
        foreach (ChatResponse response in captured.Responses)
        {
            // Diagnostics merge independently: the latest supplied native string remains exact.
            Assert.AreEqual("CONTINUATION", response.AdditionalProperties![FinishReasonKey]);
            Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
            AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
            AssertUsage(response.Usage);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FirstCandidate_ControlsOutcomeAndFunctionCallPresence(bool streaming)
    {
        JsonArray candidates = JsonNode.Parse(WithContent("OTHER", "text"))!.AsArray();
        candidates.Add(JsonNode.Parse(WithContent("STOP", "call"))![0]!.DeepClone());
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(candidates.ToJsonString(), Feedback("SAFETY"), Usage()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertReason(response.FinishReason, new ChatFinishReason("OTHER"));
            Assert.AreEqual("  answer\n", response.Text);
            Assert.IsEmpty(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray());
        }
    }

    [TestMethod]
    [DataRow("explicit")]
    [DataRow("eof")]
    [DataRow("read")]
    [DataRow("response")]
    public async Task SdkContinuationAndRecovery_RetainCallsUntilSuccessfulCompletion(string recovery)
    {
        const string token = "Y2hlY2twb2ludA==";
        JsonArray candidate = JsonNode.Parse(WithContent(recovery is "explicit" or "response" ? "CONTINUATION" : null, "call"))!.AsArray();
        candidate[0]!["continuationToken"] = token;
        string first = Envelope(candidate.ToJsonString(), usage: Usage());
        string last = Envelope(TextCandidate("done", "STOP"), usage: Usage(5, 3, 8));
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(first));
        if (recovery == "read")
        {
            body.Fail(new IOException("recoverable read"));
        }
        else
        {
            body.Complete();
        }

        Queue<HttpResponseMessage> replies = recovery == "response"
            ? new Queue<HttpResponseMessage>([ScriptedHttpHandler.JsonResponse(first), ScriptedHttpHandler.JsonResponse(last)])
            : new Queue<HttpResponseMessage>([new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }, EventStream(last)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, recovery != "response");
        foreach (ChatResponse response in captured.Responses)
        {
            AssertReason(response.FinishReason, ChatFinishReason.ToolCalls);
            Assert.AreEqual("done", response.Text);
            Assert.HasCount(1, response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray());
            AssertUsage(response.Usage, 15, 13, 20);
            Assert.AreEqual("STOP", response.AdditionalProperties![FinishReasonKey]);
        }

        if (recovery != "response")
        {
            AssertTerminal(captured, ChatFinishReason.ToolCalls);
        }

        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.AreEqual(token, request.RootElement.GetProperty("continuationToken").GetString());
    }
}