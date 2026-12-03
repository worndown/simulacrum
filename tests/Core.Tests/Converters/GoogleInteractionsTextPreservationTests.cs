using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
public sealed class GoogleInteractionsTextPreservationTests
{
    private const string PaddedAnswer = "  answer  ";

    private const string Citation = """
                                    [{"startIndex":2,"endIndex":8,"title":"Source","uri":"https://example.com/source"}]
                                    """;

    public static IEnumerable<object[]> TextCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool reasoning in new[] { false, true })
        foreach (string text in new[]
                 {
                     "hello", "  answer", "answer  ", "\tanswer\t", "\n", "\r\nanswer\r\n",
                     "    first\n      second\n", "    first\r\n      second\r\n",
                     "\u00a0\u2003answer\u202f\u3000", " \t\r\n ", "\u00a0\u2003\u202f\u3000", "   ", "  東京 🧪 e\u0301  "
                 })
        {
            yield return [streaming, reasoning, text];
        }
    }

    [TestMethod]
    [DynamicData(nameof(TextCases))]
    public async Task NonemptyText_PreservesEveryCharacter(bool streaming, bool reasoning, string expected)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(PartsCandidate("STOP", [TextPart(expected, reasoning)])));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        AIContent emitted = streaming ? captured.Updates[0].Contents.Single() : captured.Responses[0].Messages.Single().Contents.Single();

        Assert.AreEqual(expected, Text(emitted));
        Assert.AreEqual(reasoning ? typeof(TextReasoningContent) : typeof(TextContent), emitted.GetType());
        Part native = (Part)emitted.RawRepresentation!;
        Assert.AreEqual(expected, native.Text);
        Assert.AreEqual(reasoning, native.Thought is true);
        Assert.IsNull(native.ThoughtSignature);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertText(response, reasoning ? "" : expected, reasoning ? expected : "");
            AIContent content = response.Messages.Single().Contents.Single();
            Assert.AreSame(native, content.RawRepresentation);
            Assert.IsNull(content.Annotations);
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
    public async Task StreamChunkBoundaries_PreserveSpacesAndTrailingNewline(bool reasoning)
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(PartsCandidate(null, [TextPart("hello ", reasoning)])),
            Envelope(PartsCandidate("STOP", [TextPart("world\n", reasoning)])));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);

        CollectionAssert.AreEqual(new[] { "hello ", "world\n" },
            captured.Updates.SkipLast(1).SelectMany(update => update.Contents).Select(Text).ToArray());
        foreach (ChatResponse response in captured.Responses)
        {
            AssertText(response, reasoning ? "" : "hello world\n", reasoning ? "hello world\n" : "");
        }

        AssertTerminal(captured, ChatFinishReason.Stop);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StreamMultiplePartsAndWhitespaceEvents_PreserveOrderWithoutMutatingUpdates(bool reasoning)
    {
        string[][] fragments = [["hello ", "world\n"], ["\n"], [" \t", "\u00a0\u2003"], ["    last\r\n"]];
        string[] events = fragments.Select((parts, index) => Envelope(PartsCandidate(
            index == fragments.Length - 1 ? "STOP" : null, parts.Select(text => TextPart(text, reasoning)).ToArray()))).ToArray();
        using ScriptedHttpHandler handler = Handler(true, events);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]))
        {
            updates.Add(update);
        }

        IList<AIContent>[] lists = updates.Select(update => update.Contents).ToArray();
        AIContent[][] items = updates.Select(update => update.Contents.ToArray()).ToArray();
        object?[][] natives = items.Select(contents => contents.Select(content => content.RawRepresentation).ToArray()).ToArray();
        string[] expectedFragments = fragments.SelectMany(parts => parts).ToArray();

        Assert.HasCount(fragments.Length + 1, updates);
        CollectionAssert.AreEqual(new[] { 2, 1, 2, 1 }, updates.SkipLast(1).Select(update => update.Contents.Count).ToArray());
        foreach (bool preserveRaw in new[] { false, true })
        {
            ChatResponse response = preserveRaw ? updates.ToChatResponseWithRawRepresentation() : updates.ToChatResponse();
            string expected = string.Concat(expectedFragments);
            AssertText(response, reasoning ? "" : expected, reasoning ? expected : "");
            if (reasoning && preserveRaw)
            {
                CollectionAssert.AreEqual(items.SelectMany(contents => contents).OfType<TextReasoningContent>().ToArray(),
                    response.Messages.Single().Contents.OfType<TextReasoningContent>().ToArray());
            }

            for (int i = 0; i < updates.Count; i++)
            {
                Assert.AreSame(lists[i], updates[i].Contents);
                CollectionAssert.AreEqual(items[i], updates[i].Contents.ToArray());
                CollectionAssert.AreEqual(natives[i], updates[i].Contents.Select(content => content.RawRepresentation).ToArray());
            }

            AIContent[] emitted = updates.SkipLast(1).SelectMany(update => update.Contents).ToArray();
            CollectionAssert.AreEqual(expectedFragments, emitted.Select(Text).ToArray());
            CollectionAssert.AreEqual(expectedFragments, emitted.Select(content => ((Part)content.RawRepresentation!).Text).ToArray());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MixedSignedParts_PreserveNativeTextOrderAndSignatureOnlyEntries(bool streaming)
    {
        const string ordinary = "  visible\t\n";
        const string reasoning = "\t  thought\r\n";
        const string tail = "\u00a0tail  ";
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(PartsCandidate("STOP",
        [
            TextPart(ordinary, signature: "b3JkaW5hcnk="),
            TextPart(reasoning, thought: true, signature: "dGhvdWdodA=="),
            """{"thought":true,"thoughtSignature":"b25seQ=="}""",
            TextPart(tail)
        ])));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        AIContent[] emitted = (streaming ? captured.Updates[0].Contents : captured.Responses[0].Messages.Single().Contents).ToArray();

        CollectionAssert.AreEqual(new[]
        {
            typeof(TextContent), typeof(TextReasoningContent), typeof(TextReasoningContent),
            typeof(TextReasoningContent), typeof(TextReasoningContent), typeof(TextContent)
        }, emitted.Select(content => content.GetType()).ToArray());
        CollectionAssert.AreEqual(new[] { ordinary, "", reasoning, "", "", tail }, emitted.Select(Text).ToArray());
        AssertNativeSignature(emitted[0], ordinary, "b3JkaW5hcnk=");
        AssertNativeSignature(emitted[2], reasoning, "dGhvdWdodA==");
        Assert.AreEqual(tail, ((Part)emitted[5].RawRepresentation!).Text);
        foreach (int index in new[] { 1, 3, 4 })
        {
            Assert.IsNull(emitted[index].RawRepresentation);
        }

        foreach (ChatResponse response in captured.Responses)
        {
            AssertText(response, ordinary + tail, reasoning);
            CollectionAssert.AreEqual(new[] { "b3JkaW5hcnk=", "dGhvdWdodA==", "b25seQ==" },
                response.Messages.Single().Contents.OfType<TextReasoningContent>()
                    .Where(content => content.ProtectedData is not null).Select(content => content.ProtectedData).ToArray());
        }

        if (streaming)
        {
            CollectionAssert.AreEqual(emitted, captured.Responses[1].Messages.Single().Contents.ToArray());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NullEmptyOrMissingText_IsOmittedWhileSignaturesRemain(bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(PartsCandidate("STOP",
        [
            TextPart(null), TextPart(""), "{}", TextPart(null, true), TextPart("", true), """{"thought":true}""",
            TextPart(null, true, "bnVsbA=="), TextPart("", true, "ZW1wdHk=")
        ])));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);

        foreach (ChatResponse response in captured.Responses)
        {
            AssertText(response, "", "");
            AIContent[] contents = response.Messages.Single().Contents.ToArray();
            Assert.HasCount(2, contents);
            Assert.IsTrue(contents.All(content => content is TextReasoningContent { Text: "", RawRepresentation: null }));
            CollectionAssert.AreEqual(new[] { "bnVsbA==", "ZW1wdHk=" },
                contents.Cast<TextReasoningContent>().Select(content => content.ProtectedData).ToArray());
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CitationSpan_PreservesPaddedTextIndicesAndMetadataThroughAggregation(bool streaming)
    {
        string cited = Envelope(PartsCandidate(streaming ? null : "STOP", [TextPart(PaddedAnswer)], Citation));
        using ScriptedHttpHandler handler = streaming
            ? Handler(true, cited, Envelope(TextCandidate(" \n", "STOP")), Envelope(usage: Usage()))
            : Handler(false, cited);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        ChatResponse? nonStreamingResponse = null;
        if (streaming)
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]))
            {
                updates.Add(update);
            }
        }
        else
        {
            nonStreamingResponse = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")]);
        }

        TextContent emitted = streaming ? (TextContent)updates[0].Contents.Single() : (TextContent)nonStreamingResponse!.Messages.Single().Contents.Single();
        TextContent attributed = streaming
            ? updates.SelectMany(update => update.Contents).OfType<TextContent>().Single(content => content.Annotations is { Count: > 0 })
            : emitted;
        IList<AIAnnotation> annotations = attributed.Annotations!;
        CitationAnnotation annotation = (CitationAnnotation)annotations.Single();
        Part native = (Part)emitted.RawRepresentation!;

        Assert.AreEqual(PaddedAnswer, emitted.Text);
        Assert.AreEqual(PaddedAnswer, native.Text);
        ChatResponse[] responses = streaming ? [updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation()] : [nonStreamingResponse!];
        foreach (ChatResponse response in responses)
        {
            AssertText(response, PaddedAnswer + (streaming ? " \n" : ""), "");
            TextContent annotated = response.Messages.Single().Contents.OfType<TextContent>().Single(content => content.Annotations is { Count: > 0 });
            Assert.AreSame(annotation, annotated.Annotations!.Single());
            Assert.AreEqual("Source", annotation.Title);
            Assert.AreEqual(new Uri("https://example.com/source"), annotation.Url);
            TextSpanAnnotatedRegion span = (TextSpanAnnotatedRegion)annotation.AnnotatedRegions!.Single();
            Assert.AreEqual(2, span.StartIndex);
            Assert.AreEqual(8, span.EndIndex);
            if (!streaming || response == responses[^1])
            {
                Assert.AreEqual("answer", annotated.Text[span.StartIndex.GetValueOrDefault()..span.EndIndex.GetValueOrDefault()]);
            }
        }

        Assert.AreSame(annotations, attributed.Annotations);
        Assert.AreSame(annotation, attributed.Annotations!.Single());
        if (streaming)
        {
            Assert.IsNull(emitted.Annotations);
        }

        Assert.AreSame(native, emitted.RawRepresentation);
        Assert.AreEqual(PaddedAnswer, emitted.Text);
        Assert.AreEqual(PaddedAnswer, native.Text);
        if (streaming)
        {
            AssertTerminal(new CapturedResponses(responses, updates), ChatFinishReason.Stop);
        }
    }

    private static string? Text(AIContent content) => content switch
    {
        TextContent text => text.Text,
        TextReasoningContent reasoning => reasoning.Text,
        _ => null
    };

    private static void AssertText(ChatResponse response, string ordinary, string reasoning)
    {
        Assert.HasCount(1, response.Messages);
        ChatMessage message = response.Messages.Single();
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        Assert.AreEqual(ordinary, response.Text);
        Assert.AreEqual(ordinary, message.Text);
        Assert.AreEqual(reasoning, string.Concat(message.Contents.OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
    }

    private static void AssertNativeSignature(AIContent content, string text, string signature)
    {
        Part native = (Part)content.RawRepresentation!;
        Assert.AreEqual(text, native.Text);
        Assert.AreEqual(signature, Convert.ToBase64String(native.ThoughtSignature!));
    }
}