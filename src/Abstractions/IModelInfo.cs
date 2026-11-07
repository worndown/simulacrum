namespace Simulacrum.AI
{
    /// <summary>
    /// Model information.
    /// </summary>
    public interface IModelInfo : IEquatable<IModelInfo>
    {
        /// <summary>
        /// The developer of the model, independent of the service hosting it.
        /// </summary>
        public string Publisher { get; }

        /// <summary>
        /// Display model name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Model or deployment identifier sent unchanged to the hosting service.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// An upper bound on how many tokens the model may generate in a single response. 
        /// </summary>
        public int MaxTokens { get; }

        /// <summary>
        /// The maximum amount of tokens the model can consider at once.
        /// </summary>
        public int ContextLength { get; }

        /// <summary>
        /// Supported features.
        /// </summary>
        public Features Features { get; }

        /// <summary>
        /// Supported input modalities.
        /// </summary>
        public Modalities InputModality { get; }

        /// <summary>
        /// Supported output modalities.
        /// </summary>
        public Modalities OutputModality { get; }

        /// <summary>
        /// Additional read-only properties for the model.
        /// </summary>
        public IReadOnlyDictionary<string, object>? Properties { get; }

        /// <summary>
        /// The reasoning capabilities for this model.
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
        Pdf = 16,
        File = 32,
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
