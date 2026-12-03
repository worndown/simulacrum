using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationCompletionsContentFilterTests
{
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, false, false)]
    [DataRow(true, false, true)]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    public async Task CompletedFilteredStream_CommitsContentMetadataUsageAndReplaysHistory(bool withText, bool streamingFollowUp, bool withUsage)
    {
        string text = withText ? "  partial 🧪\t\r\n  " : "";
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")),
            SseResponse(Sse(Chunk(text: text), Chunk(finishReason: "content_filter"))
                + (withUsage ? Sse(UsageChunk()) : "") + Done),
            streamingFollowUp ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Completion())]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        await conversation.CompleteAsync(Chat.User("baseline question"));
        ChatMessage[] baseline = conversation.Messages.ToArray();
        DateTimeOffset createdAt = conversation.CreatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        await Collect(conversation.CompleteStreamingAsync(Chat.User("question")), updates);

        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(baseline, conversation.Messages.Take(2).ToArray());
        ChatResponse response = conversation.LastTurnResponses.Single();
        ChatMessage message = response.Messages.Single();
        Assert.AreSame(message, conversation.Messages[^1]);
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        Assert.AreEqual(text, message.Text);
        Assert.IsEmpty(message.Contents.OfType<ErrorContent>());
        Assert.IsEmpty(message.Contents.OfType<FunctionCallContent>());
        Assert.AreEqual(ChatFinishReason.ContentFilter, response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(response.CreatedAt, message.CreatedAt);
        AssertUsage(response.Usage, withUsage);
        Assert.HasCount(1, updates.Where(update => update.FinishReason is not null));
        Assert.AreEqual(ChatFinishReason.ContentFilter, updates.Last().FinishReason);
        AssertUsage(updates.Last().Contents.OfType<UsageContent>().Single().Details, withUsage);
        Assert.AreEqual(createdAt, conversation.CreatedAt);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
        time.Advance(TimeSpan.FromMinutes(1));

        if (streamingFollowUp) await Collect(conversation.CompleteStreamingAsync(Chat.User("follow up")), []);
        else await conversation.CompleteAsync(Chat.User("follow up"));

        Assert.HasCount(6, conversation.Messages);
        Assert.AreSame(message, conversation.Messages[3]);
        Assert.AreEqual(text, message.Text);
        AssertUsage(response.Usage, withUsage);
        Assert.AreEqual("ok", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(ChatFinishReason.Stop, conversation.LastTurnResponses.Single().FinishReason);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(3, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[2].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(5, messages);
        AssertMessage(messages[0], "user", "baseline question");
        AssertMessage(messages[1], "assistant", "baseline answer");
        AssertMessage(messages[2], "user", "question");
        AssertMessage(messages[3], "assistant", text);
        AssertMessage(messages[4], "user", "follow up");
        Assert.IsFalse(messages[3].TryGetProperty("refusal", out JsonElement refusal) && refusal.ValueKind == JsonValueKind.String);
        Assert.AreEqual(streamingFollowUp, request.RootElement.TryGetProperty("stream", out JsonElement stream) && stream.GetBoolean());
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    public async Task MixedFilteredContent_CommitsReasoningAndGenuineRefusalWithoutExecutableTools()
    {
        Queue<HttpResponseMessage> replies = new([
            SseResponse(Sse(Chunk(text: "partial", reasoning: "sec", refusal: "Cannot ", toolCalls: ToolCall),
                Chunk(reasoning: "ret", refusal: "assist.", finishReason: "content_filter"), UsageChunk()) + Done),
            ScriptedHttpHandler.JsonResponse(Completion())]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        Conversation conversation = new(client, Clock()) { AutoInvokeTools = true };
        List<ChatResponseUpdate> updates = [];

        await Collect(conversation.CompleteStreamingAsync(Chat.User("question")), updates);

        Assert.HasCount(2, conversation.Messages);
        ChatResponse response = conversation.LastTurnResponses.Single();
        ChatMessage message = response.Messages.Single();
        Assert.AreEqual("partial", message.Text);
        Assert.AreEqual("secret", message.ReasoningText);
        AssertRefusal(message.Contents.OfType<ErrorContent>().Single(), "Cannot assist.");
        Assert.IsEmpty(message.Contents.OfType<FunctionCallContent>());
        Assert.AreEqual(ChatFinishReason.ContentFilter, response.FinishReason);
        AssertUsage(response.Usage);
        Assert.HasCount(1, handler.Requests);

        await conversation.CompleteAsync(Chat.User("follow up"));

        Assert.HasCount(4, conversation.Messages);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement retained = request.RootElement.GetProperty("messages")[1];
        AssertMessage(retained, "assistant", "partial");
        Assert.AreEqual("Cannot assist.", retained.GetProperty("refusal").GetString());
        Assert.IsFalse(retained.TryGetProperty("tool_calls", out _));
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    public async Task FilteredTurn_RemainsUncommittedUntilSuccessfulStreamExhaustion()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial"), Chunk(finishReason: "content_filter")));
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body)]);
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
        await using IAsyncEnumerator<ChatResponseUpdate> stream = conversation.CompleteStreamingAsync(Chat.User("question")).GetAsyncEnumerator();
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.AreEqual("partial", stream.Current.Text);
            Assert.IsNull(stream.Current.FinishReason);
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted);
            Assert.HasCount(3, conversation.Messages);
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);

            body.Append(Sse(UsageChunk()));
            body.Complete();

            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            Assert.AreEqual(ChatFinishReason.ContentFilter, stream.Current.FinishReason);
            AssertUsage(stream.Current.Contents.OfType<UsageContent>().Single().Details);
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.IsFalse(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.HasCount(4, conversation.Messages);
            Assert.AreEqual("partial", conversation.Messages[^1].Text);
            Assert.AreEqual(ChatFinishReason.ContentFilter, conversation.LastTurnResponses.Single().FinishReason);
            AssertUsage(conversation.LastTurnResponses.Single().Usage);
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
    [DataRow("parsing")]
    [DataRow("cancellation")]
    [DataRow("disposal")]
    public async Task InterruptedAfterFilter_RollsBackPriorStateAndAllowsRecovery(string interruption)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial"), Chunk(finishReason: "content_filter"),
            Chunk(text: " tail", refusal: "Cannot assist."), UsageChunk()));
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
        UsageDetails? priorUsage = priorResponses.Single().Usage;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = conversation.CompleteStreamingAsync(Chat.User("failed question"),
            cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            for (int i = 0; i < 2; i++)
            {
                Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
                updates.Add(stream.Current);
            }
            if (interruption != "disposal")
            {
                Task<bool> pending = stream.MoveNextAsync().AsTask();
                try { await body.ReadPending.Task.WaitAsync(WaitTimeout); }
                finally
                {
                    if (interruption == "cancellation") cancellation.Cancel();
                    else if (interruption == "parsing")
                    {
                        body.Append("data: {invalid\n\n");
                        body.Complete();
                    }
                    else body.Fail(new IOException("transport interrupted"));
                }
                if (interruption == "cancellation")
                    await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(WaitTimeout));
                else if (interruption == "parsing")
                    await Assert.ThrowsAsync<JsonException>(() => pending.WaitAsync(WaitTimeout));
                else
                    await Assert.ThrowsExactlyAsync<IOException>(() => pending.WaitAsync(WaitTimeout));
            }
        }

        CollectionAssert.AreEqual(new[] { "partial", " tail" }, updates.Select(update => update.Text).ToArray());
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
        Assert.AreSame(priorResponses, conversation.LastTurnResponses);
        Assert.AreSame(priorUsage, conversation.LastTurnResponses.Single().Usage);
        AssertUsage(priorUsage);
        Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(2, handler.Requests);

        await conversation.CompleteAsync(Chat.User("recovery question"));

        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
        Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(3, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[2].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(3, messages);
        AssertMessage(messages[0], "user", "baseline question");
        AssertMessage(messages[1], "assistant", "baseline answer");
        AssertMessage(messages[2], "user", "recovery question");
        Assert.IsEmpty(replies);
    }

    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));

    private static void AssertMessage(JsonElement message, string role, string text)
    {
        Assert.AreEqual(role, message.GetProperty("role").GetString());
        JsonElement content = message.GetProperty("content");
        string? actual = content.ValueKind == JsonValueKind.String ? content.GetString()
            : string.Concat(content.EnumerateArray().Select(part => part.GetProperty("text").GetString()));
        Assert.AreEqual(text, actual);
    }
}
