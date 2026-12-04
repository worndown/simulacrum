using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationStreamingDisposalTests
{
    [TestMethod]
    [DataRow("early")]
    [DataRow("explicit_dispose")]
    [DataRow("dispose_failure")]
    [DataRow("aggregation")]
    public async Task UnsuccessfulStreaming_RollsBackLiveViewAndDisposesProviderOnce(string failure)
    {
        int disposals = 0;
        async IAsyncEnumerable<ChatResponseUpdate> Stream()
        {
            try
            {
                yield return new(ChatRole.Assistant, [new TextContent("partial"), new FunctionCallContent("call", "echo")]);
                await Task.Yield();
                if (failure == "aggregation") yield return new(ChatRole.Assistant, "") { Contents = new UnreadableContents() };
            }
            finally
            {
                disposals++;
                if (failure == "dispose_failure") throw new IOException("disposal failed");
            }
        }
        using StreamClient client = new(Stream);
        Conversation conversation = new(client) { AutoInvokeTools = false };
        await conversation.CompleteAsync(new(ChatRole.User, "baseline"));
        async Task Run()
        {
            if (failure == "explicit_dispose")
            {
                IAsyncEnumerator<ChatResponseUpdate> enumerator = conversation.CompleteStreamingAsync(new(ChatRole.User, "discarded")).GetAsyncEnumerator();
                Assert.IsTrue(await enumerator.MoveNextAsync());
                await enumerator.DisposeAsync();
                await enumerator.DisposeAsync();
            }
            else
            {
                await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(new(ChatRole.User, "discarded")))
                    if (failure == "early") break;
            }
        }
        if (failure is "early" or "explicit_dispose") await Run();
        else await Assert.ThrowsAsync<Exception>(Run);
        Assert.AreEqual(1, disposals);
        CollectionAssert.AreEqual(new[] { "baseline", "completed" }, conversation.Messages.Select(m => m.Text).ToArray());
        Assert.AreEqual("completed", conversation.LastTurnResponses.Single().Text);
        await conversation.CompleteAsync(new(ChatRole.User, "next"));
        Assert.HasCount(4, conversation.Messages);
    }

    private sealed class StreamClient(Func<IAsyncEnumerable<ChatResponseUpdate>> stream) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "completed")));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => stream();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    // Buffering observes the update; reading its content fails only when the stream is assembled.
    private sealed class UnreadableContents : List<AIContent>, IEnumerable<AIContent>
    {
        IEnumerator<AIContent> IEnumerable<AIContent>.GetEnumerator() => throw new IOException("assembly failed");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => throw new IOException("assembly failed");
    }
}
