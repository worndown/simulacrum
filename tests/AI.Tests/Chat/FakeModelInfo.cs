using Simulacrum.AI;

namespace AI.Tests.Chat
{
    /// <summary>
    /// Minimal <see cref="IModelInfo"/> for summarization tests.
    /// </summary>
    internal sealed class FakeModelInfo : IModelInfo
    {
        public Provider Provider { get; init; } = Provider.OpenAI;

        public string Name { get; init; } = "GPT-4o mini";

        public string Id { get; init; } = "gpt-4o-mini";

        public int MaxTokens => 0;

        public int ContextLength => 0;

        public string Tokenizer { get; } = string.Empty;

        public IPricing? Pricing { get; } = null;

        public Features Features => Features.None;

        public Modalities InputModality => Modalities.Text;

        public Modalities OutputModality => Modalities.Text;

        public IReadOnlyDictionary<string, object>? Properties => null;

        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;

        public bool Equals(IModelInfo? other) => other is not null && other.Id == this.Id;
    }
}