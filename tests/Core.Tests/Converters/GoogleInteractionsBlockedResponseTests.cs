using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleInteractionsBlockedResponseTests
{
    public static IEnumerable<object?[]> BlockedCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string candidates in MissingCandidates)
        foreach (string? reason in BlockReasons)
        {
            yield return [streaming, candidates, reason];
        }
    }

    public static IEnumerable<object[]> ContentCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool vertexAI in new[] { false, true })
        foreach (string content in EmptyContents)
        foreach (string reason in new[] { "SAFETY", "STOP", "MAX_TOKENS" })
        {
            yield return [streaming, vertexAI, content, reason];
        }
    }

    [TestMethod]
    [DynamicData(nameof(BlockedCases))]
    public async Task BlockedPrompt_PreservesFilteringFeedbackAndUsage(bool streaming, string candidates, string? reason)
    {
        string feedback = Feedback(reason);

        // A missing reason is distinct from an explicit null reason on the wire.
        if (reason is null)
        {
            JsonObject withoutReason = JsonNode.Parse(feedback)!.AsObject();
            withoutReason.Remove("blockReason");
            feedback = withoutReason.ToJsonString();
        }

        using ScriptedHttpHandler handler = Handler(streaming, Envelope(candidates, feedback, Usage()));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);

        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, ChatFinishReason.ContentFilter);
            AssertFeedback(response, reason);
            AssertUsage(response.Usage);
            Assert.AreEqual("resp1", response.ResponseId);
            Assert.IsNotNull(response.CreatedAt);
            Assert.HasCount(1, response.AdditionalProperties!);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.ContentFilter);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false, "{}")]
    [DataRow(true, "{}")]
    [DataRow(false, "{\"blockReason\":null}")]
    [DataRow(true, "{\"blockReason\":null}")]
    public async Task FeedbackPresence_IsBlockedSignalEvenWithoutReasonOrRatings(bool streaming, string feedback)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(feedback: feedback));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, ChatFinishReason.ContentFilter);
            Assert.IsInstanceOfType<GenerateContentResponsePromptFeedback>(response.AdditionalProperties![PromptFeedbackKey]);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.ContentFilter);
        }
    }

    [TestMethod]
    [DynamicData(nameof(ContentCases))]
    public async Task ContentFreeCandidate_PreservesFinishDiagnosticsAndUsage(bool streaming, bool vertexAI, string content, string reason)
    {
        using ScriptedHttpHandler handler = Handler(streaming,
            Envelope(Candidate(content, reason, FinishMessage, Ratings), usage: Usage()));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI);
        CapturedResponses captured = await Capture(client, streaming);
        ChatFinishReason expected = reason switch
        {
            "SAFETY" => ChatFinishReason.ContentFilter,
            "MAX_TOKENS" => ChatFinishReason.Length,
            _ => ChatFinishReason.Stop
        };
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, expected);
            AssertUsage(response.Usage);
            Assert.AreEqual(reason, response.AdditionalProperties![FinishReasonKey]);
            if (vertexAI)
            {
                Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
            }
            else
            {
                Assert.IsFalse(response.AdditionalProperties.ContainsKey(FinishMessageKey));
            }

            AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
            Assert.HasCount(vertexAI ? 3 : 2, response.AdditionalProperties);
        }

        if (streaming)
        {
            AssertTerminal(captured, expected);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MissingContentAndFinishReason_AloneDoNotImplyFiltering(bool streaming)
    {
        foreach (string candidates in MissingCandidates.Concat(EmptyContents.Select(content => Candidate(content))))
        {
            using ScriptedHttpHandler handler = Handler(streaming, Envelope(candidates, feedback: "null"));
            using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
            if (streaming)
            {
                await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Capture(client, streaming));
                continue;
            }

            CapturedResponses captured = await Capture(client, streaming);
            foreach (ChatResponse response in captured.Responses)
            {
                AssertEmptyAssistant(response, null);
                Assert.IsNull(response.AdditionalProperties);
            }
        }
    }

    [TestMethod]
    [DataRow(false, "FUTURE_FINISH_REASON")]
    [DataRow(true, "FUTURE_FINISH_REASON")]
    [DataRow(false, "FINISH_REASON_UNSPECIFIED")]
    [DataRow(true, "FINISH_REASON_UNSPECIFIED")]
    public async Task Diagnostics_PreserveExactWireStringsAndSuppliedEmptyValues(bool streaming, string reason)
    {
        string diagnostics = Envelope(Candidate(reason: reason, message: "", ratings: "[]"));

        // A later blocked completion retains unspecified diagnostics without treating that status as terminal.
        using ScriptedHttpHandler handler = Handler(streaming, streaming && reason == "FINISH_REASON_UNSPECIFIED"
            ? [diagnostics, Envelope(feedback: "{}")]
            : [diagnostics]);
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, reason == "FUTURE_FINISH_REASON" ? new ChatFinishReason(reason)
                : !streaming ? ChatFinishReason.Stop : ChatFinishReason.ContentFilter);
            Assert.AreEqual(reason, response.AdditionalProperties![FinishReasonKey]);
            Assert.AreEqual(string.Empty, response.AdditionalProperties[FinishMessageKey]);
            Assert.IsInstanceOfType<List<SafetyRating>>(response.AdditionalProperties[SafetyRatingsKey]);
            Assert.IsEmpty((List<SafetyRating>)response.AdditionalProperties[SafetyRatingsKey]!);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FirstCandidate_IsSelectedIndependentlyOfContent(bool streaming)
    {
        JsonArray candidates = JsonNode.Parse(Candidate(reason: "MAX_TOKENS", message: FinishMessage))!.AsArray();
        candidates.Add(JsonNode.Parse(TextCandidate("ignored", "STOP"))![0]!.DeepClone());
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(candidates.ToJsonString(), Feedback("SAFETY")));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, ChatFinishReason.Length);
            Assert.AreEqual("MAX_TOKENS", response.AdditionalProperties![FinishReasonKey]);
            AssertFeedback(response, "SAFETY");
        }
    }

    [TestMethod]
    public async Task Streaming_RetainsDiagnosticsAcrossLaterAbsentAndNullValues()
    {
        string nullDiagnostics = """[{"finishReason":null,"finishMessage":null,"safetyRatings":null}]""";
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate(reason: "SAFETY", message: FinishMessage, ratings: Ratings), Feedback("SAFETY"), Usage()),
            Envelope(nullDiagnostics, "null"), Envelope());
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, ChatFinishReason.ContentFilter);
            Assert.AreEqual("SAFETY", response.AdditionalProperties![FinishReasonKey]);
            Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
            AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
            AssertFeedback(response, "SAFETY");
            AssertUsage(response.Usage);
        }

        AssertTerminal(captured, ChatFinishReason.ContentFilter);
    }

    [TestMethod]
    public async Task Streaming_BlockedFeedbackSurvivesLaterMetadataFreeEvents()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(feedback: Feedback("SAFETY"), usage: Usage()), Envelope(usage: "null"), Envelope());
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, ChatFinishReason.ContentFilter);
            AssertFeedback(response, "SAFETY");
            AssertUsage(response.Usage);
        }

        AssertTerminal(captured, ChatFinishReason.ContentFilter);
    }

    [TestMethod]
    public async Task Streaming_AccumulatesDiagnosticsAndReplacesValuesOnlyWhenSupplied()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(feedback: Feedback("SAFETY")),
            Envelope(Candidate(reason: "SAFETY", message: FinishMessage, ratings: Ratings)),
            Envelope(Candidate(message: "", ratings: "[]")), Envelope(usage: Usage()));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, ChatFinishReason.ContentFilter);
            AssertFeedback(response, "SAFETY");
            Assert.AreEqual("SAFETY", response.AdditionalProperties![FinishReasonKey]);
            Assert.AreEqual(string.Empty, response.AdditionalProperties[FinishMessageKey]);
            Assert.IsEmpty((List<SafetyRating>)response.AdditionalProperties[SafetyRatingsKey]!);
            AssertUsage(response.Usage);
        }

        AssertTerminal(captured, ChatFinishReason.ContentFilter);
    }

    [TestMethod]
    public async Task Streaming_PartialTextThenContentFreeFilter_EmitsOneTerminalAndUsage()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(TextCandidate("partial"), usage: Usage(3, 1, 4)),
            Envelope(Candidate(reason: "SAFETY", message: FinishMessage, ratings: Ratings), usage: Usage()),
            Envelope());
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("partial", response.Text);
            AssertUsage(response.Usage);
            Assert.AreEqual("SAFETY", response.AdditionalProperties![FinishReasonKey]);
            Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
            AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
        }

        Assert.HasCount(2, captured.Updates);
        AssertTerminal(captured, ChatFinishReason.ContentFilter);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OrdinaryText_RemainsSuccessful(bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(TextCandidate("answer", "STOP"), usage: Usage()));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("answer", response.Text);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.AreEqual("STOP", response.AdditionalProperties![FinishReasonKey]);
            AssertUsage(response.Usage);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TransportFailure_PropagatesWithoutCompletion(bool streaming)
    {
        HttpRequestException failure = new("transport failed");
        using ScriptedHttpHandler handler = new((_, _) => throw failure);
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(async () => await Capture(client, streaming));
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("failure")]
    [DataRow("cancellation")]
    [DataRow("disposal")]
    public async Task InterruptedStream_PreservesPartialUpdateWithoutSynthesizingCompletion(string interruption)
    {
        using InterruptedEventStream stream = new(Envelope(TextCandidate("partial"), usage: Usage()), interruption == "failure");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream) { Headers = { ContentType = new MediaTypeHeaderValue("text/event-stream") } }
        }));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        await using IAsyncEnumerator<ChatResponseUpdate> enumerator = client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "question")], cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.IsTrue(await enumerator.MoveNextAsync());
        ChatResponseUpdate partial = enumerator.Current;
        Assert.AreEqual("partial", partial.Text);
        Assert.IsNull(partial.FinishReason);
        Assert.IsEmpty(partial.Contents.OfType<UsageContent>());
        if (interruption == "failure")
        {
            await Assert.ThrowsAsync<IOException>(async () => await enumerator.MoveNextAsync());
        }
        else if (interruption == "cancellation")
        {
            Task<bool> next = enumerator.MoveNextAsync().AsTask();
            await stream.ReadInterrupted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await next);
        }

        await enumerator.DisposeAsync();
        Assert.IsTrue(stream.Disposed);
        Assert.HasCount(1, handler.Requests);
    }
}