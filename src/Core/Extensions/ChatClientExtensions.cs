using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Services;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Core.Extensions;

/// <summary>
/// Provides extension members for retrieving client metadata and creating summarizers.
/// </summary>
public static class ChatClientExtensions
{
    extension(IChatClient chatClient)
    {
        /// <summary>
        /// Creates a summarizer with application-supplied options, including any required token budget.
        /// </summary>
        /// <remarks>
        /// Use this method instead of assuming an ISummarizer service is available. Messages requests require
        /// an explicit ChatOptions.MaxOutputTokens value, including for title generation.
        /// </remarks>
        public ISummarizer CreateSummarizer(ChatOptions? options = null) => new Summarizer(chatClient, options);

        /// <summary>
        /// Gets optional model metadata supplied by the client.
        /// </summary>
        public ModelInfo? ModelInfo
        {
            get
            {
                return chatClient.GetService(typeof(ModelInfo)) as ModelInfo ?? (chatClient as ChatClientBase)?.ModelInfo;
            }
        }
    }
}
