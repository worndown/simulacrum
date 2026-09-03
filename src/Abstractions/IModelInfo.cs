namespace Simulacrum.AI
{
    /// <summary>
    /// Model information.
    /// </summary>
    public interface IModelInfo : IEquatable<IModelInfo>
    {
        /// <summary>
        /// Gets name of provider model belongs to.
        /// </summary>
        public Provider Provider { get; }

        /// <summary>
        /// Gets display model name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets model id.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Gets an upper bound on how many tokens the model may generate in a single response. 
        /// </summary>
        public int MaxTokens { get; }

        /// <summary>
        /// Gets the maximum amount of tokens the model can consider at once.
        /// </summary>
        public int ContextLength { get; }

        /// <summary>
        /// Gets supported features.
        /// </summary>
        public Features Features { get; }

        /// <summary>
        /// Gets supported input modalities.
        /// </summary>
        public Modalities InputModality { get; }

        /// <summary>
        /// Gets supported output modalities.
        /// </summary>
        public Modalities OutputModality { get; }

        /// <summary>
        /// Gets supported hosted tools.
        /// </summary>
        public HostedTools HostedTools { get; }

        /// <summary>
        /// Gets additional read-only properties for the model.
        /// </summary>
        public IReadOnlyDictionary<string, object>? Properties { get; }

        /// <summary>
        /// Gets the reasoning capabilities for this model.
        /// </summary>
        public ReasoningCapabilities Reasoning { get; }
    }

    /// <summary>
    /// Input and output modalities.
    /// </summary>
    [Flags]
    public enum Modalities
    {
        Text = 1,
        Image = 2,
        Audio = 4,
        Video = 8,
        Pdf = 16
    }

    /// <summary>
    /// Supported hosted tools.
    /// </summary>
    [Flags]
    public enum HostedTools
    {
        None = 0,
        WebSearch = 1,
        WebFetch = 2,
        FileSearch = 4,
        ImageGeneration = 8,
        CodeExecution = 16,
        Skills = 32,
        MCP = 64,
        HostedShell = 128,
    }

    /// <summary>
    /// Supported features.
    /// </summary>
    [Flags]
    public enum Features
    {
        None = 0,
        Functions = 1
    }
}
