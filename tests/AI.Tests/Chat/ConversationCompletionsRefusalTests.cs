using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationCompletionsRefusalTests
{
    private const string Refusal = "  Не могу помочь 🧪\t\r\n  ";

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CompletedStreamingRefusal_CommitsExactTextAndReplaysRetainedHistory(bool withText, bool streamingFollowUp)
    {
        string? text = withText ? "accompanying text" : null;
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")),
            SseResponse(RefusalStream(text, "  Не могу ", "помочь 🧪", "\t\r\n  ")),
            streamingFollowUp ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Completion())]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        await conversation.CompleteAsync(Chat.User("baseline question"));
        ChatMessage[] baseline = conversation.Messages.ToArray();
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        await Collect(conversation.CompleteStreamingAsync(Chat.User("question")), updates);

        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(baseline, conversation.Messages.Take(2).ToArray());
        ChatResponse response = conversation.LastTurnResponses.Single();
        ChatMessage message = response.Messages.Single();
        Assert.AreSame(message, conversation.Messages[^1]);
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        Assert.AreEqual(text ?? string.Empty, message.Text);
        ErrorContent error = message.Contents.OfType<ErrorContent>().Single();
        AssertRefusal(error, Refusal);
        Assert.AreSame(error, updates.Last().Contents.OfType<ErrorContent>().Single());
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
        time.Advance(TimeSpan.FromMinutes(1));

        if (streamingFollowUp) await Collect(conversation.CompleteStreamingAsync(Chat.User("follow up")), []);
        else await conversation.CompleteAsync(Chat.User("follow up"));

        Assert.HasCount(6, conversation.Messages);
        Assert.AreSame(message, conversation.Messages[3]);
        Assert.AreSame(error, message.Contents.OfType<ErrorContent>().Single());
        Assert.AreEqual("ok", conversation.LastTurnResponses.Single().Text);
        Assert.IsEmpty(conversation.LastTurnResponses.Single().Messages.SelectMany(item => item.Contents).OfType<ErrorContent>());
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(3, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[2].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(5, messages);
        AssertMessage(messages[0], "user", "baseline question");
        AssertMessage(messages[1], "assistant", "baseline answer");
        AssertMessage(messages[2], "user", "question");
        AssertMessage(messages[3], "assistant", text ?? string.Empty);
        Assert.AreEqual(Refusal, messages[3].GetProperty("refusal").GetString());
        AssertMessage(messages[4], "user", "follow up");
        Assert.AreEqual(streamingFollowUp, request.RootElement.TryGetProperty("stream", out JsonElement stream) && stream.GetBoolean());
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    public async Task Refusal_RemainsUncommittedWhileStreamIsOpenAfterFinishChunk()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(refusal: "Cannot ", text: "marker"), Chunk(refusal: "assist.", finishReason: "stop")));
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await conversation.CompleteAsync(Chat.User("baseline question"));
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        await using IAsyncEnumerator<ChatResponseUpdate> stream = conversation.CompleteStreamingAsync(Chat.User("question")).GetAsyncEnumerator();
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.AreEqual("marker", stream.Current.Text);
            Assert.IsEmpty(stream.Current.Contents.OfType<ErrorContent>());
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted);
            Assert.HasCount(3, conversation.Messages);
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);

            body.Append(Sse(UsageChunk()));
            body.Complete();

            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            AssertRefusal(stream.Current.Contents.OfType<ErrorContent>().Single(), "Cannot assist.");
            Assert.IsFalse(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.HasCount(4, conversation.Messages);
            AssertRefusal(conversation.Messages[^1].Contents.OfType<ErrorContent>().Single(), "Cannot assist.");
            Assert.AreEqual(12L, conversation.LastTurnResponses.Single().Usage!.TotalTokenCount);
            Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
            Assert.IsTrue(body.Disposed);
        }
        finally
        {
            body.Complete();
            if (pending is not null && !pending.IsCompleted) await pending.WaitAsync(WaitTimeout);
        }
    }

    [TestMethod]
    [DataRow("transport")]
    [DataRow("cancellation")]
    [DataRow("disposal")]
    public async Task InterruptedRefusal_DeliversOnlyTextAndRollsBackHistory(string interruption)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(refusal: "Cannot "), Chunk(refusal: "assist.", text: "marker", finishReason: "stop")));
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body),
            ScriptedHttpHandler.JsonResponse(Completion("recovered answer"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await conversation.CompleteAsync(Chat.User("baseline question"));
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = conversation.CompleteStreamingAsync(Chat.User("failed question"),
            cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
            if (interruption != "disposal")
            {
                Task<bool> pending = stream.MoveNextAsync().AsTask();
                try { await body.ReadPending.Task.WaitAsync(WaitTimeout); }
                finally
                {
                    if (interruption == "cancellation") cancellation.Cancel();
                    else body.Fail(new IOException("transport interrupted"));
                }
                if (interruption == "cancellation")
                    await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(WaitTimeout));
                else
                    await Assert.ThrowsExactlyAsync<IOException>(() => pending.WaitAsync(WaitTimeout));
            }
        }

        Assert.HasCount(1, updates);
        Assert.AreEqual("marker", updates.Single().Text);
        Assert.IsNull(updates.Single().FinishReason);
        Assert.IsEmpty(updates.Single().Contents.OfType<ErrorContent>());
        Assert.IsEmpty(updates.Single().Contents.OfType<UsageContent>());
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
        Assert.AreSame(priorResponses, conversation.LastTurnResponses);
        Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(2, handler.Requests);

        await conversation.CompleteAsync(Chat.User("recovery question"));

        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
        Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
        Assert.HasCount(3, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[2].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(3, messages);
        AssertMessage(messages[0], "user", "baseline question");
        AssertMessage(messages[1], "assistant", "baseline answer");
        AssertMessage(messages[2], "user", "recovery question");
        Assert.IsFalse(messages.Any(message => message.TryGetProperty("refusal", out JsonElement refusal)
            && refusal.ValueKind == JsonValueKind.String));
        Assert.IsEmpty(replies);
    }

    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static void AssertMessage(JsonElement message, string role, string text)
    {
        Assert.AreEqual(role, message.GetProperty("role").GetString());
        JsonElement content = message.GetProperty("content");
        string? actual = content.ValueKind == JsonValueKind.String ? content.GetString()
            : string.Concat(content.EnumerateArray().Select(part => part.GetProperty("text").GetString()));
        Assert.AreEqual(text, actual);
    }
}
