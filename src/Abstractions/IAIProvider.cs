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
        /// Returns list of supported models.
        /// </summary>
        IReadOnlyList<IModelInfo> SupportedModels { get; }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        IChatClient GetChatClient(IModelInfo modelInfo);

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <param name="deploymentName">Model deployment name.</param>
        /// <returns>Chat client instance.</returns>
        IChatClient GetChatClient(IModelInfo modelInfo, string deploymentName);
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
        DeepSeek
    }
}
