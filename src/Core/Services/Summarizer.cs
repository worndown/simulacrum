using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Services
{
    /// <summary>
    /// Summarizes text.
    /// </summary>
    internal sealed  class Summarizer : ISummarizer
    {
        private const string SystemPrompt = "Your task is to read one or more chat messages and generate a concise, one-sentence summary that captures the main topic or theme of the conversation.";
        private const string RequestPrompt = "Generate short title for user request included above. Do not enclose title in parenthesis, do not use new lines, emojis, or other formatting. Do not use any prefixes, only resulting summary.";

        private readonly IChatClient client;

        /// <summary>
        /// Initializes a new instance of the Summarizer class.
        /// </summary>
        /// <param name="client">Chat client.</param>
        public Summarizer(IChatClient client)
        {
            this.client = client;
        }

        /// <summary>
        /// Generates conversation name from user message.
        /// </summary>
        /// <param name="userMessage">User message to summarize.</param>
        /// <returns>Generated conversation name.</returns>
        public async Task<SummaryResponse<string>> GenerateConversationNameAsync(ChatMessage userMessage)
        {
            // IMPORTANT: The user message, in addition to prompt, might contain additional content (attached files, for example).
            // We only want to summarize user prompt, not the content, which will be processed during chat completion.
            // Clone user message and remove any additional content, if present, before generating conversation name.
            if (userMessage.Contents.Any(content => content is not TextContent))
            {
                userMessage = new ChatMessage(userMessage.Role, userMessage.Contents.Where(content => content is TextContent).ToList());
            }

            List<ChatMessage> messages =
            [
                userMessage,
                new ChatMessage(ChatRole.User, RequestPrompt)
            ];

            ChatOptions options = new ChatOptions
            {
                Instructions = SystemPrompt
            };

            options.Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low };

            IModelInfo modelInfo = ((ChatClientBase)this.client).ModelInfo;
            ChatClientMetadata? clientMetadata = this.client.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata;

            using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                try
                {
                    ChatResponse response = await this.client.GetResponseAsync(messages, options, cts.Token).ConfigureAwait(false);
                    ChatMessage? message = response.Messages.FirstOrDefault(m => m.Role.Equals(ChatRole.Assistant));
                    if (message is not null)
                    {
                        return new SummaryResponse<string>(
                            message.Text,
                            new UsageDetails
                            {
                                InputTokenCount = response.Usage?.InputTokenCount ?? 0,
                                OutputTokenCount = response.Usage?.OutputTokenCount ?? 0,
                                TotalTokenCount = response.Usage?.TotalTokenCount ?? 0
                            },
                            modelInfo, clientMetadata);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }

            return new SummaryResponse<string>(
                $"New conversation {DateTime.Now:T}",
                new UsageDetails { InputTokenCount = 0, OutputTokenCount = 0, TotalTokenCount = 0 },
                modelInfo, clientMetadata);
        }
    }
}