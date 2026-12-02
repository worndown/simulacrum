using System.ClientModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using OpenAI.Responses;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.OpenAIResponsesTestSupport;

#pragma warning disable OPENAI001

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationIncompleteTests
{
    private const string PartialArguments = "{\"query\":\"Pa";
    private const string DiagnosticCode = "openai_responses_function_call_incomplete";

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task UnfinishedOnly_CommitsDiagnosticWithoutInvokingToolsAndOmitsItOnFollowUp(bool streaming, bool streamingFollowUp)
    {
        string item = FunctionItem("incomplete", PartialArguments, "partial-item", "partial-call");
        string envelope = Envelope("incomplete", output: $"[{item}]", incompleteDetails: IncompleteDetails());
        Queue<HttpResponseMessage> replies = new([
            streaming ? SseResponse(FunctionStream(envelope, item)) : ScriptedHttpHandler.JsonResponse(envelope),
            streamingFollowUp ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("ok")}]"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        int invoked = 0;
        AIFunction tool = AIFunctionFactory.Create(() => { invoked++; return "result"; }, "echo");
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));

        if (streaming) await Collect(conversation.CompleteStreamingAsync(Chat.User("question"), Tools.With(tool)), updates);
        else
        {
            IReadOnlyList<ChatResponse> returned = await conversation.CompleteAsync(Chat.User("question"), Tools.With(tool));
            Assert.AreSame(returned, conversation.LastTurnResponses);
        }

        Assert.HasCount(2, conversation.Messages);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.AreSame(response.Messages.Single(), conversation.Messages[^1]);
        ErrorContent diagnostic = (ErrorContent)conversation.Messages[^1].Contents.Single();
        AssertDiagnostic(diagnostic);
        if (streaming) Assert.AreSame(diagnostic, updates.SelectMany(update => update.Contents).OfType<ErrorContent>().Single());
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual("max_output_tokens", response.AdditionalProperties!["openai.responses.incomplete_reason"]);
        Assert.IsNotNull(response.AdditionalProperties["openai.responses.incomplete_details"]);
        Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        Assert.AreEqual(0, invoked);
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        time.Advance(TimeSpan.FromMinutes(1));

        if (streamingFollowUp) await Collect(conversation.CompleteStreamingAsync(Chat.User("follow up"), Tools.With(tool)), []);
        else await conversation.CompleteAsync(Chat.User("follow up"), Tools.With(tool));

        Assert.HasCount(4, conversation.Messages);
        Assert.AreSame(diagnostic, conversation.Messages[1].Contents.Single());
        AssertDiagnostic(diagnostic);
        Assert.AreEqual("ok", conversation.LastTurnResponses.Single().Text);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        Assert.HasCount(2, input);
        Assert.IsTrue(input.All(item => item.GetProperty("role").GetString() == "user"));
        Assert.IsFalse(handler.Requests[1].Body!.Contains("partial-", StringComparison.Ordinal));
        Assert.AreEqual(0, invoked);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MixedResponse_OnlyCompletedCallsAreExecutableAndStreamingRemainsManual(bool streaming)
    {
        string complete = FunctionItem(arguments: "{}");
        string partial = FunctionItem("incomplete", PartialArguments, "partial-item", "partial-call");
        string envelope = Envelope("incomplete", output: $"[{complete},{partial}]", incompleteDetails: IncompleteDetails("content_filter"));
        Queue<HttpResponseMessage> replies = new([
            streaming ? SseResponse(FunctionStream(envelope, complete, partial)) : ScriptedHttpHandler.JsonResponse(envelope)]);
        if (!streaming) replies.Enqueue(ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("final")}]")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        int invoked = 0;
        AIFunction tool = AIFunctionFactory.Create(() => { invoked++; return "tool result"; }, "echo");
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));

        if (streaming) await Collect(conversation.CompleteStreamingAsync(Chat.User("question"), Tools.With(tool)), updates);
        else await conversation.CompleteAsync(Chat.User("question"), Tools.With(tool));

        ChatResponse first = conversation.LastTurnResponses[0];
        Assert.AreEqual(ChatFinishReason.ContentFilter, first.FinishReason);
        Assert.AreEqual("content_filter", first.AdditionalProperties!["openai.responses.incomplete_reason"]);
        Assert.AreSame(first.Messages.Single(), conversation.Messages[1]);
        FunctionCallContent call = first.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("call1", call.CallId);
        Assert.IsNotNull(call.RawRepresentation);
        AssertDiagnostic(first.Messages.Single().Contents.OfType<ErrorContent>().Single());
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        if (streaming)
        {
            Assert.AreEqual(0, invoked);
            Assert.HasCount(1, handler.Requests);
            Assert.HasCount(2, conversation.Messages);
            Assert.HasCount(1, conversation.LastTurnResponses);
            StreamingFunctionCallAccumulator accumulator = new();
            foreach (ChatResponseUpdate update in updates) accumulator.Add(update);
            Assert.AreSame(call, accumulator.Calls.Single());
        }
        else
        {
            Assert.AreEqual(1, invoked);
            Assert.HasCount(2, handler.Requests);
            Assert.HasCount(4, conversation.Messages);
            Assert.HasCount(2, conversation.LastTurnResponses);
            FunctionResultContent result = (FunctionResultContent)conversation.Messages[2].Contents.Single();
            Assert.AreEqual("call1", result.CallId);
            Assert.AreEqual("tool result", ((JsonElement)result.Result!).GetString());
            Assert.AreEqual("final", conversation.LastTurnResponses[1].Text);
            using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
            JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
            Assert.AreEqual("call1", input.Single(item => item.GetProperty("type").GetString() == "function_call").GetProperty("call_id").GetString());
            Assert.AreEqual("call1", input.Single(item => item.GetProperty("type").GetString() == "function_call_output").GetProperty("call_id").GetString());
            Assert.IsFalse(handler.Requests[1].Body!.Contains("partial-", StringComparison.Ordinal));
        }
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FilteredPartialText_CommitsTurnAndMetadataWithoutRetry(bool streaming)
    {
        const string text = "filtered partial";
        string item = TextItem(text);
        string envelope = Envelope("incomplete", output: $"[{item}]", incompleteDetails: IncompleteDetails("content_filter"));
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
            TextDelta("filtered "), TextDelta("partial"), ItemDone(item), ResponseEvent("response.incomplete", envelope));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            streaming ? SseResponse(sse) : ScriptedHttpHandler.JsonResponse(envelope)));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time) { AutoInvokeTools = true };
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        ChatMessage userMessage = Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        time.Advance(TimeSpan.FromMinutes(1));

        if (streaming) await Collect(conversation.CompleteStreamingAsync(userMessage), updates);
        else
        {
            IReadOnlyList<ChatResponse> returned = await conversation.CompleteAsync(userMessage);
            Assert.AreSame(returned, conversation.LastTurnResponses);
        }

        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(userMessage, conversation.Messages[0]);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
        Assert.AreEqual(text, conversation.Messages[1].Text);
        Assert.AreEqual(text, response.Text);
        Assert.HasCount(1, conversation.Messages[1].Contents);
        Assert.AreEqual(ChatFinishReason.ContentFilter, response.FinishReason);
        Assert.AreEqual("content_filter", response.AdditionalProperties!["openai.responses.incomplete_reason"]);
        Assert.IsInstanceOfType<ResponseIncompleteStatusDetails>(response.AdditionalProperties["openai.responses.incomplete_details"]);
        Assert.AreEqual(10L, response.Usage!.InputTokenCount);
        Assert.AreEqual(2L, response.Usage.OutputTokenCount);
        Assert.AreEqual(12L, response.Usage.TotalTokenCount);
        Assert.AreEqual(0L, response.Usage.CachedInputTokenCount);
        Assert.AreEqual(1L, response.Usage.ReasoningTokenCount);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.IsTrue(conversation.UpdatedAt > priorUpdatedAt);
        Assert.HasCount(1, handler.Requests);
        if (streaming)
        {
            ChatResponseUpdate terminal = updates.Last();
            Assert.AreEqual(ChatFinishReason.ContentFilter, terminal.FinishReason);
            Assert.IsTrue(updates.SkipLast(1).All(update => update.FinishReason is null));
            Assert.AreEqual(text, string.Concat(updates.Select(update => update.Text)));
            Assert.AreEqual(12L, updates.SelectMany(update => update.Contents).OfType<UsageContent>().Single().Details.TotalTokenCount);
            Assert.AreSame(terminal.AdditionalProperties!["openai.responses.incomplete_details"],
                response.AdditionalProperties["openai.responses.incomplete_details"]);
        }
        else
        {
            ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
            Assert.AreSame(raw.IncompleteStatusDetails, response.AdditionalProperties["openai.responses.incomplete_details"]);
        }
    }

    [TestMethod]
    [DataRow("error")]
    [DataRow("response.failed")]
    [DataRow("response.incomplete")]
    [DataRow("response.completed")]
    public async Task ProviderFailureBeforeFinalization_PublishesNoCallsAndRollsBackTurn(string eventType)
    {
        string failureEvent = eventType == "error" ? ErrorEvent()
            : ResponseEvent(eventType, Envelope(eventType == "response.failed" ? "failed" : "incomplete", Error(), nullUsage: true));
        string failedStream = Prefix() + Sse(ItemDone(FunctionItem("incomplete", PartialArguments)), failureEvent);
        Queue<string> streams = new([CompleteStream("baseline answer"), failedStream, CompleteStream("recovered")]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await Collect(conversation.CompleteStreamingAsync(Chat.User("baseline question")), []);
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(
            () => Collect(conversation.CompleteStreamingAsync(Chat.User("failed question")), updates));

        AssertFailure(failure, client.ModelInfo);
        AssertPartialUpdates(updates);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        AssertRollback(conversation, priorMessages, priorResponses, priorUpdatedAt);
        await Collect(conversation.CompleteStreamingAsync(Chat.User("recovery question")), []);
        Assert.AreEqual("recovered", conversation.LastTurnResponses.Single().Text);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.IsFalse(handler.Requests[2].Body!.Contains("failed question", StringComparison.Ordinal));
        Assert.IsEmpty(streams);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedStreaming_DiscardsBufferedItemsAndRollsBackTurn(bool cancel)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
            ItemDone(FunctionItem("incomplete", PartialArguments)), TextDelta("marker")));
        Queue<HttpResponseMessage> replies = new([SseResponse(CompleteStream("baseline answer")), StreamResponse(body)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = Clock();
        Conversation conversation = new(client, time);
        await Collect(conversation.CompleteStreamingAsync(Chat.User("baseline question")), []);
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        await using (IAsyncEnumerator<ChatResponseUpdate> enumerator = conversation.CompleteStreamingAsync(Chat.User("failed question"),
            cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            Assert.IsTrue(await enumerator.MoveNextAsync());
            Assert.AreEqual("marker", enumerator.Current.Text);
            Assert.IsNull(enumerator.Current.FinishReason);
            if (cancel)
            {
                Task<bool> next = enumerator.MoveNextAsync().AsTask();
                try { await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
                finally { cancellation.Cancel(); }
                await Assert.ThrowsAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }
        AssertRollback(conversation, priorMessages, priorResponses, priorUpdatedAt);
        Assert.IsTrue(body.Disposed);
        Assert.IsEmpty(replies);
    }

    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static void AssertDiagnostic(ErrorContent content)
    {
        Assert.AreEqual(DiagnosticCode, content.ErrorCode);
        Assert.AreEqual("Function call did not complete.", content.Message);
        Assert.AreEqual(PartialArguments, content.AdditionalProperties!["openai.responses.function_arguments"]);
        Assert.IsNotNull(content.RawRepresentation);
    }

    private static void AssertRollback(Conversation conversation, ChatMessage[] messages, IReadOnlyList<ChatResponse> responses, DateTimeOffset updatedAt)
    {
        CollectionAssert.AreEqual(messages, conversation.Messages.ToArray());
        Assert.AreSame(responses, conversation.LastTurnResponses);
        Assert.AreEqual(updatedAt, conversation.UpdatedAt);
    }
}
