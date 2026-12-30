namespace Simulacrum.AI;

/// <summary>
/// Chat protocols advertised by models and selected by provider configuration.
/// </summary>
public enum ChatProtocol
{
    /// <summary>
    /// OpenAI Responses.
    /// </summary>
    Responses,

    /// <summary>
    /// OpenAI Chat Completions.
    /// </summary>
    ChatCompletions,

    /// <summary>
    /// Anthropic Messages.
    /// </summary>
    Messages,

    /// <summary>
    /// Google generateContent.
    /// </summary>
    GenerateContent,

    /// <summary>
    /// Google Interactions.
    /// </summary>
    Interactions
}
