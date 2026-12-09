namespace Simulacrum.AI;

/// <summary>
/// A candidate's relevance score and index in the original collection.
/// </summary>
public sealed class RerankResult
{
    /// <summary>
    /// Initializes a result with an original candidate index and a finite relevance score.
    /// </summary>
    /// <param name="index">The nonnegative index in the original candidate collection.</param>
    /// <param name="score">A finite relevance score. Higher values indicate greater relevance.</param>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative or the score is not finite.</exception>
    public RerankResult(int index, float score)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (!float.IsFinite(score))
        {
            throw new ArgumentOutOfRangeException(nameof(score), score, "The relevance score must be finite.");
        }

        this.Index = index;
        this.Score = score;
    }

    /// <summary>
    /// Gets the candidate's index in the original collection, preserving the identity of duplicate texts.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// Gets the relevance score, interpreted according to <see cref="RerankResponse.ScoreKind"/>.
    /// </summary>
    /// <remarks>Scores from different models or requests have no guaranteed common scale.</remarks>
    public float Score { get; }
}
