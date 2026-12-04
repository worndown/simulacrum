using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using OpenAI.Chat;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationCompletionsToolCallTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompletedStopCall_CommitsHistoryAndSupportsManualContinuation(bool streamingFollowUp)
    {
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), SseResponse(ToolStream()),
            streamingFollowUp ? SseResponse(CompleteStream("found")) : ScriptedHttpHandler.JsonResponse(Completion("found"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = false };
        await conversation.CompleteAsync(Chat.User("baseline question"));
        ChatMessage[] baseline = conversation.Messages.ToArray();
        time.Advance(TimeSpan.FromMinutes(1));
        int invoked = 0;
        AIFunction lookup = AIFunctionFactory.Create(() => { invoked++; return "found"; }, "lookup");
        ChatOptions options = new() { Tools = [lookup], ToolMode = ChatToolMode.RequireSpecific("lookup") };
        List<ChatResponseUpdate> updates = [];
        StreamingFunctionCallAccumulator functions = new();

        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(Chat.User("question"), options))
        {
            updates.Add(update);
            functions.Add(update);
            Assert.AreEqual(0, invoked);
        }

        FunctionCallContent call = functions.Calls.Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.AreEqual("lookup", call.Name);
        Assert.HasCount(0, call.Arguments!);
        Assert.IsInstanceOfType<ChatToolCall>(call.RawRepresentation);
        ChatResponse response = conversation.LastTurnResponses.Single();
        ChatMessage assistant = response.Messages.Single();
        Assert.AreSame(call, assistant.Contents.OfType<FunctionCallContent>().Single());
        Assert.AreSame(assistant, conversation.Messages[^1]);
        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(baseline, conversation.Messages.Take(2).ToArray());
        Assert.AreEqual("checking", assistant.Text);
        Assert.AreEqual("thinking", assistant.Contents.OfType<TextReasoningContent>().Single().Text);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        AssertUsage(response.Usage);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);

        object? result = await lookup.InvokeAsync(new AIFunctionArguments(call.Arguments));
        Assert.AreEqual(1, invoked);
        ChatMessage toolResult = new(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]);
        time.Advance(TimeSpan.FromMinutes(1));
        if (streamingFollowUp) await Collect(conversation.CompleteStreamingAsync(toolResult, Tools.With(lookup)), []);
        else await conversation.CompleteAsync(toolResult, Tools.With(lookup));

        Assert.HasCount(6, conversation.Messages);
        Assert.AreSame(assistant, conversation.Messages[3]);
        Assert.AreSame(toolResult, conversation.Messages[4]);
        Assert.AreEqual("found", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(3, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[2].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(5, messages);
        JsonElement replayedCall = messages[3].GetProperty("tool_calls").EnumerateArray().Single();
        Assert.AreEqual(call.CallId, replayedCall.GetProperty("id").GetString());
        Assert.AreEqual(call.Name, replayedCall.GetProperty("function").GetProperty("name").GetString());
        Assert.AreEqual("{}", replayedCall.GetProperty("function").GetProperty("arguments").GetString());
        Assert.AreEqual("thinking", messages[3].GetProperty("reasoning_content").GetString());
        Assert.AreEqual("tool", messages[4].GetProperty("role").GetString());
        Assert.AreEqual(call.CallId, messages[4].GetProperty("tool_call_id").GetString());
        Assert.IsTrue(messages[4].GetProperty("content").ToString().Contains("found", StringComparison.Ordinal));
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
    public async Task CompletedDiagnostics_RemainInHistoryAndAreOmittedFromReplay(string reason, bool validSibling, bool streamingFollowUp)
    {
        string malformed = " \t{\"city\":\"東京 🧪";
        string sse = Sse(
            Chunk(toolCalls: ToolFragment(5, "bad", "lookup", malformed)),
            Chunk(toolCalls: ToolFragment(7, "empty", "lookup", "")),
            Chunk(toolCalls: ToolFragment(1, name: "lookup", arguments: "{}")),
            Chunk(toolCalls: validSibling ? ToolFragment(9, "call9", "lookup", "{}") : null,
                reasoning: "thinking", text: "marker", finishReason: reason), UsageChunk()) + Done;
        Queue<HttpResponseMessage> replies = new([SseResponse(sse),
            streamingFollowUp ? SseResponse(CompleteStream("found")) : ScriptedHttpHandler.JsonResponse(Completion("found"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        int invoked = 0;
        AIFunction lookup = AIFunctionFactory.Create(() => { invoked++; return "found"; }, "lookup");
        List<ChatResponseUpdate> updates = [];
        StreamingFunctionCallAccumulator functions = new();
        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(Chat.User("question"), Tools.With(lookup)))
        {
            updates.Add(update);
            functions.Add(update);
        }

        Assert.AreEqual(0, invoked);
        Assert.HasCount(validSibling ? 1 : 0, functions.Calls);
        Assert.HasCount(2, conversation.Messages);
        ChatResponse response = conversation.LastTurnResponses.Single();
        ChatMessage assistant = response.Messages.Single();
        Assert.AreSame(assistant, conversation.Messages[^1]);
        Assert.AreEqual("marker", response.Text);
        Assert.AreEqual(reason == "stop" ? ChatFinishReason.Stop : ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        AssertUsage(response.Usage);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        ErrorContent[] errors = assistant.Contents.OfType<ErrorContent>().ToArray();
        Assert.HasCount(3, errors);
        CollectionAssert.AreEqual(errors, updates.Last().Contents.OfType<ErrorContent>().ToArray());
        AssertDiagnostic(errors[0], 5, "bad", "lookup", malformed);
        AssertDiagnostic(errors[1], 7, "empty", "lookup", "");
        AssertDiagnostic(errors[2], 1, null, "lookup", "{}");
        ChatMessage followUp;
        if (validSibling)
        {
            FunctionCallContent call = functions.Calls.Single();
            Assert.AreSame(call, assistant.Contents.OfType<FunctionCallContent>().Single());
            Assert.AreEqual("call9", call.CallId);
            object? output = await lookup.InvokeAsync(new AIFunctionArguments(call.Arguments));
            followUp = new(ChatRole.Tool, [new FunctionResultContent(call.CallId, output)]);
        }
        else followUp = Chat.User("follow up");

        time.Advance(TimeSpan.FromMinutes(1));
        if (streamingFollowUp) await Collect(conversation.CompleteStreamingAsync(followUp, Tools.With(lookup)), []);
        else await conversation.CompleteAsync(followUp, Tools.With(lookup));

        Assert.AreEqual(validSibling ? 1 : 0, invoked);
        Assert.HasCount(4, conversation.Messages);
        Assert.AreSame(assistant, conversation.Messages[1]);
        CollectionAssert.AreEqual(errors, assistant.Contents.OfType<ErrorContent>().ToArray());
        Assert.AreEqual("found", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(3, messages);
        Assert.AreEqual("assistant", messages[1].GetProperty("role").GetString());
        Assert.AreEqual("thinking", messages[1].GetProperty("reasoning_content").GetString());
        if (validSibling)
        {
            JsonElement call = messages[1].GetProperty("tool_calls").EnumerateArray().Single();
            Assert.AreEqual("call9", call.GetProperty("id").GetString());
            Assert.AreEqual("lookup", call.GetProperty("function").GetProperty("name").GetString());
            Assert.AreEqual("{}", call.GetProperty("function").GetProperty("arguments").GetString());
            Assert.AreEqual("call9", messages[2].GetProperty("tool_call_id").GetString());
        }
        else Assert.IsFalse(messages[1].TryGetProperty("tool_calls", out _));
        string requestBody = handler.Requests[1].Body!;
        Assert.IsFalse(requestBody.Contains("openai_completions_function_call_unusable", StringComparison.Ordinal));
        Assert.IsFalse(requestBody.Contains("Function call could not be finalized.", StringComparison.Ordinal));
        Assert.IsFalse(requestBody.Contains("\"bad\"", StringComparison.Ordinal));
        Assert.IsFalse(requestBody.Contains("\"empty\"", StringComparison.Ordinal));
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    public async Task OpenBody_KeepsCallsAndConversationUncommittedUntilCompleteEnumeration(string reason)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "marker", toolCalls: ToolFragment(id: "call1", name: "lookup", arguments: "{}")),
            Chunk(finishReason: reason)));
        Queue<HttpResponseMessage> replies = new([ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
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
            Assert.IsEmpty(stream.Current.Contents.OfType<FunctionCallContent>());
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted);
            Assert.HasCount(3, conversation.Messages);
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
            body.Append(Sse(UsageChunk()));
            body.Complete();

            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            FunctionCallContent call = stream.Current.Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual("call1", call.CallId);
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
            Assert.IsFalse(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.HasCount(4, conversation.Messages);
            Assert.AreSame(call, conversation.Messages[^1].Contents.OfType<FunctionCallContent>().Single());
            Assert.AreEqual(reason == "stop" ? ChatFinishReason.Stop : ChatFinishReason.ToolCalls, conversation.LastTurnResponses.Single().FinishReason);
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
    [DataRow("stop", "transport")]
    [DataRow("stop", "malformed")]
    [DataRow("stop", "cancellation")]
    [DataRow("stop", "disposal")]
    [DataRow("tool_calls", "transport")]
    [DataRow("tool_calls", "malformed")]
    [DataRow("tool_calls", "cancellation")]
    [DataRow("tool_calls", "disposal")]
    public async Task InterruptedToolCall_RestoresPriorConversationAndCanRecover(string reason, string interruption)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(reasoning: "thinking", text: "marker", toolCalls: ToolFragment(id: "call1", name: "lookup", arguments: "{}")),
            Chunk(finishReason: reason)));
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("baseline answer")), StreamResponse(body),
            ScriptedHttpHandler.JsonResponse(Completion("recovered answer"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time);
        await conversation.CompleteAsync(Chat.User("baseline question"));
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        StreamingFunctionCallAccumulator functions = new();
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = conversation.CompleteStreamingAsync(Chat.User("failed question"),
            cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            for (int i = 0; i < 2; i++)
            {
                Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
                updates.Add(stream.Current);
                functions.Add(stream.Current);
            }
            if (interruption != "disposal")
            {
                Task<bool> pending = stream.MoveNextAsync().AsTask();
                try { await body.ReadPending.Task.WaitAsync(WaitTimeout); }
                finally
                {
                    if (interruption == "cancellation") cancellation.Cancel();
                    else if (interruption == "transport") body.Fail(new IOException("transport interrupted"));
                    else { body.Append("data: {broken JSON}\n\n"); body.Complete(); }
                }
                if (interruption == "cancellation")
                    await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(WaitTimeout));
                else if (interruption == "transport")
                    await Assert.ThrowsExactlyAsync<IOException>(() => pending.WaitAsync(WaitTimeout));
                else
                    await Assert.ThrowsAsync<JsonException>(() => pending.WaitAsync(WaitTimeout));
            }
        }

        Assert.HasCount(2, updates);
        Assert.AreEqual("marker", string.Concat(updates.Select(update => update.Text)));
        Assert.AreEqual("thinking", updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Single().Text);
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(functions.Calls);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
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
        Assert.IsTrue(messages.All(message => !message.TryGetProperty("tool_calls", out _)));
        Assert.AreEqual("recovery question", messages[2].GetProperty("content").ToString());
        Assert.IsEmpty(replies);
    }
}
