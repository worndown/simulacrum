using System.Text.Json;
using Microsoft.Extensions.AI;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class GoogleFinishReasonTestSupport
{
    // Explicit contract, independent of the production converter and SDK enumeration.
    internal static readonly (string Native, ChatFinishReason Expected)[] DefinedReasons =
    [
        ("FINISH_REASON_UNSPECIFIED", ChatFinishReason.Stop),
        ("STOP", ChatFinishReason.Stop),
        ("MAX_TOKENS", ChatFinishReason.Length),
        ("SAFETY", ChatFinishReason.ContentFilter),
        ("RECITATION", ChatFinishReason.ContentFilter),
        ("LANGUAGE", ChatFinishReason.ContentFilter),
        ("OTHER", new ChatFinishReason("OTHER")),
        ("BLOCKLIST", ChatFinishReason.ContentFilter),
        ("PROHIBITED_CONTENT", ChatFinishReason.ContentFilter),
        ("SPII", ChatFinishReason.ContentFilter),
        ("MALFORMED_FUNCTION_CALL", new ChatFinishReason("MALFORMED_FUNCTION_CALL")),
        ("IMAGE_SAFETY", ChatFinishReason.ContentFilter),
        ("IMAGE_PROHIBITED_CONTENT", ChatFinishReason.ContentFilter),
        ("IMAGE_OTHER", new ChatFinishReason("IMAGE_OTHER")),
        ("NO_IMAGE", new ChatFinishReason("NO_IMAGE")),
        ("IMAGE_RECITATION", ChatFinishReason.ContentFilter),
        ("UNEXPECTED_TOOL_CALL", new ChatFinishReason("UNEXPECTED_TOOL_CALL")),
        ("TOO_MANY_TOOL_CALLS", new ChatFinishReason("TOO_MANY_TOOL_CALLS")),
        ("MISSING_THOUGHT_SIGNATURE", new ChatFinishReason("MISSING_THOUGHT_SIGNATURE")),
        ("MALFORMED_RESPONSE", new ChatFinishReason("MALFORMED_RESPONSE")),
        ("ESCALATION", ChatFinishReason.ContentFilter),
        ("PUP_LIMITED_DISABLED", new ChatFinishReason("PUP_LIMITED_DISABLED")),
        ("CONTINUATION", new ChatFinishReason("CONTINUATION")),
        ("MODEL_ARMOR", ChatFinishReason.ContentFilter)
    ];

    internal static readonly string[] FutureReasons = ["FUTURE_FINISH_REASON", "stop", "Safety", "終わり_é_🙂", "  Future Reason\n"];

    internal static IEnumerable<(string Native, ChatFinishReason Expected)> RepresentableReasons
        => DefinedReasons.Concat(FutureReasons.Select(value => (value, new ChatFinishReason(value))));

    internal static string WithContent(string? reason, string content) => content switch
    {
        "empty" => Candidate(reason: reason, message: FinishMessage, ratings: Ratings),
        "text" => Candidate("""{"role":"model","parts":[{"text":"  answer\n"}]}""", reason, FinishMessage, Ratings),
        _ => Candidate("""{"role":"model","parts":[{"functionCall":{"id":"call1","name":"echo","args":{"value":"東京"}},"thoughtSignature":"c2ln"}]}""",
            reason, FinishMessage, Ratings)
    };

    internal static void AssertReason(ChatFinishReason? actual, ChatFinishReason? expected)
    {
        Assert.AreEqual(expected, actual);

        // ChatFinishReason equality ignores case; verify the original spelling too.
        Assert.AreEqual(expected?.Value, actual?.Value);
    }

    internal static void AssertRestoredDiagnostics(ChatResponse response, string native)
    {
        Assert.AreEqual(native, AsJson(response.AdditionalProperties![FinishReasonKey]).GetString());
        Assert.AreEqual(FinishMessage, AsJson(response.AdditionalProperties[FinishMessageKey]).GetString());
        JsonElement ratings = AsJson(response.AdditionalProperties[SafetyRatingsKey]);
        Assert.AreEqual(2, ratings.GetArrayLength());
        Assert.AreEqual("HARM_CATEGORY_HATE_SPEECH", ratings[0].GetProperty("category").GetString());
        Assert.IsTrue(ratings[0].GetProperty("blocked").GetBoolean());
        Assert.AreEqual(0.75, ratings[0].GetProperty("probabilityScore").GetDouble());
        JsonElement feedback = AsJson(response.AdditionalProperties[PromptFeedbackKey]);
        Assert.AreEqual("SAFETY", feedback.GetProperty("blockReason").GetString());
        Assert.AreEqual(FinishMessage, feedback.GetProperty("blockReasonMessage").GetString());
        Assert.AreEqual(2, feedback.GetProperty("safetyRatings").GetArrayLength());
    }

    private static JsonElement AsJson(object? value) => JsonSerializer.SerializeToElement(value);
}