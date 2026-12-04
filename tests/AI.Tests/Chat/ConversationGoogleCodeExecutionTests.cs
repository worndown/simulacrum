using System.Net;
using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleCodeExecutionTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleCodeExecutionTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Completion_CommitsHostedTranscriptAndReplaysWithoutLocalInvocation(bool streaming, bool autoInvoke)
    {
        string[] events = streaming ? Transcript.Select((p, i) => Event([p], i == Transcript.Length - 1 ? "STOP" : null)).ToArray() : [Event(Transcript)];
        int localCalls = 0;
        AIFunction function = AIFunctionFactory.Create(() => { localCalls++; return "local"; }, "local_code");
        Queue<HttpResponseMessage> replies = new([streaming ? EventStream(events) : ScriptedHttpHandler.JsonResponse(events.Single()),
            ScriptedHttpHandler.JsonResponse(Event([TextPart("ok")]))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        ChatOptions options = new() { Tools = [new HostedCodeInterpreterTool(), function] };
        List<ChatResponseUpdate> updates = [];
        if (streaming)
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("question"), options)) updates.Add(update);
        else await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("question"), options);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        AIContent[] hosted = Hosted(response);
        Assert.HasCount(9, hosted);
        Assert.AreEqual("native-a", Id(hosted[0]));
        Assert.AreEqual("native-b", Id(hosted[1]));
        Assert.AreEqual("native-b", Id(hosted[2]));
        Assert.AreEqual("native-a", Id(hosted[3]));
        Assert.AreEqual(Id(hosted[4]), Id(hosted[6]));
        Assert.AreEqual(Id(hosted[5]), Id(hosted[7]));
        Assert.AreNotEqual(Id(hosted[4]), Id(hosted[8]));
        foreach (AIContent content in hosted) AssertPayload(content);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertUsage(response.Usage);
        Assert.AreEqual(0, localCalls);
        Assert.HasCount(1, handler.Requests);
        if (streaming)
        {
            Assert.HasCount(1, updates.Where(u => u.FinishReason is not null).ToArray());
            Assert.HasCount(1, updates.SelectMany(u => u.Contents).OfType<UsageContent>().ToArray());
            AIContent[] emitted = updates.SelectMany(u => u.Contents).Where(c => c is CodeInterpreterToolCallContent or CodeInterpreterToolResultContent).ToArray();
            for (int i = 0; i < hosted.Length; i++) Assert.AreSame(emitted[i], hosted[i]);
        }
        await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("follow up"));
        JsonElement[] parts = ModelParts(handler.Requests[1].Body!);
        Assert.HasCount(Transcript.Length, parts);
        for (int i = 0; i < parts.Length; i++)
            Assert.IsTrue(JsonElement.DeepEquals(PayloadJson(JsonSerializer.Deserialize<Part>(Transcript[i])), parts[i]),
                $"Provider payload changed at part {i}.");
        Assert.AreEqual(0, localCalls);
        Assert.HasCount(2, handler.Requests);
    }

    public static IEnumerable<object[]> Failures()
    {
        foreach (bool autoInvoke in new[] { false, true })
        foreach (string termination in new[] { "eof", "read", "cancel", "dispose" })
            yield return [autoInvoke, termination];
    }

    [TestMethod]
    [DynamicData(nameof(Failures))]
    public async Task FailedStream_RollsBackPriorStateAndRecoveryUsesFreshCorrelation(bool autoInvoke, string termination)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Event([CodePart(), ResultPart(outcome: "\"OUTCOME_FAILED\""), CodePart()], termination == "eof" ? null : "STOP")));
        if (termination == "eof") body.Complete();
        IOException readFailure = new("failed read");
        if (termination == "read") body.Fail(readFailure);
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Event([TextPart("baseline")])),
            new(HttpStatusCode.OK) { Content = new StreamContent(body) },
            EventStream(Event([ResultPart(), CodePart(), ResultPart()]))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using var client = ChatClient(handler);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = autoInvoke };
        await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("baseline"));
        ChatMessage[] priorMessages = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        DateTimeOffset priorTime = conversation.UpdatedAt;
        time.Advance(TimeSpan.FromMinutes(1));
        using CancellationTokenSource cancellation = new();
        await using var iterator = conversation.CompleteStreamingAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("uncommitted"), cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.IsTrue(await iterator.MoveNextAsync());
        AIContent[] delivered = iterator.Current.Contents.ToArray();
        Assert.HasCount(3, delivered);
        Assert.AreEqual(Id(delivered[0]), Id(delivered[1]));
        Assert.IsNull(iterator.Current.FinishReason);
        ChatResponseUpdate deliveredUpdate = iterator.Current;
        string snapshot = JsonSerializer.Serialize(deliveredUpdate);
        if (termination != "dispose")
        {
            if (termination == "cancel") cancellation.Cancel();
            Exception failure = await Assert.ThrowsAsync<Exception>(async () => await iterator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            if (termination == "eof") Assert.IsInstanceOfType<SimulacrumChatException>(failure);
            if (termination == "cancel") Assert.IsInstanceOfType<OperationCanceledException>(failure);
            if (termination == "read") Assert.AreSame(readFailure, failure);
        }
        await iterator.DisposeAsync();
        Assert.IsTrue(body.Disposed);
        CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
        Assert.AreSame(priorResponses, conversation.LastTurnResponses);
        Assert.AreEqual(priorTime, conversation.UpdatedAt);
        Assert.AreEqual(snapshot, JsonSerializer.Serialize(deliveredUpdate));
        await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("recovery"))) { }
        AIContent[] recovered = Hosted(conversation.LastTurnResponses.Single());
        Assert.HasCount(3, recovered);
        Assert.AreNotEqual(Id(delivered[2]), Id(recovered[0]));
        Assert.AreNotEqual(Id(recovered[0]), Id(recovered[1]));
        Assert.AreEqual(Id(recovered[1]), Id(recovered[2]));
        Assert.HasCount(4, conversation.Messages);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(1, ModelParts(handler.Requests[2].Body!));
        Assert.AreEqual("baseline", ModelParts(handler.Requests[2].Body!).Single().GetProperty("text").GetString());
    }
}
