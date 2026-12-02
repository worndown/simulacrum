using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using OpenAI.Responses;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.OpenAIResponsesTestSupport;
using static Simulacrum.AI.Tests.Utilities.OpenAIResponsesUsageTestSupport;

#pragma warning disable OPENAI001

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationUsageTests
{
    public static IEnumerable<object?[]> TextUsageCases() => TextCases();

    [TestMethod]
    [DynamicData(nameof(TextUsageCases))]
    public async Task TextTurn_CommitsAvailableUsageAndMetadataWithoutRetry(bool streaming, string? reason, string usageCase)
    {
        const string text = "answer text";
        string envelope = UsageEnvelope(reason, usageCase, $"[{TextItem(text)}]");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(TextStream(reason, envelope, text)) : ScriptedHttpHandler.JsonResponse(envelope)));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        DateTimeOffset createdAt = conversation.CreatedAt;
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        ChatMessage user = Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));

        if (streaming) await Collect(conversation.CompleteStreamingAsync(user), updates);
        else
        {
            IReadOnlyList<ChatResponse> returned = await conversation.CompleteAsync(user);
            Assert.AreSame(returned, conversation.LastTurnResponses);
        }

        Assert.AreNotSame(priorResponses, conversation.LastTurnResponses);
        Assert.HasCount(1, conversation.LastTurnResponses);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(user, conversation.Messages[0]);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
        Assert.HasCount(1, conversation.Messages[1].Contents);
        Assert.IsInstanceOfType<TextContent>(conversation.Messages[1].Contents[0]);
        Assert.AreEqual(text, conversation.Messages[1].Text);
        Assert.AreEqual(text, response.Text);
        AssertMetadata(response, reason);
        AssertUsage(response.Usage, usageCase);
        Assert.AreEqual(createdAt, conversation.CreatedAt);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.IsTrue(conversation.UpdatedAt > createdAt);
        Assert.HasCount(1, handler.Requests);

        if (streaming)
        {
            AssertTerminal(updates, reason, usageCase);
            Assert.AreEqual(text, string.Concat(updates.Select(update => update.Text)));
            if (reason is not null) Assert.AreSame(updates[^1].AdditionalProperties![DetailsKey], response.AdditionalProperties![DetailsKey]);
        }
        else
        {
            ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
            if (reason is not null) Assert.AreSame(raw.IncompleteStatusDetails, response.AdditionalProperties![DetailsKey]);
        }
    }
}
