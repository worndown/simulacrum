namespace Simulacrum.AI;

/// <summary>
/// Describes the relevance scores returned by a reranker.
/// </summary>
public enum RerankScoreKind
{
    /// <summary>
    /// Native scalar logits, with higher values indicating greater relevance.
    /// </summary>
    Logit = 0,

    /// <summary>
    /// Probabilities in the inclusive range from zero to one, produced natively or by sigmoid normalization.
    /// These scores are not guaranteed calibrated across models or requests.
    /// </summary>
    Probability = 1
}
