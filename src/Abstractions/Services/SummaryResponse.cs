using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Services;

/// <summary>
/// Contains a generated summary and the model and usage details for its generation.
/// </summary>
public sealed class SummaryResponse<T>
{
    /// <summary>
    /// Initializes a summary response with its value, usage, model, and optional client metadata.
    /// </summary>
    public SummaryResponse(T response, UsageDetails usageDetails, IModelInfo modelInfo, ChatClientMetadata? clientMetadata = null)
    {
        this.Response = response;
        this.UsageDetails = usageDetails;
        this.ModelInfo = modelInfo;
        this.ClientMetadata = clientMetadata;
    }

    /// <summary>
    /// Gets the generated summary value.
    /// </summary>
    public T Response { get; }

    /// <summary>
    /// Gets the usage reported for the summary generation.
    /// </summary>
    public UsageDetails UsageDetails { get; }

    /// <summary>
    /// Gets the model used to generate the summary.
    /// </summary>
    public IModelInfo ModelInfo { get; }

    /// <summary>
    /// The summarizing client's hosting service and request model metadata, when available.
    /// </summary>
    public ChatClientMetadata? ClientMetadata { get; }
}
