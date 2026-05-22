using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Tests
{
    /// <summary>
    /// Unit tests for the Extensions class.
    /// </summary>
    [TestClass]
    public sealed class ExtensionsTests
    {
        [TestMethod]
        public void ChatMessageIsReasoning_WhenUnset_ReturnsFalse_AndSetterInitializesAdditionalProperties()
        {
            // Arrange
            ChatMessage message = new(ChatRole.User, "hello");

            // Act
            bool initialValue = message.IsReasoning;
            message.IsReasoning = true;

            // Assert
            Assert.IsFalse(initialValue);
            Assert.IsNotNull(message.AdditionalProperties);
            Assert.AreEqual(1, message.AdditionalProperties.Count);
            Assert.IsTrue(message.IsReasoning);
        }

        [TestMethod]
        public void ChatMessageIsReasoning_WhenSetTwice_UpdatesExistingEntry()
        {
            // Arrange
            ChatMessage message = new(ChatRole.User, "hello");
            message.IsReasoning = true;

            // Act
            message.IsReasoning = false;

            // Assert
            Assert.IsNotNull(message.AdditionalProperties);
            Assert.AreEqual(1, message.AdditionalProperties.Count);
            Assert.IsFalse(message.IsReasoning);
        }

        [TestMethod]
        public void ChatClientModelInfo_ReturnsModelInfoOnlyForChatClientBaseDerivedImplementation()
        {
            // Arrange
            ModelInfo modelInfo = CreateModelInfo();
            IChatClient baseDerivedClient = new TestChatClient(modelInfo);
            IChatClient plainClient = new PlainChatClient();

            // Act
            IModelInfo? baseDerivedResult = baseDerivedClient.ModelInfo;
            IModelInfo? plainResult = plainClient.ModelInfo;

            // Assert
            Assert.AreSame(modelInfo, baseDerivedResult);
            Assert.IsNull(plainResult);
        }

        private static ModelInfo CreateModelInfo() =>
            new(
                Provider.OpenAI,
                "gpt-5",
                "GPT-5",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text,
                HostedTools.None);

        private sealed class TestChatClient : ChatClientBase, IChatClient
        {
            public TestChatClient(IModelInfo modelInfo)
                : base(modelInfo)
            {
            }

            public Task<ChatResponse> GetResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();

            public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }

        private sealed class PlainChatClient : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();

            public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }
    }
}
