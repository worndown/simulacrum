using Microsoft.Extensions.AI;
using Simulacrum.AI;

namespace Llama.Tests
{
    [TestClass]
    public class GetResponseTests
    {
        private static IChatClient? chatClient = null;

        [ClassInitialize]
        public static void Startup(TestContext context)
        {
            chatClient = LoadModel("Llama-3.2-3B-Instruct-bf16");
        }

        [ClassCleanup]
        public static void Cleanup(TestContext context)
        {
            chatClient?.Dispose();
        }

        [TestMethod]
        public async Task ContinueChat()
        {
            Assert.IsNotNull(chatClient);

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
            Assert.AreEqual(1, response.Messages.Count);
            Assert.IsTrue(response.Messages[0].Contents.Count > 0);
            
            TextContent? tc = response.Messages[0].Contents.FirstOrDefault(x => x is TextContent) as TextContent;
            Assert.IsNotNull(tc);
            Assert.IsFalse(string.IsNullOrEmpty(tc.Text));
        }

        private static IChatClient LoadModel(string modelId)
        {
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.LLama);
            IModelInfo? modelInfo = provider.SupportedModels.FirstOrDefault(x => x.Id.Contains(modelId));
            Assert.IsNotNull(modelInfo, $"Could not find model '{modelId}'.");
            IChatClient client = provider.GetChatClient(modelInfo);
            return client;
        }
    }
}
