using System.Buffers;
using System.Text;
using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.Google.Interactions;

/// <summary>
/// Invocation-local attribution. Native snapshots are retained independently of text and usage;
/// normalized spans are resolved only against the completed ledger, never against a delivered update.
/// </summary>
internal sealed class GoogleAttributionAccumulator(bool streaming)
{
    internal const string FragmentIdProperty = "google.fragment_id";
    internal const string CompletedTextProperty = "google.completed_text";
    internal const string AttributionOnlyProperty = "google.attribution_only";

    private readonly string invocationId = Guid.NewGuid().ToString("N");
    private readonly List<NativePart> parts = [];
    private readonly List<Snapshot<GroundingMetadata>> grounding = [];
    private readonly List<Snapshot<CitationMetadata>> citations = [];
    private readonly List<string> queries = [];
    private readonly HashSet<string> querySet = new(StringComparer.Ordinal);
    private readonly List<GroundingChunk> sources = [];
    private readonly HashSet<(string?, string?)> sourceSet = [];
    private SearchEntryPoint? entryPoint;
    private bool hasSearch;
    private int eventIndex;
    private int scopeIndex;
    private string? responseId;
    private bool continuation;

    internal void Observe(GenerateContentResponse response)
    {
        this.eventIndex++;
        if (this.continuation || response.ResponseId is { } id && this.responseId is not null && id != this.responseId)
            this.scopeIndex++;
        this.responseId = response.ResponseId ?? this.responseId;
        Candidate? candidate = response.Candidates?.FirstOrDefault();
        this.continuation = candidate?.FinishReason == FinishReason.Continuation;
        if (candidate?.CitationMetadata is { } citationMetadata)
            this.citations.Add(new(citationMetadata, this.scopeIndex, this.eventIndex));
        if (candidate?.GroundingMetadata is not { } metadata) return;

        this.grounding.Add(new(metadata, this.scopeIndex, this.eventIndex));
        if (metadata.WebSearchQueries is { } suppliedQueries)
        {
            this.hasSearch = true;
            foreach (string query in suppliedQueries)
                if (query is not null && this.querySet.Add(query)) this.queries.Add(query);
        }
        if (metadata.SearchEntryPoint is { } suppliedEntry)
        {
            this.hasSearch = true;
            this.entryPoint = suppliedEntry;
        }
        foreach (GroundingChunk chunk in metadata.GroundingChunks ?? [])
        {
            if (chunk?.Web is not { } web) continue;
            this.hasSearch = true;
            if (this.sourceSet.Add((web.Uri, web.Title))) this.sources.Add(chunk);
        }
    }

    internal void AddPart(Part part, int partIndex, AIContent? content)
    {
        string fragmentId = $"{this.invocationId}:{this.parts.Count}";
        TextContent? text = content as TextContent;
        if (streaming && content is TextContent or TextReasoningContent)
            (content.AdditionalProperties ??= new())[FragmentIdProperty] = fragmentId;
        this.parts.Add(new(part, partIndex, this.scopeIndex, this.eventIndex, fragmentId, text, text?.Text));
    }

