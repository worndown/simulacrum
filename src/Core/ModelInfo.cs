namespace Simulacrum.AI
{
    /// <summary>
    /// Model info.
    /// </summary>
    public sealed class ModelInfo : IModelInfo
    {
        /// <summary>
        /// Initializes a new instance of the ModelInfo class.
        /// </summary>
        /// <param name="provider">Model provider.</param>
        /// <param name="id">Model id.</param>
        /// <param name="name">Model display name.</param>
        /// <param name="maxTokens">Max tokens.</param>
        /// <param name="contextLength">Context length.</param>
        /// <param name="features">Supported features.</param>
        /// <param name="inputModality">Input modality.</param>
        /// <param name="outputModality">Output modality.</param>
        /// <param name="properties">Additional properties.</param>
        /// <param name="reasoning">Reasoning capabilities.</param>
        /// <param name="pricing">Pricing information.</param>
        public ModelInfo(
            Provider provider,
            string id,
            string name,
            int maxTokens,
            int contextLength,
            Features features,
            Modalities inputModality,
            Modalities outputModality,
            IReadOnlyDictionary<string, object>? properties = null,
            ReasoningCapabilities? reasoning = null,
            IPricing? pricing = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens, nameof(maxTokens));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contextLength, nameof(contextLength));

            this.Provider = provider;
            this.Id = id;
            this.Name = name;
            this.MaxTokens = maxTokens;
            this.ContextLength = contextLength;
            this.Features = features;
            this.InputModality = inputModality;
            this.OutputModality = outputModality;
            this.Reasoning = reasoning ?? ReasoningCapabilities.None;
            this.Properties = properties;
            this.Pricing = pricing;
        }

        /// <summary>
        /// Indicates whether the current object is equal to another object of the same type.
        /// </summary>
        /// <param name="other">An object to compare with this object.</param>
        /// <returns>
        /// <see langword="true" /> if the current object is equal to the <paramref name="other" /> parameter; otherwise, <see langword="false" />.
        /// </returns>
        public bool Equals(IModelInfo? other)
        {
            return ModelInfoEqualityComparer.Instance.Equals(this, other);
        }

        /// <summary>
        /// Indicates whether the current object is equal to another ModelInfo object.
        /// </summary>
        /// <param name="other">A ModelInfo to compare with this object.</param>
        /// <returns>
        /// <see langword="true" /> if the current object is equal to the <paramref name="other" /> parameter; otherwise, <see langword="false" />.
        /// </returns>
        public bool Equals(ModelInfo? other)
        {
            return ModelInfoEqualityComparer.Instance.Equals(this, other);
        }

        /// <summary>
        /// Determines whether two <see cref="ModelInfo"/> instances are equal.
        /// </summary>
        /// <param name="left">The first model to compare.</param>
        /// <param name="right">The second model to compare.</param>
        /// <returns>
        /// <see langword="true" /> if both instances are equal; otherwise, <see langword="false" />.
        /// </returns>
        public static bool operator ==(ModelInfo? left, ModelInfo? right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (left is null || right is null)
            {
                return false;
            }

            return left.Equals(right);
        }

        /// <summary>
        /// Determines whether two <see cref="ModelInfo"/> instances are not equal.
        /// </summary>
        /// <param name="left">The first model to compare.</param>
        /// <param name="right">The second model to compare.</param>
        /// <returns>
        /// <see langword="true" /> if both instances are not equal; otherwise, <see langword="false" />.
        /// </returns>
        public static bool operator !=(ModelInfo? left, ModelInfo? right) => !(left == right);

        /// <summary>
        /// Determines whether the specified object is equal to the current object.
        /// </summary>
        /// <param name="obj">The object to compare with the current object.</param>
        /// <returns>
        /// <see langword="true" /> if the specified object is equal to the current object; otherwise, <see langword="false" />.
        /// </returns>
        public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);

        /// <summary>
        /// Returns the hash code for this instance.
        /// </summary>
        /// <returns>A 32-bit signed integer hash code.</returns>
        public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);

        /// <summary>
        /// Returns a string that represents the current object.
        /// </summary>
        /// <returns>A string that represents the current object.</returns>
        public override string ToString() => this.Name;

        /// <summary>
        /// Gets name of provider model belongs to.
        /// </summary>
        public Provider Provider { get; }

        /// <summary>
        /// Gets model id.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Gets model display name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets an upper bound on how many tokens the model may generate in a single response. 
        /// </summary>
        public int MaxTokens { get; }

        /// <summary>
        /// Gets the maximum amount of tokens the model can consider at once
        /// </summary>
        public int ContextLength { get; }

        /// <summary>
        /// Tokenizer used by the model.
        /// </summary>
        public string Tokenizer { get; set; } = string.Empty;

        /// <summary>
        /// Pricing information.
        /// </summary>
        public IPricing? Pricing { get; }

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
        /// Gets additional read-only properties for the model.
        /// </summary>
        public IReadOnlyDictionary<string, object>? Properties { get; }

        /// <summary>
        /// Gets the reasoning capabilities for this model.
        /// </summary>
        public ReasoningCapabilities Reasoning { get; }
    }
}
