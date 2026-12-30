using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Extensions;

namespace Simulacrum.AI.Core.Tests;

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
        ModelInfo? baseDerivedResult = baseDerivedClient.ModelInfo;
        ModelInfo? plainResult = plainClient.ModelInfo;

        // Assert
        Assert.AreSame(modelInfo, baseDerivedResult);
        Assert.IsNull(plainResult);
    }

    private static ModelInfo CreateModelInfo() =>
        new ModelInfo("gpt-5")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5",
            MaxOutputTokens = 4096,
            ContextLength = 8192,
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Capabilities = new ModelCapabilities { Chat = true, Functions = false },
            Reasoning = ReasoningCapabilities.None
        };

    private sealed class TestChatClient : ChatClientBase, IChatClient
    {
        public TestChatClient(ModelInfo modelInfo)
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