using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleInteractionsStreamTerminationTests
{
    internal const string PrematureEofMessage = "Google generateContent stream ended before receiving a terminal finish reason or blocked-prompt completion.";
    private const string Token = "Y2hlY2twb2ludA==";
    private const string ToolContent = """{"role":"model","parts":[{"functionCall":{"id":"call1","name":"echo","args":{"value":42}}}]}""";
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "question")];
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    public static IEnumerable<object[]> IncompleteCandidates()
    {
        foreach (string content in EmptyContents.Concat(new[]
                 {
                     """{"parts":[{"text":"partial"}]}""",
                     """{"parts":[{"text":"thinking","thought":true}]}""",
                     ToolContent
                 }))
        foreach (string status in new[] { "omitted", "null", "FINISH_REASON_UNSPECIFIED", "CONTINUATION" })
        {
            yield return [content, status];
        }
    }

    public static IEnumerable<object[]> BlockedCompletions()
    {
        foreach (string candidates in MissingCandidates)
        foreach (string feedback in new[] { "{}", "{\"blockReason\":null}", "{\"blockReason\":\"BLOCKED_REASON_UNSPECIFIED\"}" })
        {
            yield return [candidates, feedback];
        }
    }

    [TestMethod]
    public async Task PartialTextThenNormalEof_PreservesDeliveredContentAndThrowsWithoutTerminalUpdate()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Envelope(TextCandidate("partial"), usage: Usage())));
        body.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        Assert.HasCount(1, updates);
        Assert.AreEqual("partial", updates[0].Text);
        AssertDelivered(updates);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DynamicData(nameof(IncompleteCandidates))]
    public async Task CandidateWithoutNativeCompletion_RejectsContentFreeTextReasoningAndToolOutput(string content, string status)
    {
        JsonArray candidates = JsonNode.Parse(Candidate(content))!.AsArray();
        if (status != "omitted")
        {
            candidates[0]!["finishReason"] = status == "null" ? null : JsonValue.Create(status);
        }

        using ScriptedHttpHandler handler = Handler(true, Envelope(candidates.ToJsonString(), usage: Usage()));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPrematureEof(failure, client.ModelInfo);
        AssertDelivered(updates);
        if (content == ToolContent)
        {
            FunctionCallContent call = updates.Single().Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual("echo", call.Name);
            Assert.AreEqual("call1", call.CallId);
        }
        else if (content.Contains("thinking"))
        {
            Assert.AreEqual("thinking", updates.Single().Contents.OfType<TextReasoningContent>().Single().Text);
        }
        else if (content.Contains("partial"))
        {
            Assert.AreEqual("partial", updates.Single().Text);
        }
        else
        {
            Assert.IsEmpty(updates);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("empty")]
    [DataRow("metadata")]
    [DataRow("usage")]
    [DataRow("null")]
    [DataRow("[]")]
    public async Task EmptyOrMetadataOnlyStream_HasNoCompletionEvidence(string shape)
    {
        string[] events = shape switch
        {
            "empty" => [],
            "metadata" => [Envelope()],
            "usage" => [Envelope(usage: Usage()), Envelope(usage: "null"), Envelope()],
            _ => [Envelope(shape, feedback: "null")]
        };
        using ScriptedHttpHandler handler = Handler(true, events);
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
        AssertPrematureEof(failure, client.ModelInfo);
        Assert.IsEmpty(updates);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task FeedbackWithCandidatesAndIgnoredSecondCandidate_CannotEstablishCompletion(bool feedback, bool secondTerminal)
    {
        JsonArray candidates = JsonNode.Parse(TextCandidate("partial"))!.AsArray();
        if (secondTerminal)
        {
            candidates.Add(JsonNode.Parse(TextCandidate("ignored", "STOP"))![0]!.DeepClone());
        }

        using ScriptedHttpHandler handler = Handler(true,
            Envelope(candidates.ToJsonString(), feedback ? Feedback("SAFETY") : null, Usage()));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
        AssertPrematureEof(failure, client.ModelInfo);
        Assert.AreEqual("partial", updates.Single().Text);
        AssertDelivered(updates);
    }

    [TestMethod]
    [DataRow("STOP")]
    [DataRow("MAX_TOKENS")]
    [DataRow("SAFETY")]
    [DataRow("RECITATION")]
    [DataRow("BLOCKLIST")]
    [DataRow("PROHIBITED_CONTENT")]
    [DataRow("SPII")]
    [DataRow("IMAGE_SAFETY")]
    [DataRow("FUTURE_FINISH_REASON")]
    public async Task ContentFreeTerminalStatus_CompletesAndRetainsExplicitClassification(string reason)
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate(reason: reason), usage: Usage()), Envelope(usage: "null"), Envelope());
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        ChatFinishReason expected = reason switch
        {
            "STOP" => ChatFinishReason.Stop,
            "MAX_TOKENS" => ChatFinishReason.Length,
            "FUTURE_FINISH_REASON" => new ChatFinishReason(reason),
            _ => ChatFinishReason.ContentFilter
        };
        Assert.HasCount(1, captured.Updates);
        AssertTerminal(captured, expected);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertEmptyAssistant(response, expected);
            Assert.AreEqual(reason, response.AdditionalProperties![FinishReasonKey]);
            AssertUsage(response.Usage);
        }
    }

    [TestMethod]
    [DynamicData(nameof(BlockedCompletions))]
    public async Task FeedbackWithoutCandidates_CompletesEvenWithoutSpecificBlockReason(string candidates, string feedback)
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(candidates, feedback, Usage()), Envelope(Candidate()), Envelope(usage: "null"));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        Assert.HasCount(1, captured.Updates);
        AssertTerminal(captured, ChatFinishReason.ContentFilter);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertUsage(response.Usage);
            Assert.IsNotNull(response.AdditionalProperties![PromptFeedbackKey]);
        }
    }

    [TestMethod]
    public async Task UnspecifiedThenSafety_TrailingMetadataRetainsCompletionDiagnosticsAndLatestUsage()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate(reason: "FINISH_REASON_UNSPECIFIED"), usage: Usage(3, 1, 4)),
            Envelope(Candidate(reason: "SAFETY", message: FinishMessage, ratings: Ratings), Feedback("SAFETY")),
            Envelope(usage: Usage()), Envelope(Candidate()), Envelope(usage: "null"));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, true);
        AssertTerminal(captured, ChatFinishReason.ContentFilter);
        Assert.HasCount(1, captured.Updates);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("SAFETY", response.AdditionalProperties![FinishReasonKey]);
            Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
            AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
            AssertFeedback(response, "SAFETY");
            AssertUsage(response.Usage);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ToolCalls_RequireIndependentCompletionAndPreserveContentDerivedFinish(bool sameEvent)
    {
        using ScriptedHttpHandler handler = Handler(true, sameEvent
            ? [Envelope(Candidate(ToolContent, "STOP"))]
            : [Envelope(Candidate(ToolContent, "FINISH_REASON_UNSPECIFIED")), Envelope(Candidate(reason: "STOP"))]);
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        AssertTerminal(captured, ChatFinishReason.ToolCalls);
        Assert.HasCount(2, captured.Updates);
        Assert.HasCount(1, captured.Updates[0].Contents.OfType<FunctionCallContent>());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SdkRecovery_CheckpointEofAndExplicitContinuationForwardTokenAndCumulativeUsage(bool explicitContinuation)
    {
        int requests = 0;
        using ControlledAnthropicSseStream firstBody = new();
        firstBody.Append(Sse(Envelope(TextCandidate("first", explicitContinuation ? "CONTINUATION" : null, Token), usage: Usage())));
        firstBody.Complete();
        using ControlledAnthropicSseStream secondBody = new();
        secondBody.Append(Sse(Envelope(usage: Usage(1, 1, 2)),
            Envelope(TextCandidate("second", "STOP"), usage: Usage(5, 3, 8)), Envelope()));
        secondBody.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests switch
        {
            1 => StreamResponse(firstBody),
            2 => StreamResponse(secondBody),
            _ => throw new AssertFailedException("Only two requests are expected.")
        }));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        AssertTerminal(captured, ChatFinishReason.Stop);
        Assert.HasCount(3, captured.Updates);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("firstsecond", response.Text);
            AssertUsage(response.Usage, 15, 13, 20);
            Assert.AreEqual(8L, response.Usage!.ReasoningTokenCount);
        }

        AssertContinuationRequests(handler, 2);
        Assert.IsTrue(firstBody.Disposed);
        Assert.IsTrue(secondBody.Disposed);
    }

    [TestMethod]
    [DataRow("exhausted", false)]
    [DataRow("exhausted", true)]
    [DataRow("repeated continuation", false)]
    [DataRow("repeated continuation", true)]
    [DataRow("repeated checkpoint", false)]
    [DataRow("repeated checkpoint", true)]
    public async Task SdkRecovery_ExhaustionAndRepeatedTokensCannotSynthesizeCompletion(string ending, bool explicitContinuation)
    {
        int requests = 0;
        int expectedRequests = ending == "repeated checkpoint" ? 5 : 2;
        using ScriptedHttpHandler handler = new((_, _) =>
        {
            requests++;
            Assert.IsTrue(requests <= expectedRequests);
            string response = requests == 1
                ? Envelope(TextCandidate("first", explicitContinuation ? "CONTINUATION" : null, Token), usage: Usage())
                : ending switch
                {
                    "exhausted" => Envelope(TextCandidate("partial"), usage: Usage(5, 3, 8)),
                    "repeated continuation" => Envelope(Candidate(reason: "CONTINUATION", continuationToken: Token)),
                    _ => Envelope(Candidate(continuationToken: Token))
                };
            return Task.FromResult(EventStream(response));
        });
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
        AssertPrematureEof(failure, client.ModelInfo);
        Assert.AreEqual(ending == "exhausted" ? "firstpartial" : "first", string.Concat(updates.Select(update => update.Text)));
        AssertDelivered(updates);
        AssertContinuationRequests(handler, expectedRequests);
    }

    [TestMethod]
    public async Task TransportFailure_PropagatesOriginalException()
    {
        HttpRequestException original = new("transport failed");
        using ScriptedHttpHandler handler = new((_, _) => throw original);
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        Assert.AreSame(original, await Assert.ThrowsExactlyAsync<HttpRequestException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates)));
        Assert.IsEmpty(updates);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task ReadFailureOrCancellation_BeforeOrAfterTerminalEvidencePropagatesWithoutCompletion(bool terminal, bool cancel)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Envelope(TextCandidate("partial", terminal ? "STOP" : null), usage: Usage())));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        Task collection = Collect(client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates);
        try
        {
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(collection.IsCompleted);
            IOException original = new("read failed");
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                body.Fail(original);
            }

            if (cancel)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
            }
            else
            {
                Assert.AreSame(original, await Assert.ThrowsExactlyAsync<IOException>(() => collection.WaitAsync(WaitTimeout)));
            }

            Assert.AreEqual("partial", updates.Single().Text);
            AssertDelivered(updates);
            Assert.IsTrue(body.Disposed);
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
            body.Complete();
            if (!collection.IsCompleted)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
            }
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CancellationAtEofOrSdkDisposal_TakesPrecedenceOverCompletionGuard(bool terminal, bool onDispose)
    {
        using CancellationTokenSource cancellation = new();
        using CancelAtEndStream body = new(Sse(Envelope(TextCandidate("partial", terminal ? "STOP" : null))), cancellation, onDispose);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        await Assert.ThrowsAsync<OperationCanceledException>(() => Collect(client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates));
        Assert.AreEqual("partial", updates.Single().Text);
        AssertDelivered(updates);
        Assert.IsTrue(body.Disposed);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task EarlyBreakOrExplicitDisposal_SkipsGuardEvenAfterTerminalEvidence(bool terminal, bool explicitDisposal)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Envelope(TextCandidate("partial", terminal ? "STOP" : null), usage: Usage())));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        IAsyncEnumerable<ChatResponseUpdate> enumerable = client.GetStreamingResponseAsync(Messages);
        if (explicitDisposal)
        {
            await using IAsyncEnumerator<ChatResponseUpdate> stream = enumerable.GetAsyncEnumerator();
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
            await stream.DisposeAsync().AsTask().WaitAsync(WaitTimeout);
        }
        else
        {
            await foreach (ChatResponseUpdate update in enumerable)
            {
                updates.Add(update);
                break;
            }
        }

        Assert.AreEqual("partial", updates.Single().Text);
        AssertDelivered(updates);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    internal static void AssertPrematureEof(SimulacrumChatException failure, ModelInfo? model)
    {
        Assert.AreEqual(PrematureEofMessage, failure.Message);
        Assert.AreSame(model, failure.Model);
        Assert.AreEqual(Provider.Google, failure.Provider);
        Assert.IsNull(failure.InnerException);
    }

    internal static void AssertDelivered(List<ChatResponseUpdate> updates)
    {
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
    }

    internal static async Task Collect(IAsyncEnumerable<ChatResponseUpdate> enumerable, List<ChatResponseUpdate> updates)
    {
        await foreach (ChatResponseUpdate update in enumerable)
        {
            updates.Add(update);
        }
    }

    private static HttpResponseMessage StreamResponse(Stream stream) => new(HttpStatusCode.OK)
    {
        Content = new StreamContent(stream) { Headers = { ContentType = new MediaTypeHeaderValue("text/event-stream") } }
    };

    private static void AssertContinuationRequests(ScriptedHttpHandler handler, int count)
    {
        Assert.HasCount(count, handler.Requests);
        using JsonDocument initial = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.IsFalse(initial.RootElement.TryGetProperty("continuationToken", out _));
        foreach (RecordedRequest request in handler.Requests.Skip(1))
        {
            using JsonDocument continued = JsonDocument.Parse(request.Body!);
            Assert.AreEqual(Token, continued.RootElement.GetProperty("continuationToken").GetString());
            Assert.IsTrue(JsonElement.DeepEquals(initial.RootElement.GetProperty("contents"), continued.RootElement.GetProperty("contents")));
        }
    }

    private sealed class CancelAtEndStream(string sse, CancellationTokenSource cancellation, bool onDispose)
        : MemoryStream(Encoding.UTF8.GetBytes(sse))
    {
        internal bool Disposed { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0 && !onDispose)
            {
                cancellation.Cancel();
            }

            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                this.Disposed = true;
                if (onDispose)
                {
                    cancellation.Cancel();
                }
            }

            base.Dispose(disposing);
        }
    }
}