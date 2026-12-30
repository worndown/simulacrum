namespace Simulacrum.AI;

/// <summary>
/// Represents a chat error associated with a model.
/// </summary>
public class SimulacrumChatException : Exception
{
    /// <summary>
    /// Initializes a chat exception for the specified model.
    /// </summary>
    public SimulacrumChatException(ModelInfo model)
        : this(model, null, null)
    {
    }

    /// <summary>
    /// Initializes a chat exception with the specified model and error message.
    /// </summary>
    public SimulacrumChatException(ModelInfo model, string? message)
        : this(model, message, null)
    {
    }

    /// <summary>
    /// Initializes a chat exception with the specified model, error message, underlying error, and optional provider.
    /// </summary>
    public SimulacrumChatException(ModelInfo model, string? message, Exception? innerException, Provider? provider = null)
        : this(model.Id, message, innerException, provider, model: model)
    {
    }

    /// <summary>
    /// Initializes a chat exception with the exact request ID, hosting endpoint, and optional descriptor.
    /// </summary>
    public SimulacrumChatException(string modelId, string? message, Exception? innerException = null,
        Provider? provider = null, Uri? providerUri = null, ModelInfo? model = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        this.Provider = provider;
        this.ModelId = modelId;
        this.ProviderUri = providerUri;
        this.Model = model;
    }

    /// <summary>
    /// Gets the provider associated with the error, when known.
    /// </summary>
    public Provider? Provider { get; }

    /// <summary>
    /// Gets optional diagnostic metadata associated with the chat error.
    /// </summary>
    public ModelInfo? Model { get; }

    /// <summary>
    /// Gets the exact model or deployment ID used in the request.
    /// </summary>
    public string ModelId { get; }

    /// <summary>
    /// Gets the hosting endpoint, when known.
    /// </summary>
    public Uri? ProviderUri { get; }
}
