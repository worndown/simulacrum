using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationCompletionsStreamTerminationTests
{
    [TestMethod]
    public async Task ReportedReproduction_PrematureEofRollsBackPreviouslyCompletedHistory()
    {
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")),
            SseResponse(Sse(Chunk(text: "partial")))]);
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
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException? failure = null;

        try { await Collect(conversation.CompleteStreamingAsync(Chat.User("failed question")), updates); }
        catch (SimulacrumChatException error) { failure = error; }

        CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
        Assert.AreSame(priorResponses, conversation.LastTurnResponses);
        Assert.AreSame(priorUsage, conversation.LastTurnResponses.Single().Usage);
        Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
        Assert.IsNotNull(failure);
        Assert.AreEqual("OpenAI Chat Completions stream ended before receiving a finish reason.", failure.Message);
        Assert.HasCount(1, updates);
        Assert.AreEqual("partial", updates[0].Text);
        Assert.IsNull(updates[0].FinishReason);
        Assert.HasCount(2, handler.Requests);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow("text", false, false)]
    [DataRow("text", false, true)]
    [DataRow("text", true, false)]
    [DataRow("text", true, true)]
    [DataRow("empty", false, false)]
    [DataRow("empty", false, true)]
    [DataRow("empty", true, false)]
    [DataRow("empty", true, true)]
    [DataRow("mixed", false, false)]
    [DataRow("mixed", false, true)]
    [DataRow("mixed", true, false)]
    [DataRow("mixed", true, true)]
    public async Task PrematureEof_RollsBackFreshOrPopulatedConversationAndReplaysOnlyCompletedHistory(
        string shape, bool populated, bool streamingRecovery)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(PrematureStream(shape) + (populated ? Done : ""));
        body.Complete();
        Queue<HttpResponseMessage> replies = new();
        if (populated) replies.Enqueue(ScriptedHttpHandler.JsonResponse(Completion("baseline answer")));
        replies.Enqueue(StreamResponse(body));
        replies.Enqueue(streamingRecovery ? SseResponse(CompleteStream("recovered answer"))
            : ScriptedHttpHandler.JsonResponse(Completion("recovered answer")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        if (populated) await conversation.CompleteAsync(Chat.User("baseline question"));
        Snapshot prior = Capture(conversation);
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(
            () => Collect(conversation.CompleteStreamingAsync(Chat.User("failed question")), updates));

        Assert.AreEqual("OpenAI Chat Completions stream ended before receiving a finish reason.", failure.Message);
        Assert.AreSame(client.ModelInfo, failure.Model);
        Assert.AreEqual(Provider.OpenAI, failure.Provider);
        Assert.IsNull(failure.InnerException);
        AssertRolledBack(conversation, prior);
        AssertDelivered(updates, shape);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(populated ? 2 : 1, handler.Requests);
        time.Advance(TimeSpan.FromMinutes(1));

        if (streamingRecovery) await Collect(conversation.CompleteStreamingAsync(Chat.User("recovery question")), []);
        else await conversation.CompleteAsync(Chat.User("recovery question"));

        Assert.HasCount(prior.Messages.Length + 2, conversation.Messages);
        for (int i = 0; i < prior.Messages.Length; i++) Assert.AreSame(prior.Messages[i], conversation.Messages[i]);
        Assert.AreEqual("recovery question", conversation.Messages[^2].Text);
        ChatResponse recovered = conversation.LastTurnResponses.Single();
        Assert.AreEqual("recovered answer", recovered.Text);
        Assert.AreEqual(ChatFinishReason.Stop, recovered.FinishReason);
        AssertUsage(recovered.Usage);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.AreEqual(prior.CreatedAt, conversation.CreatedAt);
        Assert.HasCount(populated ? 3 : 2, handler.Requests);
        AssertRecoveryRequest(handler.Requests.Last().Body!, populated, streamingRecovery);
        AssertDelivered(updates, shape);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow("stop", false, false)]
    [DataRow("stop", false, true)]
    [DataRow("stop", true, false)]
    [DataRow("stop", true, true)]
    [DataRow("tool_calls", false, false)]
    [DataRow("tool_calls", false, true)]
    [DataRow("tool_calls", true, false)]
    [DataRow("tool_calls", true, true)]
    [DataRow("length", false, false)]
    [DataRow("length", false, true)]
    [DataRow("length", true, false)]
    [DataRow("length", true, true)]
    [DataRow("content_filter", false, false)]
    [DataRow("content_filter", false, true)]
    [DataRow("content_filter", true, false)]
    [DataRow("content_filter", true, true)]
    public async Task FinishBearingStreamWithoutDone_CommitsContentMetadataAndAvailableUsage(string reason, bool withText, bool withUsage)
    {
        string text = withText ? "  partial 🧪\t\r\n  " : "";
        string sse = (withText ? Sse(Chunk(text: text, reasoning: "thinking", refusal: "Cannot assist.", toolCalls: ToolCall)) : "")
            + Sse(Chunk(finishReason: reason), Chunk()) + (withUsage ? Sse(UsageChunk()) : "");
        using ControlledAnthropicSseStream body = new();
        body.Append(sse);
        body.Complete();
        Queue<HttpResponseMessage> replies = new([ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        await conversation.CompleteAsync(Chat.User("baseline question"));
        Snapshot prior = Capture(conversation);
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        await Collect(conversation.CompleteStreamingAsync(Chat.User("question")), updates);

        Assert.HasCount(4, conversation.Messages);
        for (int i = 0; i < prior.Messages.Length; i++) Assert.AreSame(prior.Messages[i], conversation.Messages[i]);
        ChatResponse response = conversation.LastTurnResponses.Single();
        ChatMessage message = response.Messages.Single();
        Assert.AreSame(message, conversation.Messages[^1]);
        Assert.AreEqual(text, message.Text);
        Assert.AreEqual(withText ? "thinking" : "", message.ReasoningText);
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        Assert.AreEqual(new ChatFinishReason(reason), response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(response.CreatedAt, message.CreatedAt);
        AssertUsage(response.Usage, withUsage);
        Assert.HasCount(withText ? 3 : 1, updates);
        Assert.HasCount(1, updates.Where(update => update.FinishReason is not null));
        Assert.AreEqual(response.FinishReason, updates[^1].FinishReason);
        AssertUsage(updates[^1].Contents.OfType<UsageContent>().Single().Details, withUsage);
        Assert.HasCount(withText && reason is "stop" or "tool_calls" ? 1 : 0, message.Contents.OfType<FunctionCallContent>());
        Assert.HasCount((withText ? 1 : 0) + (reason == "length" ? 1 : 0), message.Contents.OfType<ErrorContent>());
        if (withText) AssertRefusal(message.Contents.OfType<ErrorContent>().Last(), "Cannot assist.");
        Assert.AreEqual(prior.CreatedAt, conversation.CreatedAt);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(2, handler.Requests);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    public async Task DelayedTrailingUsage_KeepsTurnUncommittedUntilFinalUpdateIsConsumedAndStreamExhausts()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial"), Chunk(finishReason: "stop")));
        Queue<HttpResponseMessage> replies = new([ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await conversation.CompleteAsync(Chat.User("baseline question"));
        Snapshot prior = Capture(conversation);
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
            Assert.IsFalse(body.Disposed);
            Assert.HasCount(3, conversation.Messages);
            for (int i = 0; i < prior.Messages.Length; i++) Assert.AreSame(prior.Messages[i], conversation.Messages[i]);
            Assert.AreSame(prior.Responses, conversation.LastTurnResponses);
            Assert.AreSame(prior.Usage, conversation.LastTurnResponses.Single().Usage);
            Assert.AreEqual(prior.UpdatedAt, conversation.UpdatedAt);

            body.Append(Sse(UsageChunk()));
            body.Complete();

            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            Assert.AreEqual(ChatFinishReason.Stop, stream.Current.FinishReason);
            AssertUsage(stream.Current.Contents.OfType<UsageContent>().Single().Details);
            Assert.AreSame(prior.Responses, conversation.LastTurnResponses);
            Assert.AreEqual(prior.UpdatedAt, conversation.UpdatedAt);
            Assert.IsFalse(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.HasCount(4, conversation.Messages);
            Assert.AreEqual("partial", conversation.Messages[^1].Text);
            Assert.AreEqual(ChatFinishReason.Stop, conversation.LastTurnResponses.Single().FinishReason);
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
    [DataRow(false, "transport")]
    [DataRow(true, "transport")]
    [DataRow(false, "parsing")]
    [DataRow(true, "parsing")]
    [DataRow(false, "cancellation")]
    [DataRow(true, "cancellation")]
    [DataRow(false, "early break")]
    [DataRow(true, "early break")]
    [DataRow(false, "explicit disposal")]
    [DataRow(true, "explicit disposal")]
    public async Task InterruptedOrDisposedStream_RollsBackPriorStateAndAllowsRecovery(bool withFinish, string interruption)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(PrematureStream("mixed") + (withFinish ? Sse(Chunk(finishReason: "stop")) : ""));
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body),
            ScriptedHttpHandler.JsonResponse(Completion("recovered answer"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await conversation.CompleteAsync(Chat.User("baseline question"));
        Snapshot prior = Capture(conversation);
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        IAsyncEnumerable<ChatResponseUpdate> enumerable = conversation.CompleteStreamingAsync(Chat.User("failed question"),
            cancellationToken: cancellation.Token);

        if (interruption == "early break")
        {
            await foreach (ChatResponseUpdate update in enumerable)
            {
                updates.Add(update);
                if (updates.Count == 2) break;
            }
        }
        else if (interruption == "explicit disposal")
        {
            await using IAsyncEnumerator<ChatResponseUpdate> stream = enumerable.GetAsyncEnumerator();
            for (int i = 0; i < 2; i++)
            {
                Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
                updates.Add(stream.Current);
            }
            await stream.DisposeAsync().AsTask().WaitAsync(WaitTimeout);
        }
        else
        {
            Task collection = Collect(enumerable, updates);
            IOException original = new("transport interrupted");
            try
            {
                await body.ReadPending.Task.WaitAsync(WaitTimeout);
                Assert.IsFalse(collection.IsCompleted);
                if (interruption == "cancellation") cancellation.Cancel();
                else if (interruption == "parsing")
                {
                    body.Append("data: {invalid\n\n");
                    body.Complete();
                }
                else body.Fail(original);

                if (interruption == "cancellation")
                    await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
                else if (interruption == "parsing")
                    await Assert.ThrowsAsync<JsonException>(() => collection.WaitAsync(WaitTimeout));
                else Assert.AreSame(original, await Assert.ThrowsExactlyAsync<IOException>(() => collection.WaitAsync(WaitTimeout)));
            }
            finally
            {
                cancellation.Cancel();
                body.Complete();
                if (!collection.IsCompleted) await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(WaitTimeout));
            }
        }

        AssertRolledBack(conversation, prior);
        AssertDelivered(updates, "mixed");
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(2, handler.Requests);

        await conversation.CompleteAsync(Chat.User("recovery question"));

        Assert.HasCount(4, conversation.Messages);
        for (int i = 0; i < prior.Messages.Length; i++) Assert.AreSame(prior.Messages[i], conversation.Messages[i]);
        Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(3, handler.Requests);
        AssertRecoveryRequest(handler.Requests.Last().Body!, populated: true, streaming: false);
        Assert.IsEmpty(replies);
    }

    private static string PrematureStream(string shape) => shape switch
    {
        "empty" => "",
        "text" => Sse(Chunk(text: "partial")),
        "mixed" => Sse(Chunk(text: "partial", reasoning: "thinking", refusal: "Cannot assist.", toolCalls: ToolCall),
            Chunk(toolCalls: ToolFragment(index: 1, id: "call2", name: "echo", arguments: "{")), UsageChunk()),
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    private static void AssertDelivered(List<ChatResponseUpdate> updates, string shape)
    {
        Assert.HasCount(shape == "mixed" ? 2 : shape == "text" ? 1 : 0, updates);
        Assert.AreEqual(shape == "empty" ? "" : "partial", string.Concat(updates.Select(update => update.Text)));
        Assert.AreEqual(shape == "mixed" ? "thinking" : "",
            string.Concat(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
    }

    private sealed record Snapshot(ChatMessage[] Messages, IReadOnlyList<ChatResponse> Responses,
        UsageDetails? Usage, DateTimeOffset UpdatedAt, DateTimeOffset CreatedAt);

    private static Snapshot Capture(Conversation conversation) => new(conversation.Messages.ToArray(), conversation.LastTurnResponses,
        conversation.LastTurnResponses.SingleOrDefault()?.Usage, conversation.UpdatedAt, conversation.CreatedAt);

    private static void AssertRolledBack(Conversation conversation, Snapshot prior)
    {
        Assert.HasCount(prior.Messages.Length, conversation.Messages);
        for (int i = 0; i < prior.Messages.Length; i++) Assert.AreSame(prior.Messages[i], conversation.Messages[i]);
        Assert.AreSame(prior.Responses, conversation.LastTurnResponses);
        Assert.AreSame(prior.Usage, conversation.LastTurnResponses.SingleOrDefault()?.Usage);
        Assert.AreEqual(prior.UpdatedAt, conversation.UpdatedAt);
        Assert.AreEqual(prior.CreatedAt, conversation.CreatedAt);
    }

    private static void AssertRecoveryRequest(string body, bool populated, bool streaming)
    {
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(populated ? 3 : 1, messages);
        if (populated)
        {
            AssertMessage(messages[0], "user", "baseline question");
            AssertMessage(messages[1], "assistant", "baseline answer");
        }
        AssertMessage(messages[^1], "user", "recovery question");
        Assert.AreEqual(streaming, request.RootElement.TryGetProperty("stream", out JsonElement stream) && stream.GetBoolean());
    }

    private static void AssertMessage(JsonElement message, string role, string text)
    {
        Assert.AreEqual(role, message.GetProperty("role").GetString());
        JsonElement content = message.GetProperty("content");
        string? actual = content.ValueKind == JsonValueKind.String ? content.GetString()
            : string.Concat(content.EnumerateArray().Select(part => part.GetProperty("text").GetString()));
        Assert.AreEqual(text, actual);
    }

    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
}
