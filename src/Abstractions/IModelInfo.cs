namespace Simulacrum.AI
{
    /// <summary>
    /// Model information.
    /// </summary>
    public interface IModelInfo : IEquatable<IModelInfo>
    {
        /// <summary>
        /// Model's provider.
        /// </summary>
        public Provider Provider { get; }

        /// <summary>
        /// Display model name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Model id.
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
        /// Tokenizer used by the model.
        /// </summary>
        public string Tokenizer { get; }

        /// <summary>
        /// Pricing information.
        /// </summary>
        public IPricing? Pricing { get; }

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