    internal void Complete(IList<AIContent> contents, ref AdditionalPropertiesDictionary? properties)
    {
        if (this.grounding.Count > 0)
            (properties ??= new())["google.grounding_metadata"] = this.grounding.Select(s => s.Metadata).ToList();
        if (this.citations.Count > 0)
            (properties ??= new())["google.citation_metadata"] = this.citations.Select(s => s.Metadata).ToList();

        Dictionary<NativePart, List<AIAnnotation>> annotations = [];
        List<AIAnnotation> spanless = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (Snapshot<GroundingMetadata> snapshot in this.grounding)
        {
            foreach (GroundingSupport support in snapshot.Metadata.GroundingSupports ?? [])
            {
                if (support is null) continue;
                List<FragmentSpan>? spans = this.ResolveSupport(snapshot, support.Segment);
                List<int> indices = support.GroundingChunkIndices ?? [];
                if (indices.Count == 0) AddSupport(null);
                foreach (int index in indices)
                {
                    GroundingChunk? chunk = index >= 0 && index < (snapshot.Metadata.GroundingChunks?.Count ?? 0)
                        ? snapshot.Metadata.GroundingChunks![index] : null;
                    // Retrieval, Maps and other grounding remain available in native metadata only.
                    if (chunk is not null && chunk.Web is null) continue;
                    AddSupport(chunk);
                }

                void AddSupport(GroundingChunk? chunk)
                {
                    JsonElement original = JsonSerializer.SerializeToElement(support);
                    JsonElement originalChunk = JsonSerializer.SerializeToElement(chunk);
                    string key = $"support:{original}:{originalChunk}";
                    Publish(key, chunk is null ? null : spans, () => new CitationAnnotation
                    {
                        Title = chunk?.Web?.Title,
                        Url = AbsoluteUri(chunk?.Web?.Uri),
                        Snippet = support.Segment?.Text,
                        RawRepresentation = support,
                        AdditionalProperties = new()
                        {
                            ["google.grounding_support"] = original,
                            ["google.grounding_chunk"] = originalChunk
                        }
                    });
                }
            }
        }

        foreach (Snapshot<CitationMetadata> snapshot in this.citations)
        {
            foreach (Citation citation in snapshot.Metadata.Citations ?? [])
            {
                if (citation is null) continue;
                JsonElement original = JsonSerializer.SerializeToElement(citation);
                NativePart[] answer = this.parts.Where(p => p.Scope == snapshot.Scope && p.Value is not null).ToArray();
                List<FragmentSpan>? spans = Resolve(answer, citation.StartIndex, citation.EndIndex, utf8: false, expected: null);
                if (this.scopeIndex > 0)
                {
                    List<FragmentSpan>? accumulated = Resolve(this.parts.Where(p => p.Value is not null).ToArray(),
                        citation.StartIndex, citation.EndIndex, utf8: false, expected: null);
                    spans = spans is null ? accumulated : accumulated is not null && !spans.SequenceEqual(accumulated) ? null : spans;
                }
                Publish($"citation:{original}", spans, () => new CitationAnnotation
                {
                    Title = citation.Title,
                    Url = AbsoluteUri(citation.Uri),
                    RawRepresentation = citation,
                    AdditionalProperties = new() { ["google.citation"] = original }
                });
            }
        }

        foreach (NativePart part in this.parts)
        {
            if (!annotations.TryGetValue(part, out List<AIAnnotation>? supplied)) continue;
            if (!streaming)
                part.Text!.Annotations = supplied;
            else
                contents.Add(new TextContent("")
                {
                    RawRepresentation = part.Part,
                    Annotations = supplied,
                    AdditionalProperties = new()
                    {
                        [FragmentIdProperty] = part.FragmentId,
                        [CompletedTextProperty] = part.Value,
                        [AttributionOnlyProperty] = true
                    }
                });
        }
        if (spanless.Count > 0)
            contents.Add(new TextContent("")
            {
                Annotations = spanless,
                AdditionalProperties = new() { [AttributionOnlyProperty] = true }
            });

        if (this.hasSearch)
        {
            string callId = Guid.NewGuid().ToString("N");
            List<AIContent> outputs = [];
            List<AIAnnotation> sourceAnnotations = [];
            foreach (GroundingChunk chunk in this.sources)
            {
                CitationAnnotation annotation = new()
                {
                    Title = chunk.Web!.Title,
                    Url = AbsoluteUri(chunk.Web.Uri),
                    RawRepresentation = chunk,
                    AdditionalProperties = new() { ["google.grounding_chunk"] = JsonSerializer.SerializeToElement(chunk) }
                };
                sourceAnnotations.Add(annotation);
                if (annotation.Url is { } uri)
                    outputs.Add(new UriContent(uri, "text/html")
                    {
                        RawRepresentation = chunk,
                        AdditionalProperties = new() { ["title"] = chunk.Web.Title }
                    });
            }
            contents.Add(new WebSearchToolCallContent(callId) { Queries = this.queries });
            contents.Add(new WebSearchToolResultContent(callId)
            {
                Outputs = outputs,
                Annotations = sourceAnnotations,
                AdditionalProperties = this.entryPoint is { } entry
                    ? new() { ["google.search_entry_point"] = entry } : null
            });
        }

        void Publish(string key, List<FragmentSpan>? spans, Func<CitationAnnotation> create)
        {
            // Preserve every native snapshot, but do not repeat identical normalized attributions.
            string association = spans is null ? "spanless" : string.Join(";", spans.Select(s => $"{s.Part.FragmentId}:{s.Start}:{s.End}"));
            if (!seen.Add($"{key}:{association}")) return;
            if (spans is null || spans.Count == 0)
            {
                spanless.Add(create());
                return;
            }
            foreach (FragmentSpan span in spans)
            {
                CitationAnnotation annotation = create();
                annotation.AnnotatedRegions = [new TextSpanAnnotatedRegion { StartIndex = span.Start, EndIndex = span.End }];
                if (!annotations.TryGetValue(span.Part, out List<AIAnnotation>? list))
                    annotations.Add(span.Part, list = []);
                list.Add(annotation);
            }
        }
    }

