using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationManualModeTests
    {
        [TestMethod]
        public async Task CompleteAsync_ManualMode_ReturnsToolCallWithoutInvoking()
        {
            var invoked = 0;
            var tool = AIFunctionFactory.Create(() =>
            {
                invoked++;
                return "x";
            }, "echo");
            var client = new FakeChatClient().RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c1")));
            var conversation = new Conversation(client) { AutoInvokeTools = false };

            var responses = await conversation.CompleteAsync(Chat.User("hi"), Tools.With(tool));

            Assert.HasCount(1, responses);
            Assert.AreEqual(1, client.CallCount, "Manual mode performs a single model call.");
            Assert.AreEqual(0, invoked);
            Assert.HasCount(2, conversation.Messages); // user + assistant(call)
            Assert.IsTrue(conversation.Messages[1].Contents.OfType<FunctionCallContent>().Any());
        }

        [TestMethod]
        public async Task CompleteAsync_ManualContinuation_FeedsToolResultsBackViaCompleteAsync()
        {
            var tool = AIFunctionFactory.Create((string value) => value, "echo");
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c1")));
            var conversation = new Conversation(client) { AutoInvokeTools = false };

            await conversation.CompleteAsync(Chat.User("hi"), Tools.With(tool));

            // Caller invoked the tool itself and feeds the result back through CompleteAsync.
            client.RespondWith(Chat.AssistantText("final"));
            var toolResult = new ChatMessage(
                ChatRole.Tool,
                new List<AIContent> { new FunctionResultContent("c1", "x") });

            var responses = await conversation.CompleteAsync(toolResult, Tools.With(tool));

            Assert.HasCount(1, responses);

            // user, assistant(call), tool(result), assistant(final)
            Assert.HasCount(4, conversation.Messages);
            Assert.AreEqual(ChatRole.Tool, conversation.Messages[2].Role);
            Assert.AreEqual("final", conversation.Messages[^1].Text);
        }
    }
}