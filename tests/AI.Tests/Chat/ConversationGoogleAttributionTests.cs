using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleAttributionTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleAttributionTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Completion_CommitsSearchCitationsAndExactAnswerWithoutToolInvocation(bool streaming, bool autoInvoke)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Event(Grounding, parts: [TextPart("  answer  ", signature: "c2ln")]));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        if (streaming)
        {
            List<ChatResponseUpdate> updates = [];
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(Chat.User("question"))) updates.Add(update);
            Assert.AreEqual("  answer  ", string.Concat(updates.Select(u => u.Text)));
            Assert.IsNull(updates[0].Contents[0].Annotations);
        }
        else await conversation.CompleteAsync(Chat.User("question"));
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.AreEqual("  answer  ", response.Text);
        AssertSearch(response);
        Assert.HasCount(2, Spans(response));
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedStream_RollsBackAndLaterCompletionRecoversAttribution(bool autoInvoke)
    {
        Queue<HttpResponseMessage> replies = new([
            EventStream(Event(Grounding, reason: null, parts: [TextPart("  answer  ")])),
            EventStream(Event(Grounding, parts: [TextPart("  answer  ")]))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        await Assert.ThrowsAsync<Simulacrum.AI.SimulacrumChatException>(async () =>
        {
            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("failed"))) { }
        });
        Assert.IsEmpty(conversation.Messages);
        Assert.IsEmpty(conversation.LastTurnResponses);
        await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("recovery"))) { }
        AssertSearch(conversation.LastTurnResponses.Single());
        Assert.HasCount(2, Spans(conversation.LastTurnResponses.Single()));
        Assert.HasCount(2, conversation.Messages);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CancellationOrEarlyDisposal_DiscardsAttributionAndRecovers(bool cancel, bool autoInvoke)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Event(Grounding, parts: [TextPart("  answer  ")])));
        Queue<HttpResponseMessage> replies = new([
            new(System.Net.HttpStatusCode.OK) { Content = new StreamContent(body) },
            EventStream(Event(Grounding, parts: [TextPart("  answer  ")]))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        using CancellationTokenSource cancellation = new();
        await using var iterator = conversation.CompleteStreamingAsync(Chat.User("uncommitted"), cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.IsTrue(await iterator.MoveNextAsync());
        Assert.IsNull(iterator.Current.Contents.Single().Annotations);
        if (cancel)
        {
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await iterator.MoveNextAsync());
        }
        await iterator.DisposeAsync();
        Assert.IsEmpty(conversation.Messages);
        Assert.IsEmpty(conversation.LastTurnResponses);
        Assert.IsTrue(body.Disposed);
        await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("recovery"))) { }
        AssertSearch(conversation.LastTurnResponses.Single());
        Assert.HasCount(2, Spans(conversation.LastTurnResponses.Single()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FollowUp_ReplaysCommittedAnswerFragmentsAndSignaturesWithoutSearchArtifacts(bool autoInvoke)
    {
        Queue<HttpResponseMessage> replies = new([
            EventStream(Event(reason: null, parts: [TextPart("  ans", signature: "c2ln"), TextPart("hidden", true)]),
                Event(reason: null, parts: [TextPart("wer  ")]), Event(Grounding)),
            ScriptedHttpHandler.JsonResponse(Event(parts: [TextPart("ok")]))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("question"))) { }
        await conversation.CompleteAsync(Chat.User("follow up"));
        var request = System.Text.Json.Nodes.JsonNode.Parse(handler.Requests[1].Body!)!;
        var parts = request["contents"]!.AsArray().Single(c => c!["role"]!.GetValue<string>() == "model")!["parts"]!.AsArray();
        CollectionAssert.AreEqual(new[] { "  ans", "hidden", "wer  " }, parts.Select(p => p!["text"]!.GetValue<string>()).ToArray());
        Assert.AreEqual("c2ln", parts[0]!["thoughtSignature"]!.GetValue<string>());
        Assert.AreEqual("  answer  ", conversation.Messages[1].Text);
        Assert.HasCount(4, Spans(new(conversation.Messages[1])));
        Assert.HasCount(2, handler.Requests);
    }
}