    private List<FragmentSpan>? ResolveSupport(Snapshot<GroundingMetadata> snapshot, Segment? segment)
    {
        if (segment is null || (segment.PartIndex ?? 0) < 0) return null;
        int index = segment.PartIndex ?? 0;
        NativePart[] scope = this.parts.Where(p => p.Scope == snapshot.Scope).ToArray();
        List<NativePart[]> interpretations = [];
        AddLogicalPart(scope);
        // Native multipart indices and event-local indices can coexist with stream delta indices.
        if (index < scope.Length) interpretations.Add([scope[index]]);
        NativePart? local = scope.FirstOrDefault(p => p.Event == snapshot.Event && p.Index == index);
        if (local is not null) interpretations.Add([local]);
        // Continuation responses may report offsets over the full invocation or the new response.
        if (this.scopeIndex > 0) AddLogicalPart(this.parts.ToArray());

        List<FragmentSpan>? match = null;
        foreach (NativePart[] interpretation in interpretations)
        {
            List<FragmentSpan>? spans = Resolve(interpretation, segment.StartIndex ?? 0, segment.EndIndex,
                utf8: true, expected: segment.Text);
            if (spans is null) continue;
            if (match is null) match = spans;
            else if (!match.SequenceEqual(spans)) return null;
        }
        return match;

        void AddLogicalPart(NativePart[] ledger)
        {
            NativePart[] slot = ledger.Where(p => p.Index == index).ToArray();
            if (slot.Length > 0) interpretations.Add(slot);
        }
    }

    private static List<FragmentSpan>? Resolve(NativePart[] fragments, int? start, int? end, bool utf8, string? expected)
    {
        if (start is not { } from || end is not { } to || from < 0 || to <= from ||
            fragments.Length == 0 || fragments.Any(f => f.Value is null)) return null;
        string text = string.Concat(fragments.Select(f => f.Value));
        if (utf8)
        {
            if (!TryUtf16Index(text, from, out from) || !TryUtf16Index(text, to, out to)) return null;
        }
        else if (to > text.Length || !IsBoundary(text, from) || !IsBoundary(text, to)) return null;
        if (expected is not null && !text.AsSpan(from, to - from).SequenceEqual(expected)) return null;

        List<FragmentSpan> result = [];
        int offset = 0;
        foreach (NativePart fragment in fragments)
        {
            int length = fragment.Value!.Length;
            int localStart = Math.Max(from - offset, 0);
            int localEnd = Math.Min(to - offset, length);
            if (localStart < localEnd) result.Add(new(fragment, localStart, localEnd));
            offset += length;
        }
        return result;
    }

    private static bool TryUtf16Index(string text, int byteIndex, out int index)
    {
        int bytes = 0;
        index = 0;
        while (bytes < byteIndex && index < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out int consumed) != OperationStatus.Done) return false;
            bytes += rune.Utf8SequenceLength;
            index += consumed;
        }
        return bytes == byteIndex;
    }

    private static bool IsBoundary(string text, int index) => index >= 0 && index <= text.Length &&
        !(index > 0 && index < text.Length && char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]));

    private static Uri? AbsoluteUri(string? value) => Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) ? uri : null;
    private sealed record NativePart(Part Part, int Index, int Scope, int Event, string FragmentId, TextContent? Text, string? Value);
    private sealed record Snapshot<T>(T Metadata, int Scope, int Event);
    private sealed record FragmentSpan(NativePart Part, int Start, int End);
}
