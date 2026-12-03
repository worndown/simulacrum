using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.AnthropicStreamTestSupport;
using Responses = Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationStreamingTests
    {
        [TestMethod]
        [DataRow(0)]
        [DataRow(1)]
        [DataRow(2)]
        [DataRow(3)]
        [DataRow(4)]
        [DataRow(5)]
        [DataRow(6)]
        [DataRow(7)]
        [DataRow(8)]
        [DataRow(9)]
        public async Task OpenAIResponsesPrematureEof_PreservesPriorTurnAndDeliveredUpdatesThenRecovers(int stage)
        {
            Queue<string> streams = new([Responses.CompleteStream("baseline answer"), Responses.PrematureStream(stage),
                Responses.CompleteStream("recovered answer")]);
            using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(Responses.SseResponse(streams.Dequeue())));
            using HttpClient http = new(handler);
            using var client = Responses.Client(http);
            FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Conversation conversation = new(client, time);
            time.Advance(TimeSpan.FromMinutes(1));
            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("baseline question"))) { }
            ChatMessage[] priorMessages = conversation.Messages.ToArray();
            IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
            DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
            DateTimeOffset createdAt = conversation.CreatedAt;
            Assert.HasCount(2, priorMessages);
            Assert.HasCount(1, priorResponses);
            Assert.AreEqual("baseline answer", priorResponses[0].Text);
            Assert.AreEqual(ChatFinishReason.Stop, priorResponses[0].FinishReason);
            Assert.AreEqual(12L, priorResponses[0].Usage!.TotalTokenCount);
            List<ChatResponseUpdate> partial = [];
            time.Advance(TimeSpan.FromMinutes(1));

            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Responses.Collect(
                conversation.CompleteStreamingAsync(Chat.User("interrupted question")), partial));

            Responses.AssertPrematureEof(failure, client.ModelInfo);
            Responses.AssertPrematureUpdates(partial, stage);
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
            Assert.AreEqual(createdAt, conversation.CreatedAt);
            Assert.HasCount(2, handler.Requests);

            time.Advance(TimeSpan.FromMinutes(1));
            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("recovery question"))) { }

            Assert.HasCount(4, conversation.Messages);
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
            Assert.AreEqual("recovered answer", conversation.Messages[^1].Text);
            Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
            Assert.AreNotSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
            Assert.AreEqual(createdAt, conversation.CreatedAt);
            Assert.HasCount(3, handler.Requests);
            string request = handler.Requests[2].Body!;
            StringAssert.Contains(request, "baseline question");
            StringAssert.Contains(request, "baseline answer");
            StringAssert.Contains(request, "recovery question");
            foreach (string interrupted in new[] { "interrupted question", "partial", "thinking", "declined", "function_call", "search_call" })
                Assert.IsFalse(request.Contains(interrupted, StringComparison.Ordinal), $"Recovery must exclude {interrupted}.");
            Assert.IsEmpty(streams);
        }

        [TestMethod]
        [DataRow("response.failed", false)]
        [DataRow("error", false)]
        [DataRow("response.failed", true)]
        [DataRow("error", true)]
        public async Task OpenAIResponsesFailure_RetainsCallerUpdatesRollsBackLaterTurnAndAllowsRecovery(string eventType, bool afterCompletion)
        {
            string failureEvent = eventType == "error" ? Responses.ErrorEvent()
                : Responses.ResponseEvent(eventType, Responses.Envelope("failed", Responses.Error()));
            string failedStream = Responses.Prefix("failed partial answer") + Responses.Sse(afterCompletion
                ? Responses.ResponseEvent("response.completed", Responses.Envelope())
                : Responses.ItemDone(Responses.FunctionCall)) + Responses.Sse(failureEvent);
            Queue<string> streams = new([Responses.CompleteStream("baseline answer"), failedStream, Responses.CompleteStream("recovered answer")]);
            using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(Responses.SseResponse(streams.Dequeue())));
            using HttpClient http = new(handler);
            using var client = Responses.Client(http);
            FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Conversation conversation = new(client, time);
            time.Advance(TimeSpan.FromMinutes(1));
            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("baseline question"))) { }
            ChatMessage[] priorMessages = conversation.Messages.ToArray();
            IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
            DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
            Assert.HasCount(2, priorMessages);
            Assert.AreEqual("baseline answer", priorResponses.Single().Text);
            List<ChatResponseUpdate> partial = [];
            time.Advance(TimeSpan.FromMinutes(1));

            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Responses.Collect(
                conversation.CompleteStreamingAsync(Chat.User("failed question")), partial));

            Responses.AssertFailure(failure, client.ModelInfo);
            Assert.AreEqual("failed partial answer", string.Concat(partial.Select(update => update.Text)));
            Assert.AreEqual("thinking", string.Concat(partial.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text)));
            Assert.IsEmpty(partial.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
            if (afterCompletion) Assert.AreEqual(ChatFinishReason.Stop, partial[^1].FinishReason);
            else Responses.AssertPartialUpdates(partial, "failed partial answer");
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
            Assert.HasCount(2, handler.Requests);
            time.Advance(TimeSpan.FromMinutes(1));

            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("recovery question"))) { }

            Assert.HasCount(4, conversation.Messages);
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
            Assert.AreEqual("recovered answer", conversation.Messages[^1].Text);
            Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
            Assert.AreNotSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
            Assert.HasCount(3, handler.Requests);
            string request = handler.Requests[2].Body!;
            StringAssert.Contains(request, "baseline question");
            StringAssert.Contains(request, "baseline answer");
            StringAssert.Contains(request, "recovery question");
            Assert.IsFalse(request.Contains("failed question", StringComparison.Ordinal));
            Assert.IsFalse(request.Contains("failed partial answer", StringComparison.Ordinal));
            Assert.IsFalse(request.Contains("thinking", StringComparison.Ordinal));
            Assert.IsFalse(request.Contains("function_call", StringComparison.Ordinal));
            Assert.IsEmpty(streams);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(1)]
        [DataRow(2)]
        [DataRow(3)]
        [DataRow(4)]
        [DataRow(5)]
        public async Task AnthropicPrematureEof_RollsBackLaterTurnAndAllowsRecovery(int stage)
        {
            Queue<string> streams = new([CompleteStream("baseline answer"), IncompleteStream(stage), CompleteStream("recovered answer")]);
            using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
            using var client = ChatClient(handler);
            FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Conversation conversation = new(client, time);
            time.Advance(TimeSpan.FromMinutes(1));
            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("baseline question"))) { }
            ChatMessage[] priorMessages = conversation.Messages.ToArray();
            IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
            DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
            Assert.HasCount(2, priorMessages);
            Assert.HasCount(1, priorResponses);
            Assert.AreEqual("baseline answer", priorResponses[0].Text);
            Assert.AreEqual("end_turn", priorResponses[0].AdditionalProperties!["anthropic.stop_reason"]);
            List<ChatResponseUpdate> partial = [];
            time.Advance(TimeSpan.FromMinutes(1));

            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(
                conversation.CompleteStreamingAsync(Chat.User("interrupted question")), partial));

            AssertPrematureEof(failure, client.ModelInfo);
            AssertPartialUpdates(partial, stage >= 3 ? "partial" : "");
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
            Assert.HasCount(2, handler.Requests);

            time.Advance(TimeSpan.FromMinutes(1));
            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("recovery question"))) { }

            Assert.HasCount(4, conversation.Messages);
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
            Assert.AreEqual("recovered answer", conversation.Messages[^1].Text);
            Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
            Assert.AreNotSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
            Assert.HasCount(3, handler.Requests);
            string request = handler.Requests[2].Body!;
            StringAssert.Contains(request, "baseline question");
            StringAssert.Contains(request, "baseline answer");
            StringAssert.Contains(request, "recovery question");
            Assert.IsFalse(request.Contains("interrupted question", StringComparison.Ordinal));
            Assert.IsFalse(request.Contains("partial", StringComparison.Ordinal));
            Assert.IsEmpty(streams);
        }

        [TestMethod]
        [DataRow("model_context_window_exceeded", "length")]
        [DataRow("pause_turn", "pause_turn")]
        public async Task CompleteStreamingAsync_PreservesStopReasonWithoutAutomaticContinuation(
            string nativeReason, string finishReason)
        {
            DateTimeOffset createdAt = DateTimeOffset.UtcNow;
            ChatResponseUpdate terminal = new(ChatRole.Assistant,
                [new UsageContent(new() { InputTokenCount = 10, OutputTokenCount = 2 })])
            {
                ResponseId = "r1", ModelId = "test-model", CreatedAt = createdAt,
                FinishReason = new ChatFinishReason(finishReason),
                AdditionalProperties = new() { ["anthropic.stop_reason"] = nativeReason }
            };
            FakeChatClient client = new FakeChatClient().StreamWith(
                new ChatResponseUpdate(ChatRole.Assistant, "partial answer")
                { ResponseId = "r1", ModelId = "test-model", CreatedAt = createdAt }, terminal);
            Conversation conversation = new(client) { AutoInvokeTools = true };
            List<ChatResponseUpdate> collected = [];

            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(Chat.User("question")))
                collected.Add(update);

            Assert.HasCount(2, collected);
            Assert.AreSame(terminal, collected[^1]);
            Assert.AreEqual(1, client.CallCount, "Neither truncation nor pause should automatically continue the turn.");
            Assert.HasCount(1, conversation.LastTurnResponses);
            ChatResponse response = conversation.LastTurnResponses[0];
            Assert.AreEqual(new ChatFinishReason(finishReason), response.FinishReason);
            Assert.AreEqual(nativeReason, response.AdditionalProperties!["anthropic.stop_reason"]);
            Assert.AreEqual("partial answer", response.Text);
            Assert.AreEqual("r1", response.ResponseId);
            Assert.AreEqual("test-model", response.ModelId);
            Assert.AreEqual(createdAt, response.CreatedAt);
            Assert.AreEqual(10L, response.Usage!.InputTokenCount);
            Assert.AreEqual(2L, response.Usage.OutputTokenCount);
            Assert.HasCount(2, conversation.Messages);
            Assert.AreSame(response.Messages[0], conversation.Messages[1]);
            Assert.AreNotEqual(true, conversation.Messages[1].AdditionalProperties?.ContainsKey("anthropic.stop_reason"));
        }

        [TestMethod]
        [DataRow("<think>reason</think>answer")]
        [DataRow("<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>final<|message|>answer")]
        public async Task CompleteStreamingAsync_PreservesCompletedRawDataForNextTurn(string raw)
        {
            ChatResponseUpdate terminal = new(ChatRole.Assistant, [new UsageContent(new() { InputTokenCount = 100, OutputTokenCount = 3 })])
            {
                ResponseId = "r1", FinishReason = ChatFinishReason.Stop, RawRepresentation = raw,
                AdditionalProperties = new()
                {
                    ["llama.raw_response"] = raw,
                    ["llama.eval_duration"] = TimeSpan.FromMilliseconds(4)
                }
            };
            FakeChatClient client = new FakeChatClient().StreamWith(
                new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent("reason")]) { MessageId = "m1" },
                new ChatResponseUpdate(ChatRole.Assistant, "answer") { MessageId = "m1" }, terminal)
                .StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "next answer") { MessageId = "m2" });
            Conversation conversation = new(client);
            List<ChatResponseUpdate> collected = [];
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(Chat.User("question"))) collected.Add(update);

            Assert.HasCount(3, collected);
            Assert.AreSame(terminal, collected[^1]);
            Assert.IsTrue(collected.All(u => u.Contents.Count > 0));
            ChatMessage assistant = conversation.Messages[1];
            Assert.AreEqual("answer", assistant.Text);
            Assert.AreEqual("reason", assistant.ReasoningText);
            Assert.AreEqual(raw, assistant.RawRepresentation);
            Assert.AreEqual(raw, assistant.AdditionalProperties!["llama.raw_response"]);
            Assert.IsFalse(assistant.AdditionalProperties.ContainsKey("llama.eval_duration"));

            await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(Chat.User("follow up"))) { }
            Assert.AreEqual(raw, client.Calls[1][1].RawRepresentation);
            Assert.AreEqual(raw, client.Calls[1][1].AdditionalProperties!["llama.raw_response"]);
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_YieldsUpdatesAndAppendsReassembledMessage()
        {
            var updates = new[]
            {
                new ChatResponseUpdate(ChatRole.Assistant, "Hel") { MessageId = "m1" },
                new ChatResponseUpdate(ChatRole.Assistant, "lo") { MessageId = "m1" },
            };
            var client = new FakeChatClient().StreamWith(updates);
            var conversation = new Conversation(client);

            var collected = new List<ChatResponseUpdate>();
            await foreach (var update in conversation.CompleteStreamingAsync(Chat.User("hi")))
            {
                collected.Add(update);
            }

            Assert.HasCount(2, collected);
            Assert.HasCount(2, conversation.Messages); // user + reassembled assistant
            Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
            Assert.AreEqual("Hello", conversation.Messages[1].Text);
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_ToolCallsSurfacedNotInvoked_EvenWhenAutoInvokeOn()
        {
            var invoked = 0;
            var tool = AIFunctionFactory.Create(() =>
            {
                invoked++;
                return "x";
            }, "echo");
            var updates = new[]
            {
                new ChatResponseUpdate(
                    ChatRole.Assistant,
                    new List<AIContent> { new FunctionCallContent("c1", "echo", new Dictionary<string, object?>()) })
                {
                    MessageId = "m1",
                },
            };
            var client = new FakeChatClient().StreamWith(updates);
            var conversation = new Conversation(client) { AutoInvokeTools = true };

            await foreach (var _ in conversation.CompleteStreamingAsync(Chat.User("hi"), Tools.With(tool)))
            {
            }

            Assert.AreEqual(0, invoked, "Streaming always uses manual tool mode; tools must not be invoked.");
            Assert.IsTrue(conversation.Messages[1].Contents.OfType<FunctionCallContent>().Any());
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_MidStreamFailure_DiscardsPartialAndRollsBack()
        {
            var updates = new[] { new ChatResponseUpdate(ChatRole.Assistant, "partial") { MessageId = "m1" } };
            var client = new FakeChatClient().StreamThenThrow(updates, new InvalidOperationException("boom"));
            var conversation = new Conversation(client);

            var collected = new List<ChatResponseUpdate>();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            {
                await foreach (var update in conversation.CompleteStreamingAsync(Chat.User("hi")))
                {
                    collected.Add(update);
                }
            });

            Assert.HasCount(1, collected); // the partial update was observed
            Assert.IsEmpty(conversation.Messages); // nothing appended, user rolled back
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_StreamSetupThrows_RollsBackUserMessage()
        {
            var client = new FakeChatClient();
            var conversation = new Conversation(client);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            {
                await foreach (var _ in conversation.CompleteStreamingAsync(Chat.User("hi")))
                {
                }
            });

            Assert.IsEmpty(conversation.Messages);
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_Cancelled_RollsBackAndSurfacesCancellation()
        {
            var updates = new[]
            {
                new ChatResponseUpdate(ChatRole.Assistant, "a") { MessageId = "m1" },
                new ChatResponseUpdate(ChatRole.Assistant, "b") { MessageId = "m1" },
            };
            var client = new FakeChatClient().StreamWith(updates);
            var conversation = new Conversation(client);
            using var cts = new CancellationTokenSource();

            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var update in conversation.CompleteStreamingAsync(Chat.User("hi"), null, cts.Token))
                {
                    cts.Cancel(); // cancel after the first update
                }
            });

            Assert.IsEmpty(conversation.Messages);
        }
    }
}
