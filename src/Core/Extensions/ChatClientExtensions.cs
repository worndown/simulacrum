namespace Simulacrum.AI.Extensions;

using Microsoft.Extensions.AI;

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