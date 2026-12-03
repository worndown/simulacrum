using Microsoft.Extensions.AI;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Core.Tests.Services
{
    [TestClass]
    public sealed class SummarizerTests
    {
        private const string ExpectedSystemPrompt = "Your task is to read one or more chat messages and generate a concise, one-sentence summary that captures the main topic or theme of the conversation.";
        private const string ExpectedRequestPrompt = "Generate short title for user request included above. Do not enclose title in parenthesis, do not use new lines, emojis, or other formatting. Do not use any prefixes, only resulting summary.";

        [TestMethod]
        public async Task GenerateConversationNameAsync_BuildsExpectedRequest_AndMapsResponse()
        {
            // Arrange
            ModelInfo modelInfo = CreateModelInfo(ModelPublishers.OpenAI, "gpt-5");
            ChatResponse chatResponse = new(new ChatMessage(ChatRole.Assistant, "Weekend trip planning"))
            {
                Usage = new UsageDetails
                {
                    InputTokenCount = 11,
                    OutputTokenCount = 7,
                    TotalTokenCount = 18
                }
            };

            RecordingChatClient client = new(modelInfo, (_, _, cancellationToken) =>
            {
                Assert.IsTrue(cancellationToken.CanBeCanceled);
                return Task.FromResult(chatResponse);
            });

            Summarizer summarizer = new(client);
            ChatMessage userMessage = new(
                ChatRole.User,
                [
                    new TextContent("Plan a weekend trip to Seattle."),
                    new DataContent(new byte[] { 1, 2, 3 }, "application/octet-stream")
                ]);

            // Act
            SummaryResponse<string> response = await summarizer.GenerateConversationNameAsync(userMessage).ConfigureAwait(false);

            // Assert
            Assert.AreEqual(2, userMessage.Contents.Count);
            Assert.IsNotNull(client.LastMessages);
            Assert.AreEqual(2, client.LastMessages.Count);

            ChatMessage capturedUserMessage = client.LastMessages[0];
            Assert.AreEqual(ChatRole.User, capturedUserMessage.Role);
            Assert.AreEqual(1, capturedUserMessage.Contents.Count);
            Assert.AreEqual("Plan a weekend trip to Seattle.", capturedUserMessage.Text);
            Assert.IsInstanceOfType<TextContent>(capturedUserMessage.Contents[0]);

            ChatMessage requestMessage = client.LastMessages[1];
            Assert.AreEqual(ChatRole.User, requestMessage.Role);
            Assert.AreEqual(ExpectedRequestPrompt, requestMessage.Text);

            Assert.IsNotNull(client.LastOptions);
            Assert.AreEqual(ExpectedSystemPrompt, client.LastOptions.Instructions);
            Assert.IsNotNull(client.LastOptions.Reasoning);
            Assert.AreEqual(ReasoningEffort.Low, client.LastOptions.Reasoning.Effort);

            Assert.AreEqual("Weekend trip planning", response.Response);
            Assert.AreEqual(11, response.UsageDetails.InputTokenCount);
            Assert.AreEqual(7, response.UsageDetails.OutputTokenCount);
            Assert.AreEqual(18, response.UsageDetails.TotalTokenCount);
            Assert.AreSame(modelInfo, response.ModelInfo);
        }

        [TestMethod]
        public async Task GenerateConversationNameAsync_WhenAssistantMessageMissing_ReturnsFallback()
        {
            // Arrange
            ModelInfo modelInfo = CreateModelInfo(ModelPublishers.Google, "gemini-3-flash-preview");
            RecordingChatClient client = new(
                modelInfo,
                (_, _, _) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.User, "Ignored"))));

            Summarizer summarizer = new(client);

            // Act
            SummaryResponse<string> response = await summarizer.GenerateConversationNameAsync(
                new ChatMessage(ChatRole.User, "Summarize this")).ConfigureAwait(false);

            // Assert
            StringAssert.StartsWith(response.Response, "New conversation ");
            Assert.AreEqual(0, response.UsageDetails.InputTokenCount);
            Assert.AreEqual(0, response.UsageDetails.OutputTokenCount);
            Assert.AreEqual(0, response.UsageDetails.TotalTokenCount);
            Assert.AreSame(modelInfo, response.ModelInfo);
        }

        [TestMethod]
        public async Task GenerateConversationNameAsync_WhenRequestCanceled_ReturnsFallback()
        {
            // Arrange
            ModelInfo modelInfo = CreateModelInfo(ModelPublishers.Anthropic, "claude-sonnet-4-6");
            RecordingChatClient client = new(
                modelInfo,
                (_, _, _) => Task.FromException<ChatResponse>(new OperationCanceledException()));

            Summarizer summarizer = new(client);

            // Act
            SummaryResponse<string> response = await summarizer.GenerateConversationNameAsync(
                new ChatMessage(ChatRole.User, "Summarize this")).ConfigureAwait(false);

            // Assert
            StringAssert.StartsWith(response.Response, "New conversation ");
            Assert.AreEqual(0, response.UsageDetails.InputTokenCount);
            Assert.AreEqual(0, response.UsageDetails.OutputTokenCount);
            Assert.AreEqual(0, response.UsageDetails.TotalTokenCount);
            Assert.AreSame(modelInfo, response.ModelInfo);
        }

        [TestMethod]
        [DataRow(Provider.OpenAI)]
        [DataRow(Provider.Azure)]
        [DataRow(Provider.Anthropic)]
        [DataRow(Provider.Google)]
        [DataRow(Provider.DeepSeek)]
        public void ChatClientGetService_ReturnsSummarizer_ForEachProvider(Provider providerType)
        {
            // Arrange
            IModelInfo model = GetModelInfo(providerType);
            using IChatClient client = providerType switch
            {
                Provider.OpenAI => new Clients.OpenAI.Responses.OpenAIResponsesChatClient("test-key", model),
                Provider.Azure => new Clients.OpenAI.Responses.OpenAIResponsesChatClient(new Uri("https://example.openai.azure.com"), "test-key", model, Provider.Azure),
                Provider.Anthropic => new Clients.Anthropic.Messages.AnthropicMessagesChatClient("test-key", model),
                Provider.Google => new Clients.Google.Interactions.GoogleInteractionsChatClient("test-key", model),
                Provider.DeepSeek => new Clients.OpenAI.Completions.OpenAICompletionsChatClient(new Uri("https://api.deepseek.com/"), "test-key", model, Provider.DeepSeek),
                _ => throw new ArgumentOutOfRangeException(nameof(providerType))
            };

            // Act
            object? service = client.GetService(typeof(ISummarizer));

            // Assert
            Assert.IsNotNull(service);
            Assert.IsInstanceOfType<ISummarizer>(service);
        }

        private static IModelInfo GetModelInfo(Provider providerType) =>
            providerType switch
            {
                Provider.OpenAI => ModelRegistry.OpenAI.Gpt54Mini,
                Provider.Azure => ModelRegistry.OpenAI.Gpt54Mini,
                Provider.Anthropic => ModelRegistry.Anthropic.ClaudeSonnet55,
                Provider.Google => ModelRegistry.Google.Gemini38Flash,
                Provider.DeepSeek => ModelRegistry.DeepSeek.DeepSeek4Flash,
                _ => throw new ArgumentOutOfRangeException(nameof(providerType), providerType, null)
            };

        private static ModelInfo CreateModelInfo(string publisher, string id) =>
            new(
                publisher,
                id,
                id,
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text);

        private sealed class RecordingChatClient : ChatClientBase, IChatClient
        {
            private readonly Func<IReadOnlyList<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> onGetResponseAsync;

            public RecordingChatClient(
                IModelInfo modelInfo,
                Func<IReadOnlyList<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> onGetResponseAsync)
                : base(modelInfo)
            {
                this.onGetResponseAsync = onGetResponseAsync;
            }

            public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }

            public ChatOptions? LastOptions { get; private set; }

            public Task<ChatResponse> GetResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
            {
                this.LastMessages = messages.ToList();
                this.LastOptions = options;
                return this.onGetResponseAsync(this.LastMessages, options, cancellationToken);
            }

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
