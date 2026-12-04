using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class StreamingFunctionCallAccumulatorCallerTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SuccessfulStream_CallerInvokesToolAndContinuesWithCorrelatedResult(bool useConversation)
    {
        List<string> invoked = [];
        AIFunction echo = AIFunctionFactory.Create((string value) =>
        {
            invoked.Add(value);
            return "echoed:" + value;
        }, "echo");
        FunctionCallContent streamedCall = Chat.CallTool("echo", "call1",
            new Dictionary<string, object?> { ["value"] = "東京" });
        FakeChatClient fake = new FakeChatClient()
            .StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "checking") { MessageId = "m1" },
                new ChatResponseUpdate(ChatRole.Assistant, [streamedCall]) { MessageId = "m1" },
                new ChatResponseUpdate { FinishReason = ChatFinishReason.ToolCalls })
            .RespondWith(history =>
            {
                CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.Tool },
                    history.Select(message => message.Role).ToArray());
                FunctionCallContent replayedCall = history[1].Contents.OfType<FunctionCallContent>().Single();
                Assert.AreSame(streamedCall, replayedCall);
                Assert.AreEqual("checking", history[1].Text);
                FunctionResultContent result = history[2].Contents.OfType<FunctionResultContent>().Single();
                Assert.AreEqual(replayedCall.CallId, result.CallId);
                Assert.AreEqual(JsonSerializer.Serialize("echoed:東京"), JsonSerializer.Serialize(result.Result));
                CollectionAssert.AreEqual(new[] { "東京" }, invoked);
                return Chat.AssistantText("final answer");
            });
        using IChatClient client = fake;
        Conversation conversation = new(client) { AutoInvokeTools = true };
        ChatOptions options = Tools.With(echo);
        ChatMessage user = Chat.User("echo 東京");
        List<ChatMessage> messages = [user];
        List<ChatResponseUpdate> updates = [];
        StreamingFunctionCallAccumulator functions = new();
        IAsyncEnumerable<ChatResponseUpdate> stream = useConversation
            ? conversation.CompleteStreamingAsync(user, options)
            : client.GetStreamingResponseAsync(messages, options);

        await foreach (ChatResponseUpdate update in stream)
        {
            functions.Add(update);
            updates.Add(update);
            Assert.IsEmpty(invoked, "Collection must leave tool execution to the caller.");
        }

        Assert.IsEmpty(invoked);
        Assert.AreEqual(1, fake.CallCount);
        FunctionCallContent call = functions.Calls.Single();
        Assert.AreSame(streamedCall, call);
        Assert.IsFalse(call.InformationalOnly);
        Assert.IsNull(call.Exception);
        AIFunction function = options.Tools!.OfType<AIFunction>().Single(tool => tool.Name == call.Name);
        object? output = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
        ChatMessage toolResult = new(ChatRole.Tool, [new FunctionResultContent(call.CallId, output)]);
        CollectionAssert.AreEqual(new[] { "東京" }, invoked);
        Assert.AreEqual(1, fake.CallCount, "Manual invocation does not continue the model request.");

        ChatResponse final;
        if (useConversation)
        {
            final = (await conversation.CompleteAsync(toolResult, options)).Single();
            CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant },
                conversation.Messages.Select(message => message.Role).ToArray());
        }
        else
        {
            messages.AddRange(updates.ToChatResponseWithRawRepresentation().Messages);
            messages.Add(toolResult);
            final = await client.GetResponseAsync(messages, options);
        }

        Assert.AreEqual("final answer", final.Text);
        Assert.AreEqual(2, fake.CallCount);
        CollectionAssert.AreEqual(new[] { "東京" }, invoked);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task FailedOrCancelledStream_DiscardsCollectedCallsBeforeExecution(bool useConversation, bool cancel)
    {
        int invoked = 0;
        AIFunction echo = AIFunctionFactory.Create(() => { invoked++; return "result"; }, "echo");
        FunctionCallContent call = Chat.CallTool("echo", "call1");
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [call]) { MessageId = "m1" },
            new(ChatRole.Assistant, "partial") { MessageId = "m1" }
        ];
        InvalidOperationException failure = new("stream failed");
        FakeChatClient fake = cancel
            ? new FakeChatClient().StreamWith(updates)
            : new FakeChatClient().StreamThenThrow(updates, failure);
        using IChatClient client = fake;
        Conversation conversation = new(client) { AutoInvokeTools = true };
        using CancellationTokenSource cancellation = new();
        StreamingFunctionCallAccumulator? functions = new();
        StreamingFunctionCallAccumulator collected = functions;
        ChatOptions options = Tools.With(echo);
        ChatMessage user = Chat.User("echo");
        IAsyncEnumerable<ChatResponseUpdate> stream = useConversation
            ? conversation.CompleteStreamingAsync(user, options, cancellation.Token)
            : client.GetStreamingResponseAsync([user], options, cancellation.Token);

        async Task CollectThenExecuteAsync()
        {
            try
            {
                await foreach (ChatResponseUpdate update in stream.WithCancellation(cancellation.Token))
                {
                    functions!.Add(update);
                    Assert.AreEqual(0, invoked);
                    if (cancel) cancellation.Cancel();
                }

                foreach (FunctionCallContent selected in functions!.Calls)
                    await echo.InvokeAsync(new AIFunctionArguments(selected.Arguments), cancellation.Token);
            }
            catch
            {
                functions = null; // Discard the request's calls on failure or cancellation.
                throw;
            }
        }

        if (cancel)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(CollectThenExecuteAsync);
            Assert.IsTrue(cancellation.IsCancellationRequested);
        }
        else
        {
            InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(CollectThenExecuteAsync);
            Assert.AreSame(failure, actual);
        }

        Assert.AreSame(call, collected.Calls.Single(), "The call arrived before the stream failed.");
        Assert.IsNull(functions, "Failed or cancelled requests must discard their accumulator.");
        Assert.AreEqual(0, invoked);
        Assert.AreEqual(1, fake.CallCount, "No continuation should be submitted after an unsuccessful stream.");
        Assert.IsEmpty(conversation.Messages);
        Assert.IsFalse(fake.Calls.SelectMany(history => history).SelectMany(message => message.Contents)
            .OfType<FunctionResultContent>().Any());
    }
}
