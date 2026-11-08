using Simulacrum.AI;

namespace AI.Tests.Chat
{
    /// <summary>
    /// Minimal <see cref="IModelInfo"/> for summarization tests.
    /// </summary>
    internal sealed class FakeModelInfo : IModelInfo
    {
        public string Publisher { get; init; } = ModelPublishers.OpenAI;

        public string Name { get; init; } = "GPT-4o mini";

        public string Id { get; init; } = "gpt-4o-mini";

        public int MaxTokens => 0;

        public int ContextLength => 0;

        public Features Features => Features.None;

        public Modalities InputModality => Modalities.Text;

        public Modalities OutputModality => Modalities.Text;

        public IReadOnlyDictionary<string, object>? Properties => null;

        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;

        public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);
    }
}