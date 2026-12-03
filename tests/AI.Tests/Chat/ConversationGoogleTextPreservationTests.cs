using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleTextPreservationTests
{
    public static IEnumerable<object[]> CompletionCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool autoInvoke in new[] { false, true })
        foreach (string text in new[]
        {
            "  answer  ", "\tanswer\t", "\n", "    first\r\n      second\r\n",
            " \t\r\n ", "\u00a0\u2003\u202f\u3000"
        })
            yield return [streaming, autoInvoke, text];
    }

    [TestMethod]
    [DynamicData(nameof(CompletionCases))]
    public async Task Completion_CommitsExactOrdinaryReasoningAndSignatures(bool streaming, bool autoInvoke, string expected)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(PartsCandidate("STOP",
        [
            TextPart(expected, signature: "b3JkaW5hcnk="),
            TextPart(expected, thought: true, signature: "dGhvdWdodA=="),
            """{"thought":true,"thoughtSignature":"b25seQ=="}""",
            TextPart("\n")
        ])));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        ChatMessage user = global::Simulacrum.AI.Tests.Chat.Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        await Complete(conversation, user, streaming, updates);

        ChatResponse response = AssertCommitted(conversation, user, expected + "\n", expected);
        AIContent[] contents = response.Messages.Single().Contents.ToArray();
        CollectionAssert.AreEqual(new[] { expected, "", expected, "", "", "\n" }, contents.Select(Text).ToArray());
        CollectionAssert.AreEqual(new[] { "b3JkaW5hcnk=", "dGhvdWdodA==", "b25seQ==" },
            contents.OfType<TextReasoningContent>().Where(content => content.ProtectedData is not null)
                .Select(content => content.ProtectedData).ToArray());
        Assert.AreEqual(expected, ((Part)contents[0].RawRepresentation!).Text);
        Assert.AreEqual(expected, ((Part)contents[2].RawRepresentation!).Text);
        Assert.AreEqual("b3JkaW5hcnk=", Convert.ToBase64String(((Part)contents[0].RawRepresentation!).ThoughtSignature!));
        Assert.AreEqual("dGhvdWdodA==", Convert.ToBase64String(((Part)contents[2].RawRepresentation!).ThoughtSignature!));
        if (streaming)
        {
            CollectionAssert.AreEqual(contents, updates[0].Contents.ToArray());
            AssertTerminal(new([response], updates), ChatFinishReason.Stop);
        }
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Streaming_ExposesExactFragmentsAndCommitsOrderedConcatenation(bool autoInvoke)
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(PartsCandidate(null, [TextPart("hello ", true), TextPart("world\n", true)])),
            Envelope(PartsCandidate(null, [TextPart("\n", true)])),
            Envelope(PartsCandidate(null, [TextPart("hello "), TextPart("world\n")])),
            Envelope(PartsCandidate(null, [TextPart("\n")])),
            Envelope(PartsCandidate("STOP", [TextPart("\t indented\r\n"), TextPart("\u00a0", true)])));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        ChatMessage user = global::Simulacrum.AI.Tests.Chat.Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        List<string?[]> delivered = [];
        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(user))
        {
            updates.Add(update);
            delivered.Add(update.Contents.Select(Text).ToArray());
        }

        ChatResponse response = AssertCommitted(conversation, user, "hello world\n\n\t indented\r\n", "hello world\n\n\u00a0");
        CollectionAssert.AreEqual(new[] { 2, 1, 2, 1, 2, 1 }, updates.Select(update => update.Contents.Count).ToArray());
        CollectionAssert.AreEqual(new[] { "hello ", "world\n", "\n", "hello ", "world\n", "\n", "\t indented\r\n", "\u00a0" },
            delivered.Take(5).SelectMany(parts => parts).ToArray());
        for (int i = 0; i < 5; i++)
        {
            CollectionAssert.AreEqual(delivered[i], updates[i].Contents.Select(Text).ToArray());
            CollectionAssert.AreEqual(delivered[i], updates[i].Contents.Select(content => ((Part)content.RawRepresentation!).Text).ToArray());
        }
        CollectionAssert.AreEqual(updates.Take(5).SelectMany(update => update.Contents).OfType<TextReasoningContent>().ToArray(),
            response.Messages.Single().Contents.OfType<TextReasoningContent>().ToArray());
        AssertTerminal(new([response], updates), ChatFinishReason.Stop);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Citation_CommitsUnchangedTextAndSpanInMessagesAndLastTurnResponses(bool streaming, bool autoInvoke)
    {
        const string padded = "  answer  ";
        const string reasoning = "\t thought\r\n ";
        const string citation = """
            [{"startIndex":2,"endIndex":8,"title":"Source","uri":"https://example.com/source"}]
            """;
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(PartsCandidate("STOP",
            [TextPart(padded), TextPart(reasoning, true)], citation)));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        ChatMessage user = global::Simulacrum.AI.Tests.Chat.Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        await Complete(conversation, user, streaming, updates);

        ChatResponse response = AssertCommitted(conversation, user, padded, reasoning);
        TextContent text = conversation.Messages[1].Contents.OfType<TextContent>().Single();
        Assert.AreEqual(padded, text.Text);
        Assert.AreEqual(padded, ((Part)text.RawRepresentation!).Text);
        CitationAnnotation annotation = (CitationAnnotation)text.Annotations!.Single();
        Assert.AreEqual("Source", annotation.Title);
        Assert.AreEqual(new Uri("https://example.com/source"), annotation.Url);
        TextSpanAnnotatedRegion span = (TextSpanAnnotatedRegion)annotation.AnnotatedRegions!.Single();
        Assert.AreEqual(2, span.StartIndex);
        Assert.AreEqual(8, span.EndIndex);
        Assert.AreEqual("answer", text.Text[span.StartIndex.GetValueOrDefault()..span.EndIndex.GetValueOrDefault()]);
        Assert.AreSame(annotation, response.Messages.Single().Contents.OfType<TextContent>().Single().Annotations!.Single());
        if (streaming)
        {
            Assert.AreEqual(padded, updates[0].Contents.OfType<TextContent>().Single().Text);
            Assert.AreEqual(reasoning, updates[0].Contents.OfType<TextReasoningContent>().Single().Text);
            Assert.IsNull(updates[0].Contents.OfType<TextContent>().Single().Annotations);
            Assert.AreSame(annotation, updates.SelectMany(update => update.Contents).OfType<TextContent>()
                .Single(content => content.Annotations is { Count: > 0 }).Annotations!.Single());
            AssertTerminal(new([response], updates), ChatFinishReason.Stop);
        }
        Assert.HasCount(1, handler.Requests);
    }

    private static async Task Complete(Conversation conversation, ChatMessage user, bool streaming, List<ChatResponseUpdate> updates)
    {
        if (streaming)
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(user)) updates.Add(update);
        else
        {
            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(user);
            Assert.AreSame(responses, conversation.LastTurnResponses);
        }
    }

    private static ChatResponse AssertCommitted(Conversation conversation, ChatMessage user, string ordinary, string reasoning)
    {
        Assert.HasCount(1, conversation.LastTurnResponses);
        Assert.HasCount(2, conversation.Messages);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.HasCount(1, response.Messages);
        Assert.AreSame(user, conversation.Messages[0]);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
        Assert.AreEqual(ordinary, response.Text);
        Assert.AreEqual(ordinary, conversation.Messages[1].Text);
        Assert.AreEqual(reasoning, string.Concat(conversation.Messages[1].Contents.OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        return response;
    }

    private static string? Text(AIContent content) => content switch
    {
        TextContent text => text.Text,
        TextReasoningContent reasoning => reasoning.Text,
        _ => null
    };
}
