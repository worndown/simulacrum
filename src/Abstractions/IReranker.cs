namespace Simulacrum.AI;

/// <summary>
/// Scores candidate texts by relevance to a query and returns their original indices in ranked order.
/// </summary>
/// <remarks>
/// Implementations support concurrent requests. Local implementations serialize access to their native context.
/// The caller owns the reranker and must dispose it when finished.
/// </remarks>
public interface IReranker : IDisposable
{
    /// <summary>
    /// Reranks an ordered collection of candidate texts for the specified query.
    /// </summary>
    /// <param name="query">A nonempty, non-whitespace query.</param>
    /// <param name="documents">
    /// Candidate texts in their original order. Duplicate, empty, and whitespace texts are permitted;
    /// null candidates are rejected with their original index.
    /// </param>
    /// <param name="options">Request options, or null to use defaults.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation.</param>
    /// <returns>
    /// A complete response ordered by descending native score, then ascending original index for ties.
    /// All candidates are scored before top-N selection and optional normalization. An empty collection
    /// returns an empty response with zero usage after validating the request, cancellation, and disposed state.
    /// </returns>
    /// <remarks>
    /// Local implementations capture the options and enumerate candidates once before the first asynchronous wait.
    /// They do not mutate either input; concurrent mutation during this snapshot is the caller's responsibility.
    /// Cancellation or failure returns no partial response. Local cancellation is checked between native operations;
    /// an already-running native call is awaited before cleanup. Local disposal waits for active work before
    /// releasing resources, and queued or subsequent requests fail once disposal has begun.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The query or documents collection is null.</exception>
    /// <exception cref="ArgumentException">The query is empty or whitespace, or a candidate is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="RerankOptions.TopN"/> is not positive.</exception>
    /// <exception cref="InvalidOperationException">A candidate's native score is not finite.</exception>
    /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
    /// <exception cref="ObjectDisposedException">The reranker has been disposed.</exception>
    Task<RerankResponse> RerankAsync(
        string query,
        IEnumerable<string> documents,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a service provided by the reranker, such as the client, model descriptor, or <see cref="RerankerMetadata"/>.
    /// </summary>
    /// <param name="serviceType">The requested service type.</param>
    /// <param name="serviceKey">An optional service key. Local rerankers support only a null key.</param>
    /// <returns>The requested service, or null if the type or key is unsupported.</returns>
    /// <remarks>Local rerankers do not expose their mutable native context through this method.</remarks>
    /// <exception cref="ArgumentNullException">The service type is null.</exception>
    object? GetService(Type serviceType, object? serviceKey = null);
}
