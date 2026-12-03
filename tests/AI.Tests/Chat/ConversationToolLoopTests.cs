using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationToolLoopTests
    {
        private static readonly Dictionary<string, object?> EchoArgs = new() { ["value"] = "x" };

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CompleteAsync_GoogleFunctionCall_InvokesOnceAndContinuesWithOriginalCallId(bool streaming)
        {
            string initial = GoogleTestSupport.Response("""
                [{"functionCall":{"id":"gemini-call-1","name":"web_search",
                  "args":{"query":"weather","pastDays":7,"sort":"date","numResults":3}},
                  "thoughtSignature":"c2lnbmF0dXJl"}]
                """);
            string final = GoogleTestSupport.Response("""[{"text":"The weather is sunny."}]""");
            int invoked = 0;
            StreamAggregatingChatClient? adapter = null;
            StrictSearchFunction search = new(arguments =>
            {
                if (adapter is not null) Assert.IsTrue(adapter.StreamCompleted, "Tools run after the entire model stream finishes.");
                Assert.IsInstanceOfType<string>(arguments["query"]);
                Assert.AreEqual("weather", arguments["query"]);
                Assert.AreEqual(7, Convert.ToInt32(arguments["pastDays"]));
                Assert.AreEqual("date", arguments["sort"] as string);
                Assert.AreEqual(3, Convert.ToInt32(arguments["numResults"]));
                invoked++;
            });
            int requests = 0;
            using ScriptedHttpHandler handler = new((_, _) =>
            {
                if (++requests == 2) Assert.AreEqual(1, invoked, "The next model request must include a successful tool invocation.");
                string json = requests == 1 ? initial : final;
                return Task.FromResult(streaming
                    ? new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new StringContent($"data: {JsonSerializer.Serialize(JsonElement.Parse(json))}\n\n",
                            System.Text.Encoding.UTF8, "text/event-stream")
                    }
                    : ScriptedHttpHandler.JsonResponse(json));
            });
            IChatClient google = GoogleTestSupport.ChatClient(handler);
            using IChatClient client = streaming ? adapter = new(google) : google;
            Conversation conversation = new(client);

            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("Search for weather."), Tools.With(search));

            Assert.AreEqual(1, invoked);
            Assert.HasCount(2, responses);
            Assert.HasCount(2, handler.Requests);
            CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant },
                conversation.Messages.Select(message => message.Role).ToArray());
            FunctionCallContent call = conversation.Messages[1].Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual("gemini-call-1", call.CallId);
            FunctionResultContent result = conversation.Messages[2].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual(call.CallId, result.CallId);
            Assert.AreEqual("searched:weather", result.Result);
            Assert.IsNull(result.Exception);
            Assert.AreEqual("The weather is sunny.", conversation.Messages[^1].Text);
            using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
            JsonElement[] parts = request.RootElement.GetProperty("contents").EnumerateArray()
                .SelectMany(content => content.GetProperty("parts").EnumerateArray()).ToArray();
            JsonElement replayedCall = parts.Single(part => part.TryGetProperty("functionCall", out _));
            Assert.AreEqual("c2lnbmF0dXJl", replayedCall.GetProperty("thoughtSignature").GetString());
            Assert.AreEqual(call.CallId, replayedCall.GetProperty("functionCall").GetProperty("id").GetString());
            JsonElement replayedResult = parts.Single(part => part.TryGetProperty("functionResponse", out _)).GetProperty("functionResponse");
            Assert.AreEqual(call.CallId, replayedResult.GetProperty("id").GetString());
            Assert.AreEqual("web_search", replayedResult.GetProperty("name").GetString());
            Assert.AreEqual("searched:weather", replayedResult.GetProperty("response").GetProperty("result").GetString());
        }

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
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantCalls(global::Simulacrum.AI.Tests.Chat.Chat.CallTool("echo", "c1", EchoArgs)))
                .RespondWith(history =>
                {
                    FunctionResultContent result = history[^1].Contents.OfType<FunctionResultContent>().Single();
                    Assert.AreEqual("c1", result.CallId);
                    Assert.AreEqual("\"echoed:x\"", JsonSerializer.Serialize(result.Result));
                    return global::Simulacrum.AI.Tests.Chat.Chat.AssistantText("done");
                });
            Conversation conversation = new(client);

            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("hi"), Tools.With(echo));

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
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantCalls(global::Simulacrum.AI.Tests.Chat.Chat.CallTool("boom", "c1")))
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantText("recovered"));
            var conversation = new Conversation(client);

            var responses = await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("hi"), Tools.With(Tools.Throwing("boom", "kaboom")));

            Assert.HasCount(2, responses);
            var result = conversation.Messages[2].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual("kaboom", result.Result);
            Assert.AreEqual("recovered", conversation.Messages[3].Text);
        }

        [TestMethod]
        public async Task CompleteAsync_UnknownTool_AppendsToolNotFoundAndContinues()
        {
            var client = new FakeChatClient()
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantCalls(global::Simulacrum.AI.Tests.Chat.Chat.CallTool("ghost", "c1")))
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantText("ok"));
            var conversation = new Conversation(client);

            await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("hi"), Tools.With(Tools.Echo()));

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
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantCalls(global::Simulacrum.AI.Tests.Chat.Chat.CallTool("echo", "c1", new Dictionary<string, object?> { ["value"] = "one" })))
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantCalls(global::Simulacrum.AI.Tests.Chat.Chat.CallTool("echo", "c2", new Dictionary<string, object?> { ["value"] = "two" })))
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantCalls(global::Simulacrum.AI.Tests.Chat.Chat.CallTool("echo", "c3", new Dictionary<string, object?> { ["value"] = "three" })));
            Conversation conversation = new(client) { MaxToolRoundtrips = 2 };

            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("hi"), Tools.With(echo));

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
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantCalls(
                    global::Simulacrum.AI.Tests.Chat.Chat.CallTool("echo", "c1", new Dictionary<string, object?> { ["value"] = "first" }),
                    global::Simulacrum.AI.Tests.Chat.Chat.CallTool("echo", "c2", new Dictionary<string, object?> { ["value"] = "second" })))
                .RespondWith(global::Simulacrum.AI.Tests.Chat.Chat.AssistantText("done"));
            Conversation conversation = new(client);

            Task<IReadOnlyList<ChatResponse>> pending = conversation.CompleteAsync(global::Simulacrum.AI.Tests.Chat.Chat.User("hi"), Tools.With(echo));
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
        private sealed class StrictSearchFunction(Action<AIFunctionArguments> onInvoke) : AIFunction
        {
            public override string Name => "web_search";
            public override JsonElement JsonSchema => JsonElement.Parse("""{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""");

            protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
            {
                onInvoke(arguments);
                return ValueTask.FromResult<object?>("searched:" + (string)arguments["query"]!);
            }
        }

        private sealed class StreamAggregatingChatClient(IChatClient inner) : DelegatingChatClient(inner)
        {
            public bool StreamCompleted { get; private set; }

            public override async Task<ChatResponse> GetResponseAsync(
                IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            {
                this.StreamCompleted = false;
                List<ChatResponseUpdate> updates = [];
                await foreach (ChatResponseUpdate update in this.GetStreamingResponseAsync(messages, options, cancellationToken))
                {
                    updates.Add(update);
                }
                this.StreamCompleted = true;
                return updates.ToChatResponseWithRawRepresentation();
            }
        }
    }
}
