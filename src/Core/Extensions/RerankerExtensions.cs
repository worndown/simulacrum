namespace Simulacrum.AI.Core.Extensions;

/// <summary>
/// Provides typed service discovery for rerankers and wrappers.
/// </summary>
public static class RerankerExtensions
{
    /// <summary>
    /// Gets a service provided by the reranker.
    /// </summary>
    /// <typeparam name="TService">The requested service type.</typeparam>
    /// <param name="reranker">The reranker to query.</param>
    /// <param name="serviceKey">An optional service key.</param>
    /// <returns>The requested service, or null when unavailable.</returns>
    /// <exception cref="ArgumentNullException">The reranker is null.</exception>
    public static TService? GetService<TService>(this IReranker reranker, object? serviceKey = null)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(reranker);
        return reranker.GetService(typeof(TService), serviceKey) as TService;
    }

    /// <summary>
    /// Gets a required service provided by the reranker.
    /// </summary>
    /// <typeparam name="TService">The requested service type.</typeparam>
    /// <param name="reranker">The reranker to query.</param>
    /// <param name="serviceKey">An optional service key.</param>
    /// <returns>The requested service.</returns>
    /// <exception cref="ArgumentNullException">The reranker is null.</exception>
    /// <exception cref="InvalidOperationException">The requested service is unavailable.</exception>
    public static TService GetRequiredService<TService>(this IReranker reranker, object? serviceKey = null)
        where TService : class
        => reranker.GetService<TService>(serviceKey)
            ?? throw new InvalidOperationException($"No service of type '{typeof(TService)}' is available from the reranker.");
}
