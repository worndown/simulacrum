using System.Collections.Concurrent;
using System.Text.Json;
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
            List<string> invoked = [];
            AIFunction echo = AIFunctionFactory.Create((string value) =>
            {
                invoked.Add(value);
                return "echoed:" + value;
            }, "echo");
            FakeChatClient client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c1", EchoArgs)))
                .RespondWith(history =>
                {
                    FunctionResultContent result = history[^1].Contents.OfType<FunctionResultContent>().Single();
                    Assert.AreEqual("c1", result.CallId);
                    Assert.AreEqual("\"echoed:x\"", JsonSerializer.Serialize(result.Result));
                    return Chat.AssistantText("done");
                });
            Conversation conversation = new(client);

            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("hi"), Tools.With(echo));

            CollectionAssert.AreEqual(new[] { "x" }, invoked);
            Assert.HasCount(2, responses);
            Assert.AreEqual(2, client.CallCount);
            CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant },
                conversation.Messages.Select(message => message.Role).ToArray());
            FunctionResultContent saved = conversation.Messages[2].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual("c1", saved.CallId);
            Assert.AreEqual("\"echoed:x\"", JsonSerializer.Serialize(saved.Result));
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
            List<string> invoked = [];
            AIFunction echo = AIFunctionFactory.Create((string value) => { invoked.Add(value); return value; }, "echo");
            FakeChatClient client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c1", new Dictionary<string, object?> { ["value"] = "one" })))
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c2", new Dictionary<string, object?> { ["value"] = "two" })))
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c3", new Dictionary<string, object?> { ["value"] = "three" })));
            Conversation conversation = new(client) { MaxToolRoundtrips = 2 };

            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("hi"), Tools.With(echo));

            CollectionAssert.AreEqual(new[] { "one", "two" }, invoked);
            Assert.HasCount(3, responses);
            Assert.AreEqual(3, client.CallCount);
            Assert.HasCount(6, conversation.Messages);
            Assert.AreEqual(ChatRole.Assistant, conversation.Messages[^1].Role);
            FunctionCallContent last = conversation.Messages[^1].Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual("c3", last.CallId);
            Assert.AreEqual("echo", last.Name);
            Assert.AreEqual("three", last.Arguments!["value"]);
            FunctionResultContent[] results = conversation.Messages.SelectMany(message => message.Contents)
                .OfType<FunctionResultContent>().ToArray();
            CollectionAssert.AreEqual(new[] { "c1", "c2" }, results.Select(result => result.CallId).ToArray());
            CollectionAssert.AreEqual(new[] { "\"one\"", "\"two\"" },
                results.Select(result => JsonSerializer.Serialize(result.Result)).ToArray());
        }

        [TestMethod]
        public async Task CompleteAsync_MultipleToolCallsInOneResponse_InvokedSerially()
        {
            ConcurrentQueue<string> events = new();
            TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
            AIFunction echo = AIFunctionFactory.Create(async (string value, CancellationToken cancellationToken) =>
            {
                events.Enqueue("start:" + value);
                if (value == "first")
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(cancellationToken);
                }
                events.Enqueue("end:" + value);
                return value;
            }, "echo");
            FakeChatClient client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(
                    Chat.CallTool("echo", "c1", new Dictionary<string, object?> { ["value"] = "first" }),
                    Chat.CallTool("echo", "c2", new Dictionary<string, object?> { ["value"] = "second" })))
                .RespondWith(Chat.AssistantText("done"));
            Conversation conversation = new(client);

            Task<IReadOnlyList<ChatResponse>> pending = conversation.CompleteAsync(Chat.User("hi"), Tools.With(echo));
            try
            {
                await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                CollectionAssert.AreEqual(new[] { "start:first" }, events.ToArray());
                Assert.AreEqual(1, client.CallCount);
            }
            finally { releaseFirst.TrySetResult(); }
            await pending.WaitAsync(TimeSpan.FromSeconds(5));

            CollectionAssert.AreEqual(new[] { "start:first", "end:first", "start:second", "end:second" }, events.ToArray());
            Assert.HasCount(5, conversation.Messages);
            FunctionResultContent[] results = conversation.Messages.SelectMany(message => message.Contents)
                .OfType<FunctionResultContent>().ToArray();
            CollectionAssert.AreEqual(new[] { "c1", "c2" }, results.Select(result => result.CallId).ToArray());
            CollectionAssert.AreEqual(new[] { "\"first\"", "\"second\"" },
                results.Select(result => JsonSerializer.Serialize(result.Result)).ToArray());
            CollectionAssert.AreEqual(results, client.Calls[1].SelectMany(message => message.Contents)
                .OfType<FunctionResultContent>().ToArray());
            Assert.AreEqual("done", conversation.Messages[^1].Text);
        }
    }
}