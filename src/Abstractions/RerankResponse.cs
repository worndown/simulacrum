using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Contains ranked candidate scores and metadata for a completed reranking request.
/// </summary>
public sealed class RerankResponse
{
    /// <summary>
    /// Initializes a response by copying the supplied results into a read-only collection.
    /// </summary>
    /// <param name="results">The ordered results to publish. The collection may be empty.</param>
    /// <exception cref="ArgumentNullException">The results collection is null.</exception>
    /// <exception cref="ArgumentException">A result in the collection is null.</exception>
    public RerankResponse(IEnumerable<RerankResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        List<RerankResult> snapshot = new();
        foreach (RerankResult result in results)
        {
            if (result is null)
            {
                throw new ArgumentException($"The result at index {snapshot.Count} is null.", nameof(results));
            }

            snapshot.Add(result);
        }

        this.Results = snapshot.AsReadOnly();
    }

    /// <summary>
    /// Gets a read-only snapshot of the results in the supplied order.
    /// </summary>
    /// <remarks>
    /// Rerankers order results by descending native score and ascending original index before top-N selection
    /// and optional normalization. This constructor preserves order without sorting or normalizing scores.
    /// </remarks>
    public IReadOnlyList<RerankResult> Results { get; }

    /// <summary>
    /// Gets or sets the identifier of the model used for this request.
    /// </summary>
    public string? ModelId { get; set; }

    /// <summary>
    /// Gets or sets the kind of scores returned in <see cref="Results"/>. Defaults to <see cref="RerankScoreKind.Logit"/>.
    /// </summary>
    public RerankScoreKind ScoreKind { get; set; }

    /// <summary>
    /// Gets whether the returned scores are probabilities, including native probability outputs.
    /// </summary>
    public bool IsNormalized => this.ScoreKind == RerankScoreKind.Probability;

    /// <summary>
    /// Gets or sets token usage for all evaluated candidate pairs, including repeated query, instruction, and control tokens.
    /// </summary>
    /// <remarks>
    /// Local rerankers report the prepared input token total as both input and total usage, with zero output tokens.
    /// Top-N selection does not reduce usage; evaluation chunks do not add input tokens.
    /// </remarks>
    public UsageDetails? Usage { get; set; }

    /// <summary>
    /// Gets or sets extension data for the response.
    /// </summary>
    public AdditionalPropertiesDictionary? AdditionalProperties { get; set; }

    /// <summary>
    /// Gets or sets an underlying provider response, when available. The initial local implementation leaves this null.
    /// </summary>
    public object? RawRepresentation { get; set; }
}
