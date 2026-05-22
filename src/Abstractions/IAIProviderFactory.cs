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
        /// <param name="endpoint">Endpoint URI.</param>
        /// <returns>AI provider instance.</returns>
        IAIProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null);
    }
}
