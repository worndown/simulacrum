namespace Simulacrum.AI;

/// <summary>
/// Well-known model developers. Custom publisher names are also supported.
/// </summary>
public static class ModelPublishers
{
    /// <summary>
    /// The publisher name for models developed by OpenAI.
    /// </summary>
    public const string OpenAI = "OpenAI";

    /// <summary>
    /// The publisher name for models developed by Anthropic.
    /// </summary>
    public const string Anthropic = "Anthropic";

    /// <summary>
    /// The publisher name for models developed by Google.
    /// </summary>
    public const string Google = "Google";

    /// <summary>
    /// The publisher name for models developed by DeepSeek.
    /// </summary>
    public const string DeepSeek = "DeepSeek";

    /// <summary>
    /// The publisher name used when the model developer is unknown.
    /// </summary>
    public const string Unknown = "Unknown";
}
