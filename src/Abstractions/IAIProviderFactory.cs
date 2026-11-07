namespace Simulacrum.AI
{
    /// <summary>
    /// AI provider factory.
    /// </summary>
    public interface IAIProviderFactory
    {
        /// <summary>
        /// Creates AI provider instance.
        /// </summary>
        /// <param name="provider">Provider type.</param>
        /// <returns>AI provider instance.</returns>
        IAIProvider CreateProvider(Provider provider);

        /// <summary>
        /// Creates AI provider instance.
        /// </summary>
        /// <param name="provider">Provider type.</param>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Azure resource base URI; required for Azure and ignored by other providers.</param>
        /// <returns>AI provider instance.</returns>
        IAIProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null);

        /// <summary>
        /// Creates a local LLaMA provider with typed configuration.
        /// </summary>
        /// <param name="options">LLaMA provider options.</param>
        IAIProvider CreateLLamaProvider(LLamaProviderOptions options)
            => throw new NotSupportedException("This factory does not support typed LLaMA configuration.");
    }
}
