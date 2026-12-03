using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Google.Apis.Auth.OAuth2;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Providers.Google;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class GoogleInteractionsTestSupport
{
    internal const string FunctionCallIdKey = "google.function_call_id";
    internal const string FinishReasonKey = "google.finish_reason";
    internal const string FinishMessageKey = "google.finish_message";
    internal const string SafetyRatingsKey = "google.safety_ratings";
    internal const string PromptFeedbackKey = "google.prompt_feedback";
    internal const string FinishMessage = "  Provider explanation.\n";

    internal const string Ratings = """
                                    [{"category":"HARM_CATEGORY_HATE_SPEECH","probability":"HIGH","blocked":true,
                                      "probabilityScore":0.75,"severity":"HARM_SEVERITY_MEDIUM","severityScore":0.5,
                                      "overwrittenThreshold":"BLOCK_LOW_AND_ABOVE"},
                                     {"category":"HARM_CATEGORY_HARASSMENT","probability":"LOW","blocked":false}]
                                    """;

    internal static IEnumerable<string> MissingCandidates => ["omitted", "null", "[]"];
    internal static IEnumerable<string> EmptyContents => ["omitted", "null", "{}", "{\"parts\":[]}"];
    internal static IEnumerable<string?> BlockReasons => ["SAFETY", "FUTURE_BLOCK_REASON", "BLOCKED_REASON_UNSPECIFIED", null];

    internal static string Feedback(string? reason) => new JsonObject
    {
        ["blockReasonMessage"] = FinishMessage,
        ["safetyRatings"] = JsonNode.Parse(Ratings),
        ["blockReason"] = reason
    }.ToJsonString();

    internal static string Candidate(string content = "omitted", string? reason = null,
        string? message = null, string? ratings = null, string? continuationToken = null)
    {
        JsonObject candidate = [];
        Set(candidate, "content", content);
        if (reason is not null)
        {
            candidate["finishReason"] = reason;
        }

        if (message is not null)
        {
            candidate["finishMessage"] = message;
        }

        if (ratings is not null)
        {
            candidate["safetyRatings"] = JsonNode.Parse(ratings);
        }

        if (continuationToken is not null)
        {
            candidate["continuationToken"] = continuationToken;
        }

        return new JsonArray(candidate).ToJsonString();
    }

    internal static string Envelope(string candidates = "omitted", string? feedback = null, string? usage = null)
    {
        JsonObject response = new()
        {
            ["responseId"] = "resp1",
            ["modelVersion"] = "gemini-test",
            ["createTime"] = "2026-12-02T00:00:00Z"
        };
        Set(response, "candidates", candidates);
        if (feedback is not null)
        {
            response["promptFeedback"] = JsonNode.Parse(feedback);
        }

        if (usage is not null)
        {
            response["usageMetadata"] = JsonNode.Parse(usage);
        }

        return response.ToJsonString();
    }

    internal static string Usage(int input = 10, int output = 2, int total = 12, int thoughts = 4) => $$"""
                                                                                                        {"promptTokenCount":{{input}},"candidatesTokenCount":{{output}},"totalTokenCount":{{total}},
                                                                                                         "cachedContentTokenCount":3,"thoughtsTokenCount":{{thoughts}},"toolUsePromptTokenCount":5}
                                                                                                        """;

    internal static string TextCandidate(string text, string? reason = null, string? token = null)
        => Candidate(new JsonObject
        {
            ["role"] = "model",
            ["parts"] = new JsonArray(new JsonObject { ["text"] = text })
        }.ToJsonString(), reason, continuationToken: token);

    internal static string TextPart(string? text, bool thought = false, string? signature = null)
    {
        JsonObject part = new() { ["text"] = text };
        if (thought)
        {
            part["thought"] = true;
        }

        if (signature is not null)
        {
            part["thoughtSignature"] = signature;
        }

        return part.ToJsonString();
    }

    internal static string PartsCandidate(string? reason, string[] parts, string? citations = null)
    {
        JsonArray candidates = (JsonArray)JsonNode.Parse(Candidate(new JsonObject
        {
            ["role"] = "model",
            ["parts"] = new JsonArray(parts.Select(part => JsonNode.Parse(part)).ToArray())
        }.ToJsonString(), reason))!;
        if (citations is not null)

            // Gemini's wire citationSources becomes CitationMetadata.Citations in the SDK.
        {
            candidates[0]!["citationMetadata"] = new JsonObject { ["citationSources"] = JsonNode.Parse(citations) };
        }

        return candidates.ToJsonString();
    }

    internal static string FunctionPart(string name, string id = "omitted", string value = "東京")
    {
        JsonObject call = new()
        {
            ["name"] = name,
            ["args"] = new JsonObject
            {
                ["value"] = value,
                ["count"] = 2,
                ["nested"] = new JsonObject { ["enabled"] = true }
            }
        };
        Set(call, "id", id);
        return new JsonObject { ["functionCall"] = call, ["thoughtSignature"] = "c2lnbmF0dXJl" }.ToJsonString();
    }

    internal static string FunctionCandidate(string? reason, params string[] parts)
        => Candidate(new JsonObject
        {
            ["role"] = "model",
            ["parts"] = new JsonArray(parts.Select(part => JsonNode.Parse(part)).ToArray())
        }.ToJsonString(), reason);

    internal static void AssertProviderId(System.Text.Json.JsonElement content, string? expected)
    {
        if (expected is null)
        {
            Assert.IsFalse(content.TryGetProperty("id", out _), "Null SDK IDs must be omitted on the wire.");
        }
        else
        {
            Assert.AreEqual(expected, content.GetProperty("id").GetString());
        }
    }

    internal static HttpResponseMessage EventStream(params string[] events) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(Sse(events), Encoding.UTF8, "text/event-stream")
    };

    internal static string Sse(params string[] events) => string.Concat(events.Select(json => $"data: {json}\n\n"));

    internal static ScriptedHttpHandler Handler(bool streaming, params string[] events)
        => new((_, _) => Task.FromResult(streaming ? EventStream(events) : ScriptedHttpHandler.JsonResponse(events.Single())));

    // Gemini's SDK conversion omits finishMessage; Vertex retains it. Both use local HTTP fixtures.
    internal static GoogleInteractionsChatClient ChatClient(ScriptedHttpHandler handler, bool vertexAI = false)
        => vertexAI
            ? new GoogleInteractionsChatClient(new Client(
                    vertexAI: true,
                    project: "test-project",
                    location: "us-central1",
                    credential: GoogleCredential.FromAccessToken("test-token"),
                    httpOptions: new HttpOptions { BaseUrl = "https://us-central1-aiplatform.googleapis.com", RetryOptions = new HttpRetryOptions { Attempts = 1 } },
                    clientOptions: new ClientOptions { HttpClientFactory = () => new GoogleTestSupport.TrackingHttpClient(handler) }),
                ModelRegistry.Google.Gemini4Hydrogen)
            : GoogleTestSupport.ChatClient(handler);

    internal static async Task<CapturedResponses> Capture(IChatClient client, bool streaming)
    {
        ChatMessage[] messages = [new(ChatRole.User, "question")];
        if (!streaming)
        {
            return new CapturedResponses([await client.GetResponseAsync(messages)], []);
        }

        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages))
        {
            updates.Add(update);
        }

        return new CapturedResponses([updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation()], updates);
    }

    internal static void AssertEmptyAssistant(ChatResponse response, ChatFinishReason? finishReason)
    {
        Assert.AreEqual(finishReason, response.FinishReason);
        Assert.HasCount(1, response.Messages);
        Assert.AreEqual(ChatRole.Assistant, response.Messages[0].Role);
        Assert.IsEmpty(response.Messages[0].Contents);
        Assert.AreEqual(string.Empty, response.Text);
    }

    internal static void AssertFeedback(ChatResponse response, string? reason)
    {
        Assert.IsNotNull(response.AdditionalProperties);
        Assert.IsInstanceOfType<GenerateContentResponsePromptFeedback>(response.AdditionalProperties[PromptFeedbackKey]);
        GenerateContentResponsePromptFeedback feedback = (GenerateContentResponsePromptFeedback)response.AdditionalProperties[PromptFeedbackKey]!;
        Assert.AreEqual(reason, feedback.BlockReason?.ToString());
        Assert.AreEqual(FinishMessage, feedback.BlockReasonMessage);
        AssertRatings(feedback.SafetyRatings);
    }

    internal static void AssertRatings(object? value)
    {
        Assert.IsInstanceOfType<List<SafetyRating>>(value);
        List<SafetyRating> ratings = (List<SafetyRating>)value;
        Assert.HasCount(2, ratings);
        Assert.AreEqual("HARM_CATEGORY_HATE_SPEECH", ratings[0].Category?.ToString());
        Assert.AreEqual("HIGH", ratings[0].Probability?.ToString());
        Assert.AreEqual(true, ratings[0].Blocked);
        Assert.AreEqual(0.75, ratings[0].ProbabilityScore);
        Assert.AreEqual("HARM_SEVERITY_MEDIUM", ratings[0].Severity?.ToString());
        Assert.AreEqual(0.5, ratings[0].SeverityScore);
        Assert.AreEqual("BLOCK_LOW_AND_ABOVE", ratings[0].OverwrittenThreshold?.ToString());
        Assert.AreEqual("HARM_CATEGORY_HARASSMENT", ratings[1].Category?.ToString());
        Assert.AreEqual("LOW", ratings[1].Probability?.ToString());
        Assert.AreEqual(false, ratings[1].Blocked);
    }

    internal static void AssertUsage(UsageDetails? usage, long input = 10, long output = 6, long total = 12)
    {
        Assert.IsNotNull(usage);
        Assert.AreEqual(input, usage.InputTokenCount);
        Assert.AreEqual(output, usage.OutputTokenCount);
        Assert.AreEqual(total, usage.TotalTokenCount);
    }

    internal static void AssertTerminal(CapturedResponses captured, ChatFinishReason finishReason)
    {
        ChatResponseUpdate terminal = captured.Updates.Last();
        Assert.AreEqual(ChatRole.Assistant, terminal.Role);
        Assert.AreEqual(finishReason, terminal.FinishReason);
        Assert.HasCount(1, captured.Updates.Where(update => update.FinishReason is not null).ToArray());
        UsageContent usage = captured.Updates.SelectMany(update => update.Contents).OfType<UsageContent>().Single();
        Assert.AreSame(usage, terminal.Contents.Single());
        Assert.IsTrue(captured.Updates.SkipLast(1).All(update => update.AdditionalProperties is null));
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual(finishReason, response.FinishReason);
            Assert.IsNotNull(response.Usage);
            Assert.AreEqual(usage.Details.InputTokenCount, response.Usage.InputTokenCount);
            Assert.AreEqual(usage.Details.OutputTokenCount, response.Usage.OutputTokenCount);
            Assert.AreEqual(usage.Details.TotalTokenCount, response.Usage.TotalTokenCount);
            Assert.AreEqual(usage.Details.CachedInputTokenCount, response.Usage.CachedInputTokenCount);
            Assert.AreEqual(usage.Details.ReasoningTokenCount, response.Usage.ReasoningTokenCount);
            if (usage.Details.AdditionalCounts is null)
            {
                Assert.IsNull(response.Usage.AdditionalCounts);
            }
            else
            {
                Assert.IsNotNull(response.Usage.AdditionalCounts);
                CollectionAssert.AreEquivalent(usage.Details.AdditionalCounts.ToArray(), response.Usage.AdditionalCounts.ToArray());
            }

            if (terminal.AdditionalProperties is not null)
            {
                foreach ((string key, object? value) in terminal.AdditionalProperties)
                {
                    Assert.AreSame(value, response.AdditionalProperties![key]);
                }
            }
        }
    }

    private static void Set(JsonObject target, string key, string json)
    {
        if (json != "omitted")
        {
            target[key] = JsonNode.Parse(json);
        }
    }

    internal sealed record CapturedResponses(ChatResponse[] Responses, List<ChatResponseUpdate> Updates);

    // Emits one complete event, then blocks or fails on the next read, exercising the SDK's real reader.
    internal sealed class InterruptedEventStream(string json, bool fail = false) : Stream
    {
        private readonly MemoryStream prefix = new(Encoding.UTF8.GetBytes(Sse(json)));
        internal TaskCompletionSource ReadInterrupted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await this.prefix.ReadAsync(buffer, cancellationToken);
            if (read > 0)
            {
                return read;
            }

            this.ReadInterrupted.TrySetResult();
            if (fail)
            {
                throw new IOException("stream failed");
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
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
                this.Disposed = true;
                this.prefix.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}