using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
public sealed class OpenAICompletionsTextNormalizationTests
{
    private const string PaddedAnswer = "  answer  ";

    private const string AnswerCitation = """
                                          [{"type":"url_citation","url_citation":{"start_index":2,"end_index":8,"title":"Source","url":"https://example.com/source"}}]
                                          """;

    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "question")];

    public static IEnumerable<object[]> MultipleTextParts()
    {
        yield return [new[] { "  first ", " second  ", "\n    third\r\n" }];
        yield return [new[] { "", " \t ", "", "\u00a0" }];
        yield return [new[] { "  🧪", " e", "\u0301  " }];
    }

    public static IEnumerable<object[]> FragmentedText()
    {
        yield return [new[] { "  ", "ans", "wer", "  " }];
        yield return [new[] { " ", "\t", "\r\n", " " }];
        yield return [new[] { "\n    first", "\n", "      second\r", "\n" }];
        yield return [new[] { "\u00a0", "answer", "\u2003\u3000" }];
        yield return [new[] { "  東京 ", "🧪", "🙂  " }];
        yield return [new[] { "  e", "\u0301", " and a", "\u0308  " }];
    }

    [TestMethod]
    public async Task ReportedReproduction_PreservesPaddedTextCitationSpanAndNativeIdentity()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion(PaddedAnswer, annotations: AnswerCitation));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        TextContent text = message.Contents.OfType<TextContent>().Single();
        Assert.AreEqual(PaddedAnswer, text.Text);
        Assert.AreEqual(PaddedAnswer, message.Text);
        Assert.AreEqual(PaddedAnswer, response.Text);
        Assert.AreEqual(10, text.Text.Length);
        ChatCompletion native = (ChatCompletion)message.RawRepresentation!;
        Assert.AreSame(native.Content.Single(), text.RawRepresentation);
        CitationAnnotation citation = (CitationAnnotation)text.Annotations!.Single();
        Assert.AreEqual("Source", citation.Title);
        Assert.AreEqual(new Uri("https://example.com/source"), citation.Url);
        TextSpanAnnotatedRegion region = (TextSpanAnnotatedRegion)citation.AnnotatedRegions!.Single();
        Assert.AreEqual(2, region.StartIndex);
        Assert.AreEqual(8, region.EndIndex);
        Assert.IsTrue(region.StartIndex >= 0 && region.EndIndex <= text.Text.Length);
        Assert.AreEqual("answer", text.Text[region.StartIndex.Value..region.EndIndex.Value]);
#pragma warning disable OPENAI001
        Assert.AreSame(native.Annotations.Single(), citation.RawRepresentation);
#pragma warning restore OPENAI001
    }

    [TestMethod]
    [DataRow("  answer")]
    [DataRow("answer  ")]
    [DataRow("   ")]
    [DataRow("")]
    [DataRow("\tanswer\t")]
    [DataRow("\t \r\n ")]
    [DataRow("\nanswer\n")]
    [DataRow("\r\nanswer\r\n")]
    [DataRow("    first\n      second\n")]
    [DataRow("    first\r\n      second\r\n")]
    [DataRow("\u00a0\u2003answer\u202f\u3000")]
    [DataRow("\u00a0\u2003\u202f\u3000")]
    [DataRow("  東京 🧪🙂  ")]
    [DataRow("  e\u0301 and a\u0308  ")]
    public async Task OrdinaryText_PreservesEveryCharacter(string expected)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion(expected));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        AssertText(response, expected);
        ChatMessage message = response.Messages.Single();
        TextContent text = message.Contents.OfType<TextContent>().Single();
        ChatMessageContentPart native = ((ChatCompletion)message.RawRepresentation!).Content.Single();
        Assert.AreSame(native, text.RawRepresentation);
        Assert.AreEqual(expected, native.Text);
        Assert.IsNull(text.Annotations);
    }

    [TestMethod]
    [DynamicData(nameof(MultipleTextParts))]
    public async Task MultipleParts_PreserveWhitespaceOrderAndConcatenation(string[] expected)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(CompletionWithContent(expected));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        TextContent[] texts = message.Contents.OfType<TextContent>().ToArray();
        ChatCompletion native = (ChatCompletion)message.RawRepresentation!;
        CollectionAssert.AreEqual(expected, texts.Select(text => text.Text).ToArray());
        Assert.HasCount(expected.Length, native.Content);
        for (int index = 0; index < texts.Length; index++)
        {
            Assert.AreSame(native.Content[index], texts[index].RawRepresentation);
            Assert.IsNull(texts[index].Annotations);
        }

        Assert.AreEqual(string.Concat(expected), message.Text);
        Assert.AreEqual(message.Text, response.Text);
    }

    [TestMethod]
    public async Task NullContentWithoutAnnotations_RemainsEmpty()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(CompletionWithContent(null));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        Assert.IsEmpty(message.Contents);
        Assert.IsEmpty(((ChatCompletion)message.RawRepresentation!).Content);
        Assert.AreEqual("", message.Text);
        Assert.AreEqual("", response.Text);
        AssertMetadata(response, "stop");
        AssertUsage(response.Usage);
    }

    [TestMethod]
    public async Task MultipleCitations_PreserveCoordinatesMetadataOrderAndNativeIdentity()
    {
        const string annotations = """
                                   [{"type":"url_citation","url_citation":{"start_index":2,"end_index":8,"title":"Answer","url":"https://example.com/answer"}},
                                    {"type":"url_citation","url_citation":{"start_index":8,"end_index":10,"title":"Trailing spaces","url":"https://example.com/trailing"}},
                                    {"type":"url_citation","url_citation":{"start_index":0,"end_index":2,"title":"Leading spaces","url":"https://example.com/leading"}}]
                                   """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion(PaddedAnswer, annotations: annotations));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        AssertText(response, PaddedAnswer);
        ChatMessage message = response.Messages.Single();
        ChatCompletion native = (ChatCompletion)message.RawRepresentation!;
        TextContent text = message.Contents.OfType<TextContent>().Single();
        CitationAnnotation[] citations = text.Annotations!.Cast<CitationAnnotation>().ToArray();
        Assert.HasCount(3, citations);
        int[] starts = [2, 8, 0];
        int[] ends = [8, 10, 2];
        string[] titles = ["Answer", "Trailing spaces", "Leading spaces"];
        string[] paths = ["answer", "trailing", "leading"];
        string[] selections = ["answer", "  ", "  "];
        for (int index = 0; index < citations.Length; index++)
        {
            AssertCitation(citations[index], text.Text, starts[index], ends[index], titles[index],
                new Uri($"https://example.com/{paths[index]}"), selections[index]);
#pragma warning disable OPENAI001
            Assert.AreSame(native.Annotations[index], citations[index].RawRepresentation);
#pragma warning restore OPENAI001
        }
    }

    [TestMethod]
    public async Task MultipartCitations_KeepExistingAttachmentToLastTextPart()
    {
        JsonNode envelope = JsonNode.Parse(CompletionWithContent(["  first  ", PaddedAnswer]))!;
        envelope["choices"]![0]!["message"]!["annotations"] = JsonNode.Parse(AnswerCitation);
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(envelope.ToJsonString());
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        TextContent[] texts = message.Contents.OfType<TextContent>().ToArray();
        CollectionAssert.AreEqual(new[] { "  first  ", PaddedAnswer }, texts.Select(text => text.Text).ToArray());
        Assert.AreEqual("  first    answer  ", response.Text);
        Assert.AreEqual(response.Text, message.Text);
        Assert.IsNull(texts[0].Annotations);
        CitationAnnotation citation = (CitationAnnotation)texts[1].Annotations!.Single();
        AssertCitation(citation, texts[1].Text, 2, 8, "Source", new Uri("https://example.com/source"), "answer");
        ChatCompletion native = (ChatCompletion)message.RawRepresentation!;
        for (int index = 0; index < texts.Length; index++)
        {
            Assert.AreSame(native.Content[index], texts[index].RawRepresentation);
        }
#pragma warning disable OPENAI001
        Assert.AreSame(native.Annotations.Single(), citation.RawRepresentation);
#pragma warning restore OPENAI001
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
    public async Task CitedText_PreservesTextAndMetadataAcrossFinishReasons(string reason, bool withUsage)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion(PaddedAnswer, finishReason: reason,
            includeUsage: withUsage, annotations: AnswerCitation));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        AssertText(response, PaddedAnswer);
        TextContent text = response.Messages.Single().Contents.OfType<TextContent>().Single();
        CitationAnnotation citation = (CitationAnnotation)text.Annotations!.Single();
        AssertCitation(citation, text.Text, 2, 8, "Source", new Uri("https://example.com/source"), "answer");
        ChatCompletion native = (ChatCompletion)response.Messages.Single().RawRepresentation!;
        Assert.AreSame(native.Content.Single(), text.RawRepresentation);
#pragma warning disable OPENAI001
        Assert.AreSame(native.Annotations.Single(), citation.RawRepresentation);
#pragma warning restore OPENAI001
        AssertMetadata(response, reason);
        if (withUsage)
        {
            AssertUsage(response.Usage);
        }
        else
        {
            Assert.IsNull(response.Usage);
        }
    }

    [TestMethod]
    [DynamicData(nameof(FragmentedText))]
    public async Task FragmentedStreaming_MatchesNonStreamingTextThroughBothAggregators(string[] fragments)
    {
        string expected = string.Concat(fragments);
        string sse = Sse([.. fragments.Select(fragment => Chunk(text: fragment)), Chunk(finishReason: "stop"), UsageChunk()]) + Done;
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion(expected, annotations: expected == PaddedAnswer ? AnswerCitation : null)),
            SseResponse(sse)
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse nonStreaming = await client.GetResponseAsync(Messages);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        AssertText(nonStreaming, expected);
        CollectionAssert.AreEqual(fragments, updates.SelectMany(update => update.Contents).OfType<TextContent>()
            .Select(text => text.Text).ToArray());
        foreach (ChatResponse streaming in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            AssertText(streaming, expected);
            Assert.AreEqual(nonStreaming.Text, streaming.Text);
            Assert.AreEqual(nonStreaming.FinishReason, streaming.FinishReason);
            Assert.AreEqual(nonStreaming.ResponseId, streaming.ResponseId);
            Assert.AreEqual(nonStreaming.ModelId, streaming.ModelId);
            Assert.AreEqual(nonStreaming.CreatedAt, streaming.CreatedAt);
            Assert.AreEqual(ChatRole.Assistant, streaming.Messages.Single().Role);
            AssertUsage(streaming.Usage);
        }

        Assert.IsEmpty(replies);
    }

    private static string CompletionWithContent(string[]? parts)
    {
        JsonNode envelope = JsonNode.Parse(Completion())!;
        envelope["choices"]![0]!["message"]!["content"] = parts is null
            ? null
            : JsonSerializer.SerializeToNode(parts.Select(text => new { type = "text", text }));
        return envelope.ToJsonString();
    }

    private static void AssertText(ChatResponse response, string expected)
    {
        ChatMessage message = response.Messages.Single();
        Assert.AreEqual(expected, message.Contents.OfType<TextContent>().Single().Text);
        Assert.AreEqual(expected, message.Text);
        Assert.AreEqual(expected, response.Text);
    }

    private static void AssertCitation(CitationAnnotation citation, string text, int start, int end,
        string title, Uri url, string selection)
    {
        Assert.AreEqual(title, citation.Title);
        Assert.AreEqual(url, citation.Url);
        TextSpanAnnotatedRegion region = (TextSpanAnnotatedRegion)citation.AnnotatedRegions!.Single();
        Assert.AreEqual(start, region.StartIndex);
        Assert.AreEqual(end, region.EndIndex);
        Assert.IsTrue(region.StartIndex >= 0 && region.EndIndex <= text.Length);
        Assert.AreEqual(selection, text[region.StartIndex.Value..region.EndIndex.Value]);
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
}