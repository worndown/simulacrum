using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Extensions;

namespace Llama.Tests
{
    [TestClass]
    [TestCategory("NativeIntegration")]
    public abstract class GetStreamingResponseTests
    {
        protected abstract IChatClient Client { get; }

        [TestMethod]
        public async Task ReturnsAssistantResponseForConversationHistory()
        {
            List<ChatMessage> history =
            [
                new(ChatRole.System, "You are a personal assistant called Bob. Answer briefly."),
                new(ChatRole.User, "Who are you?"),
                new(ChatRole.Assistant,
                [
                    new TextReasoningContent("I should introduce myself as Bob."),
                    new TextContent("I'm Bob, your personal assistant.")
                ]),
                new(ChatRole.User, "Hello, Bob! How old are you? Answer in one sentence.")
            ];
            List<ChatResponseUpdate> updates = await CollectAsync(this.Client, history);
            ChatResponse response = AssertResponse(updates);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.IsNotEmpty(response.Text);
            Assert.IsGreaterThan(1, updates.Count(u => u.Contents.Any(c => c is TextContent or TextReasoningContent)));
        }

        [TestMethod]
        public async Task SeededRequestsAreRepeatableAndMatchNonStreamingResponse()
        {
            ChatMessage[] messages = [new(ChatRole.User, "Write one short sentence about clouds.")];
            ChatOptions options = new() { Seed = 42, MaxOutputTokens = 256 };
            ChatResponse expected = await this.Client.GetResponseAsync(messages, options);
            ChatResponse first = AssertResponse(await CollectAsync(this.Client, messages, options));
            ChatResponse second = AssertResponse(await CollectAsync(this.Client, messages, options));
            foreach (ChatResponse actual in new[] { first, second })
            {
                Assert.AreEqual(expected.Text, actual.Text);
                Assert.AreEqual(expected.Messages[0].ReasoningText, actual.Messages[0].ReasoningText);
                Assert.AreEqual(expected.Messages[0].RawRepresentation, actual.Messages[0].AdditionalProperties![LlamaConverter.RawResponseProperty]);
                Assert.AreEqual(expected.FinishReason, actual.FinishReason);
                Assert.AreEqual(expected.Usage!.InputTokenCount, actual.Usage!.InputTokenCount);
                Assert.AreEqual(expected.Usage.OutputTokenCount, actual.Usage.OutputTokenCount);
            }
            Assert.AreNotEqual(first.ResponseId, second.ResponseId);
            Assert.AreNotEqual(first.Messages[0].MessageId, second.Messages[0].MessageId);
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(3)]
        public async Task OutputLimitCountsEverySample(int maximum)
        {
            ChatResponse response = AssertResponse(await CollectAsync(this.Client,
                [new(ChatRole.User, "Write the numbers 1 through 100, one per line.")],
                new ChatOptions { MaxOutputTokens = maximum, Temperature = 0, Seed = 42 }));
            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
            Assert.AreEqual((long)maximum, response.Usage!.OutputTokenCount);
        }

        [TestMethod]
        public async Task ZeroOutputBudgetProducesEmptyResponse()
        {
            ChatResponse response = AssertResponse(await CollectAsync(this.Client,
                [new(ChatRole.System, "Answer briefly."), new(ChatRole.User, "Hello")],
                new ChatOptions { Instructions = "You are helpful.", MaxOutputTokens = 0 }));
            Assert.AreEqual(string.Empty, response.Text);
            Assert.AreEqual(string.Empty, response.Messages[0].ReasoningText);
            Assert.AreEqual(string.Empty, response.Messages[0].AdditionalProperties![LlamaConverter.RawResponseProperty]);
            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
            Assert.AreEqual(0L, response.Usage!.OutputTokenCount);
        }

        [TestMethod]
        public async Task GeneratedAssistantMessageCanBeUsedInHistory()
        {
            ChatOptions options = new() { MaxOutputTokens = 256, Temperature = 0 };
            ChatMessage question = new(ChatRole.User, "What is two plus two?");
            ChatResponse first = AssertResponse(await CollectAsync(this.Client, [question], options));
            ChatResponse second = AssertResponse(await CollectAsync(this.Client,
                [question, first.Messages[0], new(ChatRole.User, "Add one to that result. Answer briefly.")], options));
            Assert.IsNotEmpty((string)second.Messages[0].AdditionalProperties![LlamaConverter.RawResponseProperty]!);
            Assert.IsGreaterThan(first.Usage!.InputTokenCount ?? 0, second.Usage!.InputTokenCount ?? 0);
        }

        [TestMethod]
        public async Task StopSequencesAreExcludedFromAllUpdates()
        {
            ChatMessage[] messages = [new(ChatRole.User, "Write the numbers 1 through 100, one per line.")];
            ChatOptions options = new() { MaxOutputTokens = 128, Temperature = 0, Seed = 42 };
            ChatResponse baseline = await this.Client.GetResponseAsync(messages, options);
            string text = string.IsNullOrEmpty(baseline.Messages[0].ReasoningText) ? baseline.Text : baseline.Messages[0].ReasoningText;
            Assert.IsGreaterThanOrEqualTo(24, text.Length);
            string stop = text.Substring(8, 16);
            options.StopSequences = [stop];
            List<ChatResponseUpdate> updates = await CollectAsync(this.Client, messages, options);
            ChatResponse response = AssertResponse(updates);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            string expectedRaw = (string)baseline.Messages[0].RawRepresentation!;
            expectedRaw = expectedRaw[..expectedRaw.IndexOf(stop, StringComparison.Ordinal)];
            ChatMessage expected = LlamaConverter.ResponseToChatMessage(expectedRaw, this.Client.ModelInfo!);
            Assert.AreEqual(expectedRaw, response.Messages[0].AdditionalProperties![LlamaConverter.RawResponseProperty]);
            Assert.AreEqual(expected.Text, response.Text);
            Assert.AreEqual(expected.ReasoningText, response.Messages[0].ReasoningText);
            Assert.IsFalse(string.Concat(updates.Select(u => u.Text)).Contains(stop, StringComparison.Ordinal));
            Assert.IsFalse(string.Concat(updates.SelectMany(u => u.Contents.OfType<TextReasoningContent>()).Select(c => c.Text)).Contains(stop, StringComparison.Ordinal));
        }

        [TestMethod]
        public async Task PreCancelledRequestThrowsAndClientRemainsUsable()
        {
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => CollectAsync(this.Client,
                [new(ChatRole.User, "Hello")], cancellationToken: cancellation.Token));
            AssertResponse(await CollectAsync(this.Client, [new(ChatRole.User, "Hello")], new() { MaxOutputTokens = 0 }));
        }

        [TestMethod]
        public async Task CancellationDuringStreamingThrowsAndReleasesRequest()
        {
            using CancellationTokenSource cancellation = new();
            bool sawContent = false;
            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (ChatResponseUpdate update in this.Client.GetStreamingResponseAsync(
                    [new(ChatRole.User, "Write the numbers 1 through 100, one per line.")],
                    new ChatOptions { MaxOutputTokens = 256 }, cancellation.Token))
                {
                    Assert.IsNull(update.FinishReason);
                    if (update.Contents.Any(c => c is TextContent or TextReasoningContent))
                    {
                        sawContent = true;
                        cancellation.Cancel();
                    }
                }
            });
            Assert.IsTrue(sawContent);
            AssertResponse(await CollectAsync(this.Client, [new(ChatRole.User, "Hello")], new() { MaxOutputTokens = 0 }));
        }

        [TestMethod]
        public async Task DisposingStreamEarlyReleasesRequest()
        {
            await using (IAsyncEnumerator<ChatResponseUpdate> stream = this.Client.GetStreamingResponseAsync(
                [new(ChatRole.User, "Write the numbers 1 through 100, one per line.")],
                new ChatOptions { MaxOutputTokens = 256 }).GetAsyncEnumerator())
            {
                Assert.IsTrue(await stream.MoveNextAsync());
                Assert.IsNull(stream.Current.FinishReason);
            }
            AssertResponse(await CollectAsync(this.Client, [new(ChatRole.User, "Hello")], new() { MaxOutputTokens = 0 }));
        }

        [TestMethod]
        public async Task InvalidHistoriesAndUnsupportedOptionsAreRejected()
        {
            await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => CollectAsync(this.Client, null!));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => CollectAsync(this.Client, []));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => CollectAsync(this.Client, [new(ChatRole.Assistant, "answer")]));
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => CollectAsync(this.Client,
                [new(ChatRole.User, "Hello")], new() { MaxOutputTokens = -1 }));
            foreach (ChatOptions options in new ChatOptions[]
            {
                new() { ResponseFormat = ChatResponseFormat.Json }, new() { Reasoning = new() },
                new() { ModelId = "other-model" }
            })
                await Assert.ThrowsExactlyAsync<NotSupportedException>(() => CollectAsync(this.Client, [new(ChatRole.User, "Hello")], options));
            if (this.Client.ModelInfo!.Features.HasFlag(Features.Functions))
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => CollectAsync(this.Client, [new(ChatRole.User, "Hello")], new() { ToolMode = ChatToolMode.RequireAny }));
            else
                await Assert.ThrowsExactlyAsync<NotSupportedException>(() => CollectAsync(this.Client, [new(ChatRole.User, "Hello")], new() { ToolMode = ChatToolMode.RequireAny }));
        }

        private ChatResponse AssertResponse(List<ChatResponseUpdate> updates)
        {
            Assert.IsNotEmpty(updates);
            ChatResponseUpdate terminal = updates[^1];
            Assert.IsNotNull(terminal.FinishReason);
            Assert.HasCount(1, updates.SelectMany(u => u.Contents.OfType<UsageContent>()).ToList());
            Assert.HasCount(1, terminal.Contents.OfType<UsageContent>().ToList());
            Assert.HasCount(1, terminal.Contents);
            Assert.IsNull(terminal.MessageId);
            Assert.IsInstanceOfType<string>(terminal.RawRepresentation);
            Assert.AreEqual(terminal.RawRepresentation, terminal.AdditionalProperties![LlamaConverter.RawResponseProperty]);
            foreach (ChatResponseUpdate update in updates)
            {
                Assert.IsNotEmpty(update.Contents);
                Assert.AreEqual(ChatRole.Assistant, update.Role);
                Assert.IsNotEmpty(update.ResponseId!);
                Assert.AreEqual(terminal.ResponseId, update.ResponseId);
                Assert.AreEqual(this.Client.ModelInfo!.Id, update.ModelId);
                Assert.AreEqual(terminal.CreatedAt, update.CreatedAt);
                Assert.IsNotNull(update.CreatedAt);
                if (!ReferenceEquals(update, terminal))
                {
                    Assert.IsNull(update.FinishReason);
                    Assert.IsNull(update.RawRepresentation);
                }
            }
            ChatResponse response = updates.ToChatResponseWithRawRepresentation();
            Assert.HasCount(1, response.Messages);
            Assert.AreEqual(ChatRole.Assistant, response.Messages[0].Role);
            Assert.IsNotEmpty(response.Messages[0].MessageId!);
            Assert.IsNotNull(response.Messages[0].AdditionalProperties);
            Assert.IsInstanceOfType<string>(response.Messages[0].AdditionalProperties![LlamaConverter.RawResponseProperty]);
            Assert.AreEqual(terminal.RawRepresentation, response.Messages[0].RawRepresentation);
            Assert.AreEqual(terminal.RawRepresentation, response.Messages[0].AdditionalProperties![LlamaConverter.RawResponseProperty]);
            Assert.IsNotNull(response.Usage);
            Assert.IsGreaterThan(0L, response.Usage.InputTokenCount ?? 0);
            Assert.IsGreaterThanOrEqualTo(0L, response.Usage.OutputTokenCount ?? -1);
            Assert.AreEqual(response.Usage.InputTokenCount + response.Usage.OutputTokenCount, response.Usage.TotalTokenCount);
            Assert.AreEqual(0L, response.Usage.CachedInputTokenCount);
            Assert.IsNull(response.Usage.ReasoningTokenCount);
            Assert.IsNotNull(response.Usage.AdditionalCounts);
            Assert.IsGreaterThanOrEqualTo(0L, response.Usage.AdditionalCounts["llama.prompt_eval_tokens"]);
            Assert.IsGreaterThanOrEqualTo(0L, response.Usage.AdditionalCounts["llama.eval_calls"]);
            Assert.IsNotNull(response.AdditionalProperties);
            Assert.AreEqual(terminal.RawRepresentation, response.AdditionalProperties[LlamaConverter.RawResponseProperty]);
            foreach (string key in new[] { "llama.load_duration", "llama.prompt_eval_duration", "llama.eval_duration" })
            {
                Assert.IsInstanceOfType<TimeSpan>(response.AdditionalProperties[key]);
                Assert.IsGreaterThanOrEqualTo(TimeSpan.Zero, (TimeSpan)response.AdditionalProperties[key]!);
                Assert.IsFalse(response.Messages[0].AdditionalProperties!.ContainsKey(key));
            }
            return response;
        }

        private static async Task<List<ChatResponseUpdate>> CollectAsync(IChatClient client,
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            List<ChatResponseUpdate> updates = [];
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, options, cancellationToken))
                updates.Add(update);
            return updates;
        }
    }
}
