using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class GoogleAttributionTestSupport
{
    internal const string GroundingKey = "google.grounding_metadata";
    internal const string CitationKey = "google.citation_metadata";
    internal const string AttributionOnly = "google.attribution_only";
    internal const string FragmentKey = "google.fragment_id";
    internal const string CompletedTextKey = "google.completed_text";
    internal const string EntryKey = "google.search_entry_point";

    internal const string Legacy = """
                                   {"citationSources":[{"startIndex":2,"endIndex":8,"title":"Legacy","uri":"https://example.com/legacy",
                                     "license":"CC-BY","publicationDate":{"year":2020,"month":2,"day":3}},
                                    {"startIndex":-1,"endIndex":999,"title":"Unresolved","uri":"bad url"}]}
                                   """;

    internal const string Grounding = """
                                      {"webSearchQueries":["first query","first query","second query"],
                                       "searchEntryPoint":{"renderedContent":"  <div>Google &amp; Search</div>\n","sdkBlob":"W1sicXVlcnkiLCJ1cmwiXV0="},
                                       "groundingChunks":[{"web":{"uri":"https://example.com/a","title":"Alpha"}},
                                                          {"web":{"uri":"https://example.com/b","title":"Beta"}}],
                                       "groundingSupports":[{"segment":{"startIndex":2,"endIndex":8,"text":"answer"},
                                                             "groundingChunkIndices":[0,1],"confidenceScores":[0.9,0.8]}]}
                                      """;

    internal static string Event(string? grounding = null, string? citations = null,
        string? reason = "STOP", string[]? parts = null, string? responseId = null)
    {
        JsonArray candidates = JsonNode.Parse(PartsCandidate(reason, parts ?? []))!.AsArray();
        if (grounding is not null)
        {
            candidates[0]!["groundingMetadata"] = JsonNode.Parse(grounding);
        }

        if (citations is not null)
        {
            candidates[0]!["citationMetadata"] = JsonNode.Parse(citations);
        }

        JsonObject envelope = JsonNode.Parse(Envelope(candidates.ToJsonString(), usage: Usage()))!.AsObject();
        if (responseId is not null)
        {
            envelope["responseId"] = responseId;
        }

        return envelope.ToJsonString();
    }

    internal static string Support(string segment, string chunks = "[{\"web\":{\"uri\":\"https://example.com/a\",\"title\":\"Alpha\"}}]",
        string indices = "[0]") => $$"""
                                     {"groundingChunks":{{chunks}},"groundingSupports":[{"segment":{{segment}},"groundingChunkIndices":{{indices}},"confidenceScores":[0.75]}]}
                                     """;

    internal static CitationAnnotation[] Citations(ChatResponse response) => response.Messages
        .SelectMany(m => m.Contents).SelectMany(c => c.Annotations ?? []).OfType<CitationAnnotation>().ToArray();

    internal static (TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span)[] Spans(ChatResponse response)
        => response.Messages.SelectMany(m => m.Contents).OfType<TextContent>()
            .SelectMany(t => (t.Annotations ?? []).OfType<CitationAnnotation>()
                .SelectMany(c => (c.AnnotatedRegions ?? []).OfType<TextSpanAnnotatedRegion>().Select(s => (t, c, s)))).ToArray();

    internal static JsonElement AsJson(object? value) => JsonSerializer.SerializeToElement(value);

    internal static string? Text(AIContent content) => content switch
    {
        TextContent text => text.Text,
        TextReasoningContent reasoning => reasoning.Text,
        _ => null
    };

    internal static void AssertSearch(ChatResponse response)
    {
        AIContent[] contents = response.Messages.SelectMany(m => m.Contents).ToArray();
        WebSearchToolCallContent call = contents.OfType<WebSearchToolCallContent>().Single();
        WebSearchToolResultContent result = contents.OfType<WebSearchToolResultContent>().Single();
        Assert.AreEqual(call.CallId, result.CallId);
        Assert.IsFalse(string.IsNullOrEmpty(call.CallId));
        CollectionAssert.AreEqual(new[] { "first query", "second query" }, call.Queries!.ToArray());
        CollectionAssert.AreEqual(new[] { "https://example.com/a", "https://example.com/b" },
            result.Outputs!.OfType<UriContent>().Select(c => c.Uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEqual(new[] { "Alpha", "Beta" },
            result.Outputs!.Select(c => AsJson(c.AdditionalProperties!["title"]).GetString()).ToArray());
        JsonElement entry = AsJson(result.AdditionalProperties![EntryKey]);
        Assert.AreEqual("  <div>Google &amp; Search</div>\n", entry.GetProperty("renderedContent").GetString());
        Assert.AreEqual("W1sicXVlcnkiLCJ1cmwiXV0=", entry.GetProperty("sdkBlob").GetString());
        Assert.HasCount(2, result.Annotations!);
        Assert.IsFalse(contents.Any(c => c is FunctionCallContent));
    }
}