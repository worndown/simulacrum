using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using OpenAI.Chat;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationCompletionsTextNormalizationTests
{
    private const string PaddedAnswer = "  answer  ";
    private const string AnswerCitation = """
        [{"type":"url_citation","url_citation":{"start_index":2,"end_index":8,"title":"Source","url":"https://example.com/source"}}]
        """;

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    [DataRow("length")]
    [DataRow("content_filter")]
    public async Task NonStreamingCitedText_CommitsExactTextSpansUsageAndTimestamps(string reason)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion(PaddedAnswer,
            finishReason: reason, annotations: AnswerCitation));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        DateTimeOffset createdAt = conversation.CreatedAt;
        time.Advance(TimeSpan.FromMinutes(1));

        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("question"));

        Assert.HasCount(1, responses);
        Assert.AreSame(responses, conversation.LastTurnResponses);
        ChatResponse response = responses.Single();
        AssertCitedResponse(response, reason);
        Assert.HasCount(2, conversation.Messages);
        ChatMessage assistant = response.Messages.Single();
        Assert.AreSame(assistant, conversation.Messages[1]);
        Assert.AreEqual(PaddedAnswer, conversation.Messages[1].Text);
        Assert.AreEqual(PaddedAnswer, conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(createdAt, conversation.CreatedAt);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        ChatCompletion native = (ChatCompletion)assistant.RawRepresentation!;
        TextContent text = assistant.Contents.OfType<TextContent>().Single();
        Assert.AreSame(native.Content.Single(), text.RawRepresentation);
#pragma warning disable OPENAI001
        Assert.AreSame(native.Annotations.Single(), text.Annotations!.Single().RawRepresentation);
#pragma warning restore OPENAI001
        Assert.HasCount(1, handler.Requests);
    }

    public static IEnumerable<object[]> ReplayCases()
    {
        foreach (string reason in new[] { "stop", "tool_calls", "length", "content_filter" })
            foreach (bool deserialized in new[] { false, true })
                foreach (bool streaming in new[] { false, true })
                    yield return [reason, deserialized, streaming];
    }

    [TestMethod]
    [DynamicData(nameof(ReplayCases))]
    public async Task CitedText_SurvivesSerializationHistoryReplayAndCachedContinuations(
        string reason, bool deserialized, bool streaming)
    {
        const string continuedAnswer = " \tcontinued e\u0301 🧪\r\n ";
        const string finalAnswer = "  done  ";
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion(PaddedAnswer, finishReason: reason, annotations: AnswerCitation)),
            streaming ? SseResponse(CompleteStream(continuedAnswer)) : ScriptedHttpHandler.JsonResponse(Completion(continuedAnswer)),
            streaming ? SseResponse(CompleteStream(finalAnswer)) : ScriptedHttpHandler.JsonResponse(Completion(finalAnswer))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        time.Advance(TimeSpan.FromMinutes(1));
        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("question"));
        ChatResponse response = responses.Single();
        AssertCitedResponse(response, reason);

        ChatResponse restored = JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response))!;

        AssertCitedResponse(restored, reason);
        Assert.IsNull(restored.Messages.Single().RawRepresentation);
        TextContent restoredText = restored.Messages.Single().Contents.OfType<TextContent>().Single();
        Assert.IsNull(restoredText.RawRepresentation);
        Assert.IsNull(restoredText.Annotations!.Single().RawRepresentation);
        if (deserialized)
        {
            ChatMessage[] restoredHistory = JsonSerializer.Deserialize<ChatMessage[]>(JsonSerializer.Serialize(conversation.Messages))!;
            AssertCitedMessage(restoredHistory[1]);
            conversation = new(conversation.Id, conversation.Name, conversation.Path, conversation.CreatedAt, conversation.UpdatedAt,
                conversation.IsFavorite, conversation.IsArchived, restoredHistory, client, time);
        }
        DateTimeOffset createdAt = conversation.CreatedAt;
        ChatMessage retainedAssistant = conversation.Messages[1];
        TextContent retainedText = retainedAssistant.Contents.OfType<TextContent>().Single();
        CitationAnnotation retainedCitation = (CitationAnnotation)retainedText.Annotations!.Single();
        object? nativePart = retainedText.RawRepresentation;
        object? nativeAnnotation = retainedCitation.RawRepresentation;

        time.Advance(TimeSpan.FromMinutes(1));
        await Continue(conversation, streaming, "continue");

        Assert.HasCount(4, conversation.Messages);
        Assert.AreSame(retainedAssistant, conversation.Messages[1]);
        AssertCitedResponse(response, reason);
        AssertCitedMessage(retainedAssistant);
        Assert.AreSame(retainedCitation, retainedText.Annotations!.Single());
        Assert.AreSame(nativePart, retainedText.RawRepresentation);
        Assert.AreSame(nativeAnnotation, retainedCitation.RawRepresentation);
        AssertText(conversation.LastTurnResponses.Single(), continuedAnswer);
        AssertUsage(conversation.LastTurnResponses.Single().Usage);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
        AssertReplay(handler.Requests[1].Body!, 3);
        AssistantChatMessage cached = (AssistantChatMessage)retainedAssistant.RawRepresentation!;
        Assert.AreEqual(PaddedAnswer, string.Concat(cached.Content.Select(part => part.Text)));

        time.Advance(TimeSpan.FromMinutes(1));
        await Continue(conversation, streaming, "continue again");

        Assert.HasCount(6, conversation.Messages);
        Assert.AreSame(retainedAssistant, conversation.Messages[1]);
        Assert.AreSame(cached, retainedAssistant.RawRepresentation);
        AssertCitedResponse(response, reason);
        AssertCitedMessage(retainedAssistant);
        Assert.AreSame(retainedCitation, retainedText.Annotations!.Single());
        Assert.AreSame(nativePart, retainedText.RawRepresentation);
        Assert.AreSame(nativeAnnotation, retainedCitation.RawRepresentation);
        AssertText(conversation.LastTurnResponses.Single(), finalAnswer);
        AssertUsage(conversation.LastTurnResponses.Single().Usage);
        Assert.AreEqual(createdAt, conversation.CreatedAt);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(3, handler.Requests);
        AssertReplay(handler.Requests[2].Body!, 5, continuedAnswer);
        Assert.IsEmpty(replies);
    }

    private static async Task Continue(Conversation conversation, bool streaming, string question)
    {
        if (streaming) await Collect(conversation.CompleteStreamingAsync(Chat.User(question)), []);
        else
        {
            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User(question));
            Assert.AreSame(responses, conversation.LastTurnResponses);
        }
    }

    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static void AssertCitedResponse(ChatResponse response, string reason)
    {
        AssertText(response, PaddedAnswer);
        AssertCitedMessage(response.Messages.Single());
        Assert.AreEqual(new ChatFinishReason(reason), response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(response.ResponseId, response.Messages.Single().MessageId);
        Assert.AreEqual(response.CreatedAt, response.Messages.Single().CreatedAt);
        AssertUsage(response.Usage);
    }

    private static void AssertCitedMessage(ChatMessage message)
    {
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        Assert.AreEqual(PaddedAnswer, message.Text);
        TextContent text = message.Contents.OfType<TextContent>().Single();
        Assert.AreEqual(PaddedAnswer, text.Text);
        Assert.AreEqual(10, text.Text.Length);
        CitationAnnotation citation = (CitationAnnotation)text.Annotations!.Single();
        Assert.AreEqual("Source", citation.Title);
        Assert.AreEqual(new Uri("https://example.com/source"), citation.Url);
        TextSpanAnnotatedRegion region = (TextSpanAnnotatedRegion)citation.AnnotatedRegions!.Single();
        Assert.AreEqual(2, region.StartIndex);
        Assert.AreEqual(8, region.EndIndex);
        Assert.IsTrue(region.StartIndex >= 0 && region.EndIndex <= text.Text.Length);
        Assert.AreEqual("answer", text.Text[region.StartIndex.Value..region.EndIndex.Value]);
    }

    private static void AssertText(ChatResponse response, string expected)
    {
        ChatMessage message = response.Messages.Single();
        Assert.AreEqual(expected, message.Contents.OfType<TextContent>().Single().Text);
        Assert.AreEqual(expected, message.Text);
        Assert.AreEqual(expected, response.Text);
    }

    private static void AssertReplay(string body, int count, string? continuedAnswer = null)
    {
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(count, messages);
        Assert.AreEqual("assistant", messages[1].GetProperty("role").GetString());
        Assert.AreEqual(PaddedAnswer, DecodedText(messages[1]));
        if (continuedAnswer is not null)
        {
            Assert.AreEqual("assistant", messages[3].GetProperty("role").GetString());
            Assert.AreEqual(continuedAnswer, DecodedText(messages[3]));
        }
    }

    private static string? DecodedText(JsonElement message)
    {
        JsonElement content = message.GetProperty("content");
        return content.ValueKind == JsonValueKind.String ? content.GetString()
            : string.Concat(content.EnumerateArray().Select(part => part.GetProperty("text").GetString()));
    }
}
