using Microsoft.Extensions.AI;
using Simulacrum.AI.Extensions;

namespace Simulacrum.AI.Core.Tests
{
    /// <summary>
    /// Unit tests for the Extensions class.
    /// </summary>
    [TestClass]
    public sealed class ExtensionsTests
    {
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
                ModelPublishers.OpenAI,
                "gpt-5",
                "GPT-5",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text);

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
