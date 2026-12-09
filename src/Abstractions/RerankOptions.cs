using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Options for a text reranking request.
/// </summary>
public sealed class RerankOptions
{
    /// <summary>
    /// Gets or sets the maximum number of results to return. Null returns every candidate.
    /// </summary>
    /// <remarks>
    /// A specified value must be positive; values larger than the candidate count return all available candidates.
    /// Every candidate is scored, so this setting changes response size without reducing inference or token usage.
    /// </remarks>
    public int? TopN { get; set; }

    /// <summary>
    /// Gets or sets whether to convert native scalar logits to probabilities. Defaults to false, preserving native scores.
    /// </summary>
    /// <remarks>
    /// Applies sigmoid only to scalar logits, after ranking and top-N selection. Native probabilities are unchanged.
    /// Float probabilities can round to zero or one and are not guaranteed calibrated.
    /// </remarks>
    public bool NormalizeScores { get; set; }

    /// <summary>
    /// Gets or sets the task instruction. Null uses the model profile's default instruction.
    /// </summary>
    public string? Instruction { get; set; }

    /// <summary>
    /// Gets or sets extension data for the request.
    /// </summary>
    /// <remarks>Undocumented entries do not alter local execution behavior.</remarks>
    public AdditionalPropertiesDictionary? AdditionalProperties { get; set; }

    /// <summary>
    /// Creates a copy of the options and their additional-properties dictionary.
    /// </summary>
    /// <returns>A new options instance whose dictionary values retain their existing object references.</returns>
    public RerankOptions Clone() => new()
    {
        TopN = this.TopN,
        NormalizeScores = this.NormalizeScores,
        Instruction = this.Instruction,
        AdditionalProperties = this.AdditionalProperties?.Clone()
    };
}
