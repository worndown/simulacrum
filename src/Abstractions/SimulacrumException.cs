namespace Simulacrum.AI;

/// <summary>
/// Represents an error associated with an AI provider.
/// </summary>
public class SimulacrumException : Exception
{
    /// <summary>
    /// Initializes an exception for the specified provider.
    /// </summary>
    public SimulacrumException(Provider? provider)
        : this(provider, null, null)
    {
    }

    /// <summary>
    /// Initializes an exception with the specified provider and error message.
    /// </summary>
    public SimulacrumException(Provider? provider, string? message)
        :this(provider, message, null)
    {
    }

    /// <summary>
    /// Initializes an exception with the specified provider, error message, and underlying error.
    /// </summary>
    public SimulacrumException(Provider? provider, string? message, Exception? innerException)
        : base(message, innerException)
    {
        this.Provider = provider;
    }

    /// <summary>
    /// Gets the provider associated with the error, when known.
    /// </summary>
    public Provider? Provider { get; }
}

/// <summary>
/// Represents a chat error associated with a model.
/// </summary>
public class SimulacrumChatException : SimulacrumException
{
    /// <summary>
    /// Initializes a chat exception for the specified model.
    /// </summary>
    public SimulacrumChatException(IModelInfo model)
        : this(model, null, null)
    {
    }

    /// <summary>
    /// Initializes a chat exception with the specified model and error message.
    /// </summary>
    public SimulacrumChatException(IModelInfo model, string? message)
        : this(model, message, null)
    {
    }

    /// <summary>
    /// Initializes a chat exception with the specified model, error message, underlying error, and optional provider.
    /// </summary>
    public SimulacrumChatException(IModelInfo model, string? message, Exception? innerException, Provider? provider = null)
        : base(provider, message, innerException)
    {
        this.Model = model;
    }

    /// <summary>
    /// Gets the model associated with the chat error.
    /// </summary>
    public IModelInfo Model { get; }
}
