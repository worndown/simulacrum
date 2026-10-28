using Microsoft.Extensions.AI;

namespace Llama.Tests
{
    [TestClass]
    public abstract class GetResponseTests
    {
        protected abstract IChatClient Client { get; }

        [TestMethod]
        public async Task ContinueChat()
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
        }
    }
}
