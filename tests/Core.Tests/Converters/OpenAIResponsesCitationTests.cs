using System.ClientModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesCitationTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesCitationTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "question")];

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReturnedCitations_PreserveNativePartsAnnotationsAndUsableMetadata(bool streaming)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(CitationStream())
            : ScriptedHttpHandler.JsonResponse(CitationEnvelope())));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        ChatResponse response;
        if (streaming)
        {
            await Collect(client.GetStreamingResponseAsync(Messages), updates);
            response = updates.ToChatResponseWithRawRepresentation();
        }
        else
        {
            response = await client.GetResponseAsync(Messages);
        }

        TextContent[] texts = response.Messages.Single().Contents.OfType<TextContent>().ToArray();
        CollectionAssert.AreEqual(new[] { CitedText, FileText, "", " \t\r\n ", "Plain.  ", "Second source.  " }, texts.Select(text => text.Text).ToArray());
        Assert.AreEqual(7, response.Messages.Single().Contents.Count);
        Assert.IsInstanceOfType<ErrorContent>(response.Messages.Single().Contents[1]);
        for (int i = 0; i < texts.Length; i++)
        {
            ResponseContentPart native = (ResponseContentPart)texts[i].RawRepresentation!;
            Assert.AreEqual(texts[i].Text, native.Text);
            Assert.HasCount(native.OutputTextAnnotations.Count, texts[i].Annotations!);
            for (int j = 0; j < native.OutputTextAnnotations.Count; j++)
            {
                Assert.AreSame(native.OutputTextAnnotations[j], texts[i].Annotations![j].RawRepresentation);
            }

            if (streaming)
            {
                TextContent carrier = updates.SelectMany(update => update.Contents).OfType<TextContent>()
                    .Single(text => ReferenceEquals(text.RawRepresentation, native));
                Assert.AreSame(carrier.RawRepresentation, texts[i].RawRepresentation);
                Assert.AreSame(carrier.Annotations, texts[i].Annotations);
                Assert.AreEqual(texts[i].Text, carrier.AdditionalProperties![CompletedTextKey]);
            }
            else
            {
                ClientResult<ResponseResult> raw = (ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!;
                Assert.AreSame(((MessageResponseItem)raw.Value.OutputItems[i == 5 ? 1 : 0]).Content[i == 5 ? 0 : i == 0 ? 0 : i + 1], native);
            }
        }

        CitationAnnotation url = (CitationAnnotation)texts[0].Annotations![0];
        Assert.AreEqual(new Uri("https://example.com/source"), url.Url);
        Assert.AreEqual("Source", url.Title);
        TextSpanAnnotatedRegion span = (TextSpanAnnotatedRegion)url.AnnotatedRegions!.Single();
        Assert.AreEqual(0, span.StartIndex);
        Assert.AreEqual(7, span.EndIndex);
        CitationAnnotation file = (CitationAnnotation)texts[0].Annotations![1];
        Assert.AreEqual("file1", file.FileId);
        Assert.AreEqual("資料 🧪.pdf", file.Title);
        Assert.AreEqual(4, file.AdditionalProperties![AnnotationIndexKey]);
        Assert.AreEqual("file_citation", file.AdditionalProperties[CitationTypeKey]);
        CitationAnnotation path = (CitationAnnotation)texts[0].Annotations![2];
        Assert.AreEqual("file2", path.FileId);
        Assert.AreEqual(9, path.AdditionalProperties![AnnotationIndexKey]);
        Assert.AreEqual("file_path", path.AdditionalProperties[CitationTypeKey]);
        Assert.IsInstanceOfType<FilePathMessageAnnotation>(path.RawRepresentation);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
    }

    [TestMethod]
    [DataRow(false, false, 0)]
    [DataRow(false, true, 0)]
    [DataRow(true, false, 0)]
    [DataRow(true, true, 0)]
    [DataRow(false, false, 1)]
    [DataRow(false, true, 1)]
    [DataRow(true, false, 1)]
    [DataRow(true, true, 1)]
    [DataRow(false, false, 2)]
    [DataRow(false, true, 2)]
    [DataRow(true, false, 2)]
    [DataRow(true, true, 2)]
    public async Task ReturnedHistory_ReplaysExactCitationMetadataAcrossBothPaths(bool streaming, bool followUpStreaming, int discardedNativeLayers)
    {
        Queue<HttpResponseMessage> replies = new([
            streaming ? SseResponse(CitationStream()) : ScriptedHttpHandler.JsonResponse(CitationEnvelope()),
            followUpStreaming ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("ok")}]"))
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        ChatResponse response;
        if (streaming)
        {
            await Collect(client.GetStreamingResponseAsync(Messages), updates);
            response = updates.ToChatResponseWithRawRepresentation();
        }
        else
        {
            response = await client.GetResponseAsync(Messages);
        }

        if (discardedNativeLayers > 0)
        {
            foreach (TextContent text in response.Messages.SelectMany(message => message.Contents).OfType<TextContent>())
            {
                text.RawRepresentation = null;
                if (discardedNativeLayers > 1)
                {
                    foreach (AIAnnotation annotation in text.Annotations ?? [])
                    {
                        annotation.RawRepresentation = null;
                    }
                }
            }
        }

        ChatMessage[] history = [.. Messages, .. response.Messages, new(ChatRole.User, "follow up")];

        if (followUpStreaming)
        {
            await Collect(client.GetStreamingResponseAsync(history), []);
        }
        else
        {
            await client.GetResponseAsync(history);
        }

        Assert.HasCount(2, handler.Requests);
        AssertCitationReplay(handler.Requests[1].Body!, includeEmpty: discardedNativeLayers == 0);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    public async Task NativeReplay_IsAuthoritativeBeforeNativeAnnotationAndGenericFallback()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(CitationEnvelope(), Envelope(), Envelope());
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        ChatResponse response = await client.GetResponseAsync(Messages);
        TextContent text = response.Messages.Single().Contents.OfType<TextContent>().First();
        ResponseContentPart native = (ResponseContentPart)text.RawRepresentation!;
        text.Text = "edited text";
        AIAnnotation[] annotations = text.Annotations!.ToArray();
        text.Annotations = [];
        await client.GetResponseAsync(response.Messages);
        JsonElement first = ReplayTextParts(handler.Requests[1].Body!).First();
        Assert.AreEqual(CitedText, first.GetProperty("text").GetString());
        Assert.HasCount(4, first.GetProperty("annotations").EnumerateArray().ToArray());
        Assert.AreSame(native, text.RawRepresentation);
        text.RawRepresentation = null;
        text.Annotations = annotations;
        foreach (CitationAnnotation annotation in annotations)
        {
            annotation.Title = null;
            annotation.Url = null;
            annotation.FileId = null;
            annotation.AnnotatedRegions = null;
            annotation.AdditionalProperties = null;
        }

        await client.GetResponseAsync(response.Messages);
        JsonElement second = ReplayTextParts(handler.Requests[2].Body!).First();
        Assert.AreEqual("edited text", second.GetProperty("text").GetString());
        Assert.IsTrue(JsonElement.DeepEquals(first.GetProperty("annotations"), second.GetProperty("annotations")));
    }

    [TestMethod]
    [DataRow("valid", 2)]
    [DataRow("missing_title", 0)]
    [DataRow("missing_regions", 0)]
    [DataRow("missing_start", 0)]
    [DataRow("missing_end", 0)]
    [DataRow("negative_start", 0)]
    [DataRow("reversed", 0)]
    [DataRow("empty_span", 0)]
    [DataRow("out_of_bounds", 0)]
    [DataRow("mixed_spans", 2)]
    [DataRow("file", 1)]
    [DataRow("missing_filename", 0)]
    [DataRow("missing_index", 0)]
    [DataRow("negative_index", 0)]
    [DataRow("wrong_index_type", 0)]
    [DataRow("missing_file_id", 0)]
    [DataRow("file_path", 1)]
    public async Task GenericCitations_UseSuppliedMetadataAndOmitUnusableAnnotations(string scenario, int expectedCount)
    {
        CitationAnnotation citation = new()
        {
            Url = new Uri("https://example.com/source"), Title = "Source",
            AnnotatedRegions = [new TextSpanAnnotatedRegion { StartIndex = 0, EndIndex = 7 }, new TextSpanAnnotatedRegion { StartIndex = 8, EndIndex = 10 }]
        };
        TextSpanAnnotatedRegion first = (TextSpanAnnotatedRegion)citation.AnnotatedRegions[0];
        if (scenario is "file" or "file_path" or "missing_filename" or "missing_index" or "missing_file_id" or "negative_index" or "wrong_index_type")
        {
            citation.Url = null;
            citation.FileId = scenario == "missing_file_id" ? null : "file1";
            citation.Title = scenario == "missing_filename" ? null : "source.pdf";
            citation.AdditionalProperties = new AdditionalPropertiesDictionary { [AnnotationIndexKey] = 4 };
            if (scenario == "missing_index")
            {
                citation.AdditionalProperties.Clear();
            }

            if (scenario == "negative_index")
            {
                citation.AdditionalProperties[AnnotationIndexKey] = -1;
            }

            if (scenario == "wrong_index_type")
            {
                citation.AdditionalProperties[AnnotationIndexKey] = "4";
            }

            if (scenario == "file_path")
            {
                citation.Title = null;
                citation.AdditionalProperties[CitationTypeKey] = "file_path";
            }
        }
        else if (scenario != "valid")
        {
            citation.AnnotatedRegions = [first];
            switch (scenario)
            {
                case "missing_title": citation.Title = null; break;
                case "missing_regions": citation.AnnotatedRegions = null; break;
                case "missing_start": first.StartIndex = null; break;
                case "missing_end": first.EndIndex = null; break;
                case "negative_start": first.StartIndex = -1; break;
                case "reversed": first.StartIndex = 8; break;
                case "empty_span": first.EndIndex = 0; break;
                case "out_of_bounds": first.EndIndex = 999; break;
                case "mixed_spans": citation.AnnotatedRegions = [new TextSpanAnnotatedRegion(), first, new TextSpanAnnotatedRegion { StartIndex = 8, EndIndex = 10 }]; break;
            }
        }

        TextContent text = new(CitedText) { Annotations = [citation] };
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Envelope());
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        await client.GetResponseAsync([new ChatMessage(ChatRole.Assistant, [text])]);

        JsonElement part = ReplayTextParts(handler.Requests.Single().Body!).Single();
        Assert.AreEqual(CitedText, part.GetProperty("text").GetString());
        JsonElement[] actual = part.GetProperty("annotations").EnumerateArray().ToArray();
        Assert.HasCount(expectedCount, actual);
        if (expectedCount == 2)
        {
            CollectionAssert.AreEqual(new[] { 0, 8 }, actual.Select(annotation => annotation.GetProperty("start_index").GetInt32()).ToArray());
            CollectionAssert.AreEqual(new[] { 7, 10 }, actual.Select(annotation => annotation.GetProperty("end_index").GetInt32()).ToArray());
        }
        else if (expectedCount == 1)
        {
            Assert.AreEqual(scenario == "file_path" ? "file_path" : "file_citation", actual[0].GetProperty("type").GetString());
            Assert.AreEqual(4, actual[0].GetProperty("index").GetInt32());
            if (scenario == "file")
            {
                Assert.AreEqual("source.pdf", actual[0].GetProperty("filename").GetString());
            }
        }
    }

    [TestMethod]
    public async Task GenericCitations_OmitInvalidEntriesWhileRetainingUsableAnnotationsInOrder()
    {
        CitationAnnotation url = new()
        {
            Url = new Uri("https://example.com/source"), Title = "Source",
            AnnotatedRegions = [new TextSpanAnnotatedRegion { StartIndex = 0, EndIndex = 7 }]
        };
        CitationAnnotation file = new()
        {
            FileId = "file1", Title = "source.pdf", AdditionalProperties = new AdditionalPropertiesDictionary { [AnnotationIndexKey] = 4 }
        };
        TextContent text = new(CitedText)
        {
            Annotations =
            [
                new CitationAnnotation { FileId = "missing filename" }, url,
                new CitationAnnotation { Url = url.Url, Title = "missing span" }, file, url
            ]
        };
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Envelope());
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        await client.GetResponseAsync([new ChatMessage(ChatRole.Assistant, [text])]);

        JsonElement part = ReplayTextParts(handler.Requests.Single().Body!).Single();
        Assert.AreEqual(CitedText, part.GetProperty("text").GetString());
        CollectionAssert.AreEqual(new[] { "url_citation", "file_citation", "url_citation" },
            part.GetProperty("annotations").EnumerateArray().Select(annotation => annotation.GetProperty("type").GetString()).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Streaming_CompletesEveryNativePartOnceAndPublishesMissingTextOnce(bool deltas)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(CitationStream(deltas))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        TextContent[] all = updates.SelectMany(update => update.Contents).OfType<TextContent>().ToArray();
        TextContent[] carriers = all.Where(text => text.AdditionalProperties?.ContainsKey(CompletedTextKey) == true).ToArray();
        Assert.HasCount(6, carriers);
        CollectionAssert.AreEqual(new[] { 0, 0, 0, 0, 0, 1 }, carriers.Select(text => (int)text.AdditionalProperties![OutputIndexKey]!).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 2, 3, 4, 5, 0 }, carriers.Select(text => (int)text.AdditionalProperties![ContentIndexKey]!).ToArray());
        Assert.IsTrue(all.All(text => text.AdditionalProperties![OutputIndexKey] is int && text.AdditionalProperties[ContentIndexKey] is int));
        Assert.AreEqual(6, carriers.Sum(text => text.Annotations!.Count));
        Assert.AreEqual(string.Concat(Items().SelectMany(item => JsonElement.Parse(item).GetProperty("content").EnumerateArray())
                .Where(part => part.GetProperty("type").GetString() == "output_text").Select(part => part.GetProperty("text").GetString())).Length,
            string.Concat(updates.Select(update => update.Text)).Length);
        if (deltas)
        {
            Assert.AreEqual("", carriers[0].Text);
            Assert.AreEqual("", carriers[1].Text);
            Assert.AreEqual(" \t\r\n ", carriers[3].Text);
        }
        else
        {
            CollectionAssert.AreEqual(carriers.Select(text => (string)text.AdditionalProperties![CompletedTextKey]!).ToArray(), carriers.Select(text => text.Text).ToArray());
        }

        ChatResponse sdk = updates.ToChatResponse();
        Assert.AreEqual(string.Concat(updates.Select(update => update.Text)), sdk.Text);
        Assert.AreEqual(ChatFinishReason.Stop, sdk.FinishReason);
        Assert.AreEqual(12L, sdk.Usage!.TotalTokenCount);
    }

    [TestMethod]
    public async Task Streaming_WithoutItemCompletionRetainsFragmentsAndDoesNotPublishTerminalCitations()
    {
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)), TextDelta("partial "),
            ResponseEvent("response.completed", CitationEnvelope()));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        TextContent fragment = updates.SelectMany(update => update.Contents).OfType<TextContent>().Single();
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.AreSame(fragment, response.Messages.Single().Contents.Single());
        Assert.AreEqual("partial ", response.Text);
        Assert.IsNull(fragment.RawRepresentation);
        Assert.IsNull(fragment.Annotations);
    }

    private static JsonElement[] ReplayTextParts(string body) => JsonElement.Parse(body).GetProperty("input").EnumerateArray()
        .Where(item => item.TryGetProperty("role", out JsonElement role) && role.GetString() == "assistant")
        .SelectMany(item => item.GetProperty("content").EnumerateArray())
        .Where(part => part.GetProperty("type").GetString() == "output_text").ToArray();
}