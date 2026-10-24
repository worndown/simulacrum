using Microsoft.Extensions.AI;

namespace Simulacrum.AI
{
    /// <summary>
    /// AI provider interface.
    /// </summary>
    public interface IAIProvider : IDisposable
    {
        /// <summary>
        /// Gets provider type.
        /// </summary>
        Provider Type { get; }

        /// <summary>
        /// Gets list of supported models.
        /// </summary>
        IReadOnlyList<IModelInfo> SupportedModels { get; }

        /// <summary>
        /// Creates a chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Ready to use instance of IChatClient.</returns>
        IChatClient GetChatClient(IModelInfo modelInfo);

        /// <summary>
        /// Creates a chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <param name="deploymentName">Model deployment name.</param>
        /// <returns>Ready to use instance of IChatClient.</returns>
        IChatClient GetChatClient(IModelInfo modelInfo, string deploymentName);

        /// <summary>
        /// Creates a chat client for the specified model with the specified context size, and GPU offload layer count.
        /// </summary>
        /// <param name="modelInfo">Model information used to configure the chat client.</param>
        /// <param name="contextSize">Maximum number of tokens for the chat context.</param>
        /// <returns>Ready to use instance of IChatClient.</returns>
        /// <remarks>
        /// This method is intended for local LLaMA models only, and will throw an exception if used with other providers.
        /// </remarks>
        IChatClient GetChatClient(IModelInfo modelInfo, int contextSize);
    }

    /// <summary>
    /// Provider types.
    /// </summary>
    public enum Provider
    {
        OpenAI,
        Azure,
        Anthropic,
        Google,
        DeepSeek,
        LLama
    }
}
