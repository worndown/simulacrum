using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core.Extensions;

/// <summary>
/// Provides extension members for retrieving chat client model metadata.
/// </summary>
public static class ChatClientExtensions
{
    extension(IChatClient chatClient)
    {
        /// <summary>
        /// Gets the model metadata when the chat client derives from <see cref="ChatClientBase"/>; otherwise, <see langword="null"/>.
        /// </summary>
        public IModelInfo? ModelInfo
        {
            get
            {
                if (chatClient is ChatClientBase baseClient)
                {
                    return baseClient.ModelInfo;
                }

                return null;
            }
        }
    }
}