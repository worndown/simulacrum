using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleAttributionTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleInteractionsAttributionTests
{
    public static IEnumerable<object[]> UnicodeCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string prefix in new[] { " \t", "é", "東京", "🙂", "e\u0301", "\r\n\u3000" })
        {
            yield return [streaming, prefix];
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task RecordedSearch_PreservesQueriesSourcesEntryPointAndSupports(bool streaming, bool vertex)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "GoogleSearch",
            $"{(vertex ? "vertex" : "gemini")}{(streaming ? "-stream" : "")}.json");
        JsonArray bodies = JsonNode.Parse(await System.IO.File.ReadAllTextAsync(file))!.AsArray();
        string[] events = bodies.Select(b => b!.ToJsonString()).ToArray();
        string expected = string.Concat(bodies.SelectMany(b => b!["candidates"]!.AsArray())
            .SelectMany(c => c!["content"]?["parts"]?.AsArray() ?? []).Select(p => p!["text"]?.GetValue<string>()));
        using ScriptedHttpHandler handler = Handler(streaming, events);
        using GoogleInteractionsChatClient client = ChatClient(handler, vertex);
        CapturedResponses captured = await Capture(client, streaming);
        JsonNode metadata = bodies.Last(b => b!["candidates"]![0]!["groundingMetadata"]?["webSearchQueries"] is not null)!["candidates"]![0]!["groundingMetadata"]!;
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual(expected, response.Text);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.HasCount(bodies.Count(b => b!["candidates"]![0]!["groundingMetadata"] is not null),
                AsJson(response.AdditionalProperties![GroundingKey]).EnumerateArray().ToArray());
            WebSearchToolCallContent call = response.Messages.Single().Contents.OfType<WebSearchToolCallContent>().Single();
            CollectionAssert.AreEqual(metadata["webSearchQueries"]!.AsArray().Select(q => q!.GetValue<string>()).Distinct().ToArray(), call.Queries!.ToArray());
            WebSearchToolResultContent result = response.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single();
            Assert.AreEqual(call.CallId, result.CallId);
            Assert.IsTrue(JsonElement.DeepEquals(AsJson(metadata["searchEntryPoint"]), AsJson(result.AdditionalProperties![EntryKey])));
            Assert.HasCount(metadata["groundingChunks"]!.AsArray().Count, result.Outputs!);
        }

        ChatResponse exact = captured.Responses[^1];
        IGrouping<string, (TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span)>[] grouped = Spans(exact).GroupBy(s => AsJson(s.Citation.AdditionalProperties!["google.grounding_support"]).ToString()
                                                                                                                                               + AsJson(s.Citation.AdditionalProperties!["google.grounding_chunk"]).ToString()).ToArray();
        Assert.HasCount(metadata["groundingSupports"]!.AsArray().Sum(s => s!["groundingChunkIndices"]!.AsArray().Count), grouped);
        foreach (IGrouping<string, (TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span)> group in grouped)
        {
            Assert.AreEqual(group.First().Citation.Snippet,
                string.Concat(group.Select(s => s.Text.Text[s.Span.StartIndex!.Value..s.Span.EndIndex!.Value])));
        }

        foreach ((TextContent text, CitationAnnotation citation, TextSpanAnnotatedRegion span) in Spans(exact))
        {
            Assert.IsNotNull(citation.RawRepresentation);
            Assert.IsNotNull(citation.AdditionalProperties!["google.grounding_support"]);
            Assert.IsTrue(span.EndIndex > span.StartIndex);
            Assert.IsTrue(text.Text.Length >= span.EndIndex);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SearchAndLegacyCitations_RetainNativeAndSerializableMetadata(bool streaming)
    {
        const string legacy = """{"citations":[{"startIndex":2,"endIndex":8,"uri":"bad url","title":"Legacy","license":"CC-BY","publicationDate":{"year":2020,"month":2,"day":3}}]}""";
        using ScriptedHttpHandler handler = Handler(streaming, Event(Grounding, legacy, parts: [TextPart("  answer  ")]));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("  answer  ", response.Text);
            AssertSearch(response);
            Assert.HasCount(1, AsJson(response.AdditionalProperties![GroundingKey]).EnumerateArray().ToArray());
            Assert.HasCount(1, AsJson(response.AdditionalProperties![CitationKey]).EnumerateArray().ToArray());
        }

        Assert.HasCount(3, Spans(captured.Responses[^1]));
        ChatResponse exact = captured.Responses[^1];
        GroundingMetadata nativeGrounding = ((List<GroundingMetadata>)exact.AdditionalProperties![GroundingKey]!)[0];
        foreach ((TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span) support in Spans(exact).Where(s => s.Citation.Title != "Legacy"))
        {
            Assert.AreSame(nativeGrounding.GroundingSupports![0], support.Citation.RawRepresentation);
        }

        WebSearchToolResultContent search = exact.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single();
        Assert.AreSame(nativeGrounding.GroundingChunks![0], search.Annotations![0].RawRepresentation);
        CitationAnnotation citation = Spans(captured.Responses[^1]).Single(s => s.Citation.Title == "Legacy").Citation;
        Assert.IsInstanceOfType<Citation>(citation.RawRepresentation);
        Assert.AreSame(((List<CitationMetadata>)exact.AdditionalProperties[CitationKey]!)[0].Citations![0], citation.RawRepresentation);
        Assert.IsNull(citation.Url);
        JsonElement original = AsJson(citation.AdditionalProperties!["google.citation"]);
        Assert.AreEqual("CC-BY", original.GetProperty("license").GetString());
        Assert.AreEqual(2020, original.GetProperty("publicationDate").GetProperty("year").GetInt32());
    }

    [TestMethod]
    public async Task MetadataSnapshots_BeforeAndAfterTextRetainEmptyObjectsDeduplicateSearchAndLatestEntry()
    {
        JsonObject later = JsonNode.Parse(Grounding)!.AsObject();
        later["searchEntryPoint"] = new JsonObject { ["renderedContent"] = "latest", ["sdkBlob"] = "eA==" };
        using ScriptedHttpHandler handler = Handler(true,
            Event(Grounding, "{}", reason: null), Event("{}", "null", reason: null),
            Event(reason: null, parts: [TextPart("  ans")]), Event(reason: null, parts: [TextPart("wer  ")]),
            Event(later.ToJsonString()), Event("null"), Envelope(usage: Usage()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("  answer  ", response.Text);
            Assert.HasCount(3, AsJson(response.AdditionalProperties![GroundingKey]).EnumerateArray().ToArray());
            Assert.HasCount(1, AsJson(response.AdditionalProperties![CitationKey]).EnumerateArray().ToArray());
            WebSearchToolResultContent search = response.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single();
            Assert.HasCount(2, search.Outputs!);
            Assert.AreEqual("latest", AsJson(search.AdditionalProperties![EntryKey]).GetProperty("renderedContent").GetString());
        }

        Assert.HasCount(4, Spans(captured.Responses[^1])); // Two sources, split across two fragments; repeated support suppressed.
        AssertTerminal(captured, ChatFinishReason.Stop);
        Assert.IsTrue(captured.Updates.Take(2).SelectMany(u => u.Contents).OfType<TextContent>().All(t => t.Annotations is null));
    }

    [TestMethod]
    [DynamicData(nameof(UnicodeCases))]
    public async Task Grounding_ConvertsUtf8AndHonorsNonzeroPartAfterReasoningAndMedia(bool streaming, string prefix)
    {
        string text = prefix + "answer🙂";
        int start = Encoding.UTF8.GetByteCount(prefix);
        string grounding = Support($$"""{"partIndex":2,"startIndex":{{start}},"endIndex":{{start + 6}},"text":"answer"}""");
        using ScriptedHttpHandler handler = Handler(streaming, Event(grounding, parts:
            [TextPart("thinking", true), """{"inlineData":{"data":"eA==","mimeType":"image/png"}}""", TextPart(text)]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        (TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span) span = Spans(captured.Responses[^1]).Single();
        Assert.AreEqual(prefix.Length, span.Span.StartIndex);
        Assert.AreEqual(prefix.Length + 6, span.Span.EndIndex);
        Assert.AreEqual("answer", span.Text.Text[span.Span.StartIndex!.Value..span.Span.EndIndex!.Value]);
        Assert.AreEqual(text, captured.Responses[^1].Text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyCandidateSpans_SplitAcrossOrdinaryPartsExcludingReasoningAndMedia(bool streaming)
    {
        const string citations = """{"citationSources":[{"startIndex":2,"endIndex":8,"title":"Legacy","uri":"https://example.com"}]}""";
        using ScriptedHttpHandler handler = Handler(streaming, Event(citations: citations, parts:
            [TextPart("  ans"), TextPart("hidden", true), """{"inlineData":{"data":"eA==","mimeType":"image/png"}}""", TextPart("wer  ")]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        (TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span)[] spans = Spans(captured.Responses[^1]);
        Assert.HasCount(2, spans);
        CollectionAssert.AreEqual(new[] { "ans", "wer" }, spans.Select(s => s.Text.Text[s.Span.StartIndex!.Value..s.Span.EndIndex!.Value]).ToArray());
        Assert.AreEqual("  answer  ", captured.Responses[^1].Text);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"endIndex\":1}")]
    [DataRow("{\"startIndex\":-1,\"endIndex\":7}")]
    [DataRow("{\"endIndex\":999}")]
    [DataRow("{\"startIndex\":1,\"endIndex\":7}")]
    [DataRow("{\"partIndex\":9,\"endIndex\":7}")]
    [DataRow("{\"endIndex\":7,\"text\":\"mismatch\"}")]
    public async Task InvalidSegments_PreserveUsableTextAndSpanlessNativeAttribution(string segment)
    {
        using ScriptedHttpHandler handler = Handler(true, Event(Support(segment), parts: [TextPart("éanswer")]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        Assert.AreEqual("éanswer", captured.Responses[^1].Text);
        Assert.IsEmpty(Spans(captured.Responses[^1]));
        TextContent carrier = captured.Responses[^1].Messages.Single().Contents.OfType<TextContent>()
            .Single(t => t.AdditionalProperties?.ContainsKey(AttributionOnly) == true);
        Assert.AreEqual("", carrier.Text);
        Assert.IsInstanceOfType<GroundingSupport>(carrier.Annotations!.Single().RawRepresentation);
        Assert.IsNotNull(carrier.Annotations!.Single().AdditionalProperties!["google.grounding_support"]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MetadataOnlyAndUnsupportedChunks_RemainNativeWithSpanlessCitations(bool streaming)
    {
        const string chunks = """[{"retrievedContext":{"uri":"https://example.com/retrieval","title":"Retrieved","text":"raw"}},{"maps":{"uri":"https://example.com/maps","title":"Maps"}},{"web":{"uri":"bad url","title":"Bad"}}]""";
        using ScriptedHttpHandler handler = Handler(streaming, Event(Support("{\"endIndex\":3}", chunks, "[0,1,2,99]")));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, streaming);
        ChatResponse response = captured.Responses[^1];
        Assert.AreEqual("", response.Text);
        Assert.IsEmpty(Spans(response));
        Assert.IsNotNull(response.AdditionalProperties![GroundingKey]);
        Assert.IsTrue(Citations(response).Any(c => c.Title == "Bad" && c.Url is null));
        WebSearchToolResultContent result = response.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single();
        Assert.IsEmpty(result.Outputs!);
        Assert.IsFalse(Citations(response).Any(c => c.Title is "Retrieved" or "Maps"));
    }

    [TestMethod]
    public async Task StreamingFragments_RestoreOriginalMixedOrderWithoutMutationAndEnumerateOnce()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Event(reason: null, parts: [TextPart("  ans", signature: "c2ln"), TextPart("hidden", true)]),
            Event(reason: null, parts: [TextPart("wer  ")]), Event(Grounding));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        List<string> delivered = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]))
        {
            updates.Add(update);
            delivered.Add(JsonSerializer.Serialize(update));
        }

        AIContent[][] original = updates.Select(u => u.Contents.ToArray()).ToArray();
        Assert.AreEqual("  answer  ", updates.ToChatResponse().Text);
        int enumerations = 0;

        IEnumerable<ChatResponseUpdate> Once()
        {
            Assert.AreEqual(1, ++enumerations);
            foreach (ChatResponseUpdate update in updates)
            {
                yield return update;
            }
        }

        ChatResponse response = Once().ToChatResponseWithRawRepresentation();
        Assert.AreEqual("  answer  ", response.Text);
        CollectionAssert.AreEqual(new[] { "  ans", "", "hidden", "wer  " },
            response.Messages.Single().Contents.Take(4).Select(Text).ToArray());
        Assert.HasCount(4, Spans(response));
        foreach ((TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span) span in Spans(response))
        {
            Assert.IsInstanceOfType<Part>(span.Text.RawRepresentation);
        }

        for (int i = 0; i < original.Length; i++)
        {
            CollectionAssert.AreEqual(original[i], updates[i].Contents.ToArray());
            Assert.AreEqual(delivered[i], JsonSerializer.Serialize(updates[i]));
        }

        Assert.IsTrue(original.Take(2).SelectMany(c => c).OfType<TextContent>().All(c => c.Annotations is null));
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
    public async Task JsonRoundTripAndFollowUp_SkipSearchAndAttributionCarriersPreserveTextAndSignatures(bool streaming, bool serialized, bool followUpStreaming)
    {
        string first = Event(Grounding, Legacy, parts: [TextPart("  answer  ", signature: "c2ln")]);
        string followUp = Event(parts: [TextPart("ok")]);
        Queue<HttpResponseMessage> replies = new([
            streaming ? EventStream(first) : ScriptedHttpHandler.JsonResponse(first),
            followUpStreaming ? EventStream(followUp) : ScriptedHttpHandler.JsonResponse(followUp)
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, streaming)).Responses[^1];
        ChatResponse restored = serialized ? JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response))! : response;
        Assert.AreEqual("  answer  ", restored.Text);
        AssertSearch(restored);
        Assert.HasCount(3, Spans(restored));
        if (serialized)
        {
            Assert.IsNull(Spans(restored)[0].Citation.RawRepresentation);
        }

        Assert.IsNotNull(Spans(restored)[0].Citation.AdditionalProperties!["google.grounding_support"]);
        ChatMessage[] history = [new(ChatRole.User, "question"), .. restored.Messages, new(ChatRole.User, "follow up")];
        if (followUpStreaming)
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(history))
            {
            }
        }
        else
        {
            await client.GetResponseAsync(history);
        }

        JsonElement contents = AsJson(handler.Requests[1].Body is { } body ? JsonNode.Parse(body) : null).GetProperty("contents");
        JsonElement[] parts = contents.EnumerateArray().Single(c => c.GetProperty("role").GetString() == "model").GetProperty("parts").EnumerateArray().ToArray();
        Assert.HasCount(1, parts);
        Assert.AreEqual("  answer  ", parts[0].GetProperty("text").GetString());
        Assert.AreEqual("c2ln", parts[0].GetProperty("thoughtSignature").GetString());
    }

    [TestMethod]
    [DataRow("eof")]
    [DataRow("read")]
    [DataRow("cancel")]
    [DataRow("dispose")]
    public async Task UnsuccessfulStream_DoesNotPublishCompletedAttribution(string termination)
    {
        using ControlledAnthropicSseStream stream = new();
        stream.Append(Sse(Event(Grounding, reason: termination == "eof" ? null : "STOP", parts: [TextPart("  answer  ")])));
        if (termination == "eof")
        {
            stream.Complete();
        }

        if (termination == "read")
        {
            stream.Fail(new IOException("failed read"));
        }

        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        using CancellationTokenSource cancellation = new();
        await using IAsyncEnumerator<ChatResponseUpdate> iterator = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")], cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.IsTrue(await iterator.MoveNextAsync());
        Assert.AreEqual("  answer  ", iterator.Current.Text);
        Assert.IsNull(iterator.Current.Contents.Single().Annotations);
        if (termination == "dispose")
        {
            return;
        }

        if (termination == "cancel")
        {
            cancellation.Cancel();
        }

        await Assert.ThrowsAsync<Exception>(async () => await iterator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OmittedZeroIndicesAndCrossEventUtf8Spans_SelectExactUnicodeText(bool streaming)
    {
        string grounding = Support("{\"endIndex\":6,\"text\":\"é🙂\"}");
        string[] events = streaming
            ? [Event(reason: null, parts: [TextPart("é")]), Event(reason: null, parts: [TextPart("🙂 tail")]), Event(grounding)]
            : [Event(grounding, parts: [TextPart("é🙂 tail")])];
        using ScriptedHttpHandler handler = Handler(streaming, events);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, streaming)).Responses[^1];
        Assert.AreEqual("é🙂 tail", response.Text);
        Assert.AreEqual("é🙂", string.Concat(Spans(response).Select(s => s.Text.Text[s.Span.StartIndex!.Value..s.Span.EndIndex!.Value])));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyLateMetadata_SplitsAcrossStreamingFragmentsAndSurvivesMissingEvents(bool before)
    {
        const string legacy = """{"citationSources":[{"startIndex":2,"endIndex":8,"title":"Legacy","uri":"https://example.com"}]}""";
        List<string> events = [];
        if (before)
        {
            events.Add(Event(citations: legacy, reason: null));
        }

        events.Add(Event(reason: null, parts: [TextPart("  ans"), TextPart("hidden", true)]));
        events.Add(Event(reason: null, parts: [TextPart("wer  ")]));
        events.Add(Event(citations: before ? null : legacy));
        events.Add(Event(citations: "null"));
        using ScriptedHttpHandler handler = Handler(true, events.ToArray());
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        Assert.HasCount(2, Spans(response));
        Assert.AreEqual("answer", string.Concat(Spans(response).Select(s => s.Text.Text[s.Span.StartIndex!.Value..s.Span.EndIndex!.Value])));
        Assert.HasCount(1, AsJson(response.AdditionalProperties![CitationKey]).EnumerateArray().ToArray());
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"startIndex\":2}")]
    [DataRow("{\"startIndex\":-1,\"endIndex\":4}")]
    [DataRow("{\"startIndex\":6,\"endIndex\":2}")]
    [DataRow("{\"startIndex\":2,\"endIndex\":2}")]
    [DataRow("{\"startIndex\":0,\"endIndex\":999}")]
    public async Task InvalidLegacySpans_RetainSpanlessCitationAndOriginalOffsets(string offsets)
    {
        JsonObject citation = JsonNode.Parse(offsets)!.AsObject();
        citation["title"] = "Legacy";
        using ScriptedHttpHandler handler = Handler(false, Event(citations:
            new JsonObject { ["citationSources"] = new JsonArray(citation) }.ToJsonString(), parts: [TextPart("answer")]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, false)).Responses.Single();
        Assert.AreEqual("answer", response.Text);
        Assert.IsEmpty(Spans(response));
        CitationAnnotation annotation = Citations(response).Single();
        Assert.IsInstanceOfType<Citation>(annotation.RawRepresentation);
        Assert.IsNull(annotation.Url);
        Assert.IsNotNull(annotation.AdditionalProperties!["google.citation"]);
    }

    [TestMethod]
    [DataRow(null, 0)]
    [DataRow("first", 1)]
    [DataRow("later", 1)]
    public async Task AmbiguousEventAndAccumulatedPartSpans_RequireSuppliedTextToDisambiguate(string? snippet, int expectedSpans)
    {
        JsonObject segment = new() { ["endIndex"] = 5 };
        if (snippet is not null)
        {
            segment["text"] = snippet;
        }

        using ScriptedHttpHandler handler = Handler(true,
            Event(reason: null, parts: [TextPart("first")]),
            Event(Support(segment.ToJsonString()), parts: [TextPart("later")]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        Assert.AreEqual("firstlater", response.Text);
        Assert.HasCount(expectedSpans, Spans(response));
        if (snippet is not null)
        {
            Assert.AreEqual(snippet, Spans(response).Single().Text.Text);
        }
        else
        {
            Assert.IsTrue(response.Messages.Single().Contents.OfType<TextContent>()
                .Any(t => t.Text == "" && t.Annotations is { Count: > 0 } && t.AdditionalProperties!.ContainsKey(AttributionOnly)));
        }
    }

    [TestMethod]
    public async Task RepeatedSources_DeduplicateOnlyIdenticalUriTitlePairsInFirstSeenOrder()
    {
        const string chunks = """[{"web":{"uri":"https://example.com/a","title":"Alpha"}},{"web":{"uri":"https://example.com/a","title":"Other"}},{"web":{"uri":"https://example.com/a","title":"Alpha"}}]""";
        using ScriptedHttpHandler handler = Handler(true,
            Event(Support("{\"endIndex\":6,\"text\":\"answer\"}", chunks, "[0,1]"), reason: null, parts: [TextPart("answer")]),
            Event(Support("{\"endIndex\":6,\"text\":\"answer\"}", chunks, "[0,1]")));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        WebSearchToolResultContent result = response.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single();
        CollectionAssert.AreEqual(new[] { "Alpha", "Other" }, result.Outputs!.Select(o => o.AdditionalProperties!["title"]).ToArray());
        Assert.HasCount(2, Spans(response));
        Assert.HasCount(2, AsJson(response.AdditionalProperties![GroundingKey]).EnumerateArray().ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SelectedCandidateOnly_PreservesEmptyMetadataWithoutInventingSearch(bool streaming)
    {
        JsonObject first = JsonNode.Parse(Event("{}", "{}", parts: [TextPart("answer")]))!.AsObject();
        first["candidates"]!.AsArray().Add(JsonNode.Parse(Event(Grounding, parts: [TextPart("ignored")]))!["candidates"]![0]!.DeepClone());
        using ScriptedHttpHandler handler = Handler(streaming, first.ToJsonString());
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, streaming)).Responses[^1];
        Assert.AreEqual("answer", response.Text);
        Assert.IsFalse(response.Messages.Single().Contents.Any(c => c is WebSearchToolCallContent or WebSearchToolResultContent));
        Assert.HasCount(1, AsJson(response.AdditionalProperties![GroundingKey]).EnumerateArray().ToArray());
        Assert.HasCount(1, AsJson(response.AdditionalProperties![CitationKey]).EnumerateArray().ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MetadataOnlyLegacyCitations_SurviveAsSpanlessAttribution(bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Event(citations:
            """{"citationSources":[{"startIndex":0,"endIndex":6,"title":"Legacy"}]}"""));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, streaming)).Responses[^1];
        Assert.AreEqual("", response.Text);
        Assert.IsEmpty(Spans(response));
        Assert.AreEqual("Legacy", Citations(response).Single().Title);
        Assert.IsNotNull(response.AdditionalProperties![CitationKey]);
    }

    [TestMethod]
    [DataRow("explicit")]
    [DataRow("eof")]
    [DataRow("read")]
    public async Task SdkContinuationAndRecovery_RetainAttributionUntilFinalCompletion(string recovery)
    {
        JsonObject first = JsonNode.Parse(Event(Grounding, reason: recovery == "explicit" ? "CONTINUATION" : null,
            parts: [TextPart("  ans")], responseId: "first-response"))!.AsObject();
        first["candidates"]![0]!["continuationToken"] = "Y2hlY2twb2ludA==";
        string second = Event(Grounding, parts: [TextPart("wer  ")], responseId: "second-response");
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(first.ToJsonString()));
        if (recovery == "read")
        {
            body.Fail(new IOException("recoverable read"));
        }
        else
        {
            body.Complete();
        }

        Queue<HttpResponseMessage> replies = new([
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }, EventStream(second)
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        ChatResponse response = captured.Responses[^1];
        Assert.AreEqual("  answer  ", response.Text);
        AssertSearch(response);
        Assert.HasCount(4, Spans(response));
        AssertTerminal(captured, ChatFinishReason.Stop);
        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual("Y2hlY2twb2ludA==", JsonNode.Parse(handler.Requests[1].Body!)!["continuationToken"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task SerializedStreamingUpdates_RestoreFragmentsAnnotationsReasoningAndSignatures()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Event(reason: null, parts: [TextPart("  ans", signature: "c2ln"), TextPart("hidden", true, "dGhvdWdodA==")]),
            Event(reason: null, parts: [TextPart("wer  ")]), Event(Grounding));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        List<ChatResponseUpdate> restored = JsonSerializer.Deserialize<List<ChatResponseUpdate>>(JsonSerializer.Serialize(captured.Updates))!;
        ChatResponse response = restored.ToChatResponseWithRawRepresentation();
        Assert.AreEqual("  answer  ", response.Text);
        Assert.HasCount(4, Spans(response));
        CollectionAssert.AreEqual(new[] { "  ans", "", "hidden", "", "wer  " },
            response.Messages.Single().Contents.Take(5).Select(Text).ToArray());
        CollectionAssert.AreEqual(new[] { "c2ln", "dGhvdWdodA==" }, response.Messages.Single().Contents.OfType<TextReasoningContent>()
            .Where(r => r.ProtectedData is not null).Select(r => r.ProtectedData).ToArray());
        AssertSearch(response);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("bad url")]
    public async Task MissingOrInvalidSourceUris_RetainValidSpanAndNativeSource(string? uri)
    {
        JsonObject web = new() { ["uri"] = uri, ["title"] = "Source" };
        string chunks = new JsonArray(new JsonObject { ["web"] = web }).ToJsonString();
        using ScriptedHttpHandler handler = Handler(true, Event(Support("{\"endIndex\":6,\"text\":\"answer\"}", chunks), parts: [TextPart("answer")]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        (TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span) span = Spans(response).Single();
        Assert.AreEqual("answer", span.Text.Text);
        Assert.IsNull(span.Citation.Url);
        Assert.IsNotNull(span.Citation.AdditionalProperties!["google.grounding_chunk"]);
        WebSearchToolResultContent result = response.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single();
        Assert.IsEmpty(result.Outputs!);
        Assert.AreEqual("Source", ((CitationAnnotation)result.Annotations!.Single()).Title);
    }

    [TestMethod]
    public async Task InvalidChunkReferences_RetainSpanlessSupportAlongsideValidSources()
    {
        using ScriptedHttpHandler handler = Handler(true, Event(Support("{\"endIndex\":6,\"text\":\"answer\"}", indices: "[-1,0,99]"), parts: [TextPart("answer")]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        Assert.HasCount(1, Spans(response));
        Assert.IsTrue(response.Messages.Single().Contents.OfType<TextContent>().Any(t => t.Text == "" && t.Annotations is { Count: > 0 }));
        Assert.AreEqual("answer", response.Text);
    }

    [TestMethod]
    public async Task RetrievalMapsAndImageGrounding_StayNativeWithoutSearchNormalization()
    {
        const string grounding = """
                                 {"groundingChunks":[{"retrievedContext":{"uri":"https://example.com/r","text":"retrieved"}},
                                  {"maps":{"uri":"https://example.com/m","title":"Place"}},{"image":{"imageUri":"https://example.com/i"}}],
                                  "retrievalMetadata":{"googleSearchDynamicRetrievalScore":0.25},"retrievalQueries":["retrieval query"],
                                  "googleMapsWidgetContextToken":"widget","groundingSupports":[{"segment":{"endIndex":6,"text":"answer"},"groundingChunkIndices":[0,1,2]}]}
                                 """;
        using ScriptedHttpHandler handler = Handler(true, Event(grounding, parts: [TextPart("answer")]));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        Assert.AreEqual("answer", response.Text);
        Assert.IsFalse(response.Messages.Single().Contents.Any(c => c is WebSearchToolCallContent or WebSearchToolResultContent));
        Assert.IsEmpty(Citations(response));
        JsonElement native = AsJson(response.AdditionalProperties![GroundingKey])[0];
        Assert.HasCount(3, native.GetProperty("groundingChunks").EnumerateArray().ToArray());
        Assert.AreEqual("retrieval query", native.GetProperty("retrievalQueries")[0].GetString());
        Assert.AreEqual(0.25, native.GetProperty("retrievalMetadata").GetProperty("googleSearchDynamicRetrievalScore").GetDouble());
        Assert.AreEqual("widget", native.GetProperty("googleMapsWidgetContextToken").GetString());
    }

    [TestMethod]
    public async Task SuppliedEmptyEntryPoint_ReplacesEarlierEntryAndNullDoesNotEraseIt()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Event(Grounding, reason: null, parts: [TextPart("  answer  ")]),
            Event("{\"searchEntryPoint\":{}}", reason: null), Event("{\"searchEntryPoint\":null}"));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            List<GroundingMetadata> native = (List<GroundingMetadata>)response.AdditionalProperties![GroundingKey]!;
            WebSearchToolResultContent result = response.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single();
            Assert.AreSame(native[1].SearchEntryPoint, result.AdditionalProperties![EntryKey]);
            Assert.IsNotNull(native[0].SearchEntryPoint!.SdkBlob);
            Assert.IsNull(native[1].SearchEntryPoint!.RenderedContent);
        }
    }

    [TestMethod]
    public async Task LatePartIndex_UsesOrderedNativePartsIncludingEarlierReasoningAndMedia()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Event(reason: null, parts: [TextPart("hidden", true), """{"inlineData":{"data":"eA==","mimeType":"image/png"}}"""]),
            Event(reason: null, parts: [TextPart("answer")]), Event(Support("{\"partIndex\":2,\"endIndex\":6,\"text\":\"answer\"}")));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        Assert.AreEqual("answer", Spans(response).Single().Text.Text);
        Assert.IsInstanceOfType<TextReasoningContent>(response.Messages.Single().Contents[0]);
        Assert.IsInstanceOfType<DataContent>(response.Messages.Single().Contents[1]);
    }

    [TestMethod]
    public async Task LegacyContinuation_UsesAccumulatedAnswerWhenLocalOffsetsCannotResolve()
    {
        string first = Envelope(TextCandidate("first", "CONTINUATION", "Y2hlY2twb2ludA=="));
        string second = Event(citations: """{"citationSources":[{"startIndex":5,"endIndex":11,"title":"Legacy"}]}""",
            parts: [TextPart("second")], responseId: "second-response");
        Queue<HttpResponseMessage> replies = new([EventStream(first), EventStream(second)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatResponse response = (await Capture(client, true)).Responses[^1];
        Assert.AreEqual("firstsecond", response.Text);
        (TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span) span = Spans(response).Single();
        Assert.AreEqual("second", span.Text.Text[span.Span.StartIndex!.Value..span.Span.EndIndex!.Value]);
    }
}