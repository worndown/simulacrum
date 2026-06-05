using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationToolLoopTests
    {
        private static readonly Dictionary<string, object?> EchoArgs = new() { ["value"] = "x" };

        [TestMethod]
        public async Task CompleteAsync_AutoInvoke_RunsToolThenReturnsFinalText()
        {
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c1", EchoArgs)))
                .RespondWith(Chat.AssistantText("done"));
            var conversation = new Conversation(client);

            var responses = await conversation.CompleteAsync(Chat.User("hi"), Tools.With(Tools.Echo()));

            // One ChatResponse per model call.
            Assert.HasCount(2, responses);

            // user, assistant(call), tool(result), assistant(done)
            Assert.HasCount(4, conversation.Messages);
            Assert.AreEqual(ChatRole.Tool, conversation.Messages[2].Role);
            Assert.IsTrue(conversation.Messages[2].Contents.OfType<FunctionResultContent>().Any());
            Assert.AreEqual("done", conversation.Messages[3].Text);
        }

        [TestMethod]
        public async Task CompleteAsync_ToolThrows_CapturesErrorAndContinuesLoop()
        {
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("boom", "c1")))
                .RespondWith(Chat.AssistantText("recovered"));
            var conversation = new Conversation(client);

            var responses = await conversation.CompleteAsync(Chat.User("hi"), Tools.With(Tools.Throwing("boom", "kaboom")));

            Assert.HasCount(2, responses);
            var result = conversation.Messages[2].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual("kaboom", result.Result);
            Assert.AreEqual("recovered", conversation.Messages[3].Text);
        }

        [TestMethod]
        public async Task CompleteAsync_UnknownTool_AppendsToolNotFoundAndContinues()
        {
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("ghost", "c1")))
                .RespondWith(Chat.AssistantText("ok"));
            var conversation = new Conversation(client);

            await conversation.CompleteAsync(Chat.User("hi"), Tools.With(Tools.Echo()));

            var result = conversation.Messages[2].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual("Tool not found: ghost", result.Result);
            Assert.AreEqual("ok", conversation.Messages[3].Text);
        }

        [TestMethod]
        public async Task CompleteAsync_MaxToolRoundtripsReached_StopsWithLastAssistantIntact()
        {
            // Model keeps requesting tools; cap invocations at 2.
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c1", EchoArgs)))
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c2", EchoArgs)))
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c3", EchoArgs)));
            var conversation = new Conversation(client) { MaxToolRoundtrips = 2 };

            var responses = await conversation.CompleteAsync(Chat.User("hi"), Tools.With(Tools.Echo()));

            // 3 model calls (2 tool rounds + the final call that still has tool calls).
            Assert.HasCount(3, responses);
            Assert.AreEqual(3, client.CallCount);

            // user, asst(c1), tool, asst(c2), tool, asst(c3)
            Assert.HasCount(6, conversation.Messages);
            var last = conversation.Messages[^1];
            Assert.AreEqual(ChatRole.Assistant, last.Role);
            Assert.IsTrue(last.Contents.OfType<FunctionCallContent>().Any(), "Last assistant message (with tool calls) must remain intact.");
        }

        [TestMethod]
        public async Task CompleteAsync_MultipleToolCallsInOneResponse_InvokedSerially()
        {
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(
                    Chat.CallTool("echo", "c1", EchoArgs),
                    Chat.CallTool("echo", "c2", EchoArgs)))
                .RespondWith(Chat.AssistantText("done"));
            var conversation = new Conversation(client);

            await conversation.CompleteAsync(Chat.User("hi"), Tools.With(Tools.Echo()));

            // user, assistant(2 calls), tool(c1), tool(c2), assistant(done)
            Assert.HasCount(5, conversation.Messages);
            Assert.AreEqual(ChatRole.Tool, conversation.Messages[2].Role);
            Assert.AreEqual(ChatRole.Tool, conversation.Messages[3].Role);
        }
    }
}