using Microsoft.Extensions.AI;

namespace Llama.Tests
{
    [TestClass]
    [TestCategory("NativeIntegration")]
    public abstract class GetResponseTests
    {
        protected abstract IChatClient Client { get; }

        [TestMethod]
        public async Task ConversationHistory_ReturnsAssistantResponse()
        {
            IChatClient chatClient = this.Client;

            List<ChatMessage> history =
            [
                new ChatMessage(ChatRole.System, "You are my personal assistant called Bob. You always provide accurate information and follow my instructions."),
                new ChatMessage(ChatRole.User, "Who are you?"),
                new ChatMessage(ChatRole.Assistant,
                [
                    new TextReasoningContent("The user is asking who I am. Based on my system prompt, I am Bob, their personal assistant. I should introduce myself as Bob in a friendly, concise way."),
                    new TextContent("Hi there! I'm Bob, your personal assistant. I'm here to help you with whatever you need — whether that's answering questions, brainstorming ideas, drafting text, working through problems, or just having a conversation. What can I help you with today?")
                ]),

                new ChatMessage(ChatRole.User, "Hello, Bob! How old are you?")
            ];

            ChatResponse response = await chatClient.GetResponseAsync(history, options: null);
            Assert.IsNotNull(response.ResponseId);
            Assert.IsNotNull(response.CreatedAt);
            Assert.IsNotNull(response.ModelId);

            Assert.HasCount(1, response.Messages);
            Assert.IsNotEmpty(response.Messages[0].Contents);
            TextContent? tc = response.Messages[0].Contents.FirstOrDefault(x => x is TextContent) as TextContent;
            Assert.IsNotNull(tc);
            Assert.IsFalse(string.IsNullOrEmpty(tc.Text));

            Assert.IsNotNull(response.Usage);
            Assert.IsNotNull(response.Usage.InputTokenCount);
            Assert.IsGreaterThan(0, response.Usage.InputTokenCount ?? 0);
            Assert.IsNotNull(response.Usage.OutputTokenCount);
            Assert.IsGreaterThan(0, response.Usage.OutputTokenCount ?? 0);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.AreEqual(response.Usage.InputTokenCount + response.Usage.OutputTokenCount, response.Usage.TotalTokenCount);
            Assert.AreEqual(0L, response.Usage.CachedInputTokenCount);
            Assert.IsNotNull(response.Usage.AdditionalCounts);
            Assert.IsGreaterThanOrEqualTo(0L, response.Usage.AdditionalCounts["llama.prompt_eval_tokens"]);
            Assert.IsNotNull(response.AdditionalProperties);
            Assert.IsInstanceOfType<TimeSpan>(response.AdditionalProperties["llama.prompt_eval_duration"]);
            Assert.IsInstanceOfType<TimeSpan>(response.AdditionalProperties["llama.eval_duration"]);
        }

        [TestMethod]
        public async Task OutputLimit_CountsOneSample()
        {
            ChatResponse response = await this.Client.GetResponseAsync(
                [new ChatMessage(ChatRole.User, "Write the numbers 1 through 100, one per line.")],
                new ChatOptions { MaxOutputTokens = 1, Temperature = 0, Seed = 42 });
            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
            Assert.AreEqual(1L, response.Usage!.OutputTokenCount);
            Assert.AreEqual(response.Usage.InputTokenCount + 1, response.Usage.TotalTokenCount);
        }

        [TestMethod]
        public async Task ZeroOutputBudget_ProducesEmptyResponse()
        {
            ChatResponse response = await this.Client.GetResponseAsync(
                [new ChatMessage(ChatRole.System, "Answer briefly."), new ChatMessage(ChatRole.User, "Hello")],
                new ChatOptions { Instructions = "You are helpful.", MaxOutputTokens = 0 });
            Assert.AreEqual(string.Empty, response.Text);
            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
            Assert.AreEqual(0L, response.Usage!.OutputTokenCount);
            Assert.IsGreaterThan(0L, response.Usage.InputTokenCount ?? 0);
        }

        [TestMethod]
        public async Task SeededRequests_AreRepeatableAndIndependent()
        {
            ChatMessage[] messages = [new(ChatRole.User, "Write a short sentence about clouds.")];
            ChatOptions options = new() { Seed = 42 };
            ChatResponse first = await this.Client.GetResponseAsync(messages, options);
            ChatResponse second = await this.Client.GetResponseAsync(messages, options);
            Assert.AreEqual(first.Messages[0].RawRepresentation, second.Messages[0].RawRepresentation);
            Assert.AreEqual(first.Usage!.InputTokenCount, second.Usage!.InputTokenCount);
            Assert.AreEqual(first.Usage.OutputTokenCount, second.Usage.OutputTokenCount);
            Assert.AreEqual(0L, second.Usage.CachedInputTokenCount);
        }

        [TestMethod]
        public async Task GeneratedAssistantMessage_CanBeReplayedInHistory()
        {
            ChatMessage question = new(ChatRole.User, "What is two plus two?");
            ChatResponse first = await this.Client.GetResponseAsync([question], new ChatOptions { MaxOutputTokens = 256, Temperature = 0 });
            ChatResponse second = await this.Client.GetResponseAsync(
                [question, first.Messages[0], new ChatMessage(ChatRole.User, "Add one to that result. Answer briefly.")],
                new ChatOptions { MaxOutputTokens = 256, Temperature = 0 });
            Assert.IsFalse(string.IsNullOrEmpty(second.Messages[0].RawRepresentation as string));
            Assert.IsGreaterThan(first.Usage!.InputTokenCount ?? 0, second.Usage!.InputTokenCount ?? 0);
        }
    }
}
