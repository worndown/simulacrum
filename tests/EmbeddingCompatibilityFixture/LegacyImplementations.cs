using Microsoft.Extensions.AI;

namespace Simulacrum.AI.EmbeddingCompatibilityFixture;

// Implement only required members. Neither class supplies operation metadata,
// embedding/reranking members, or optional chat overloads, exercising source defaults.
public sealed class LegacyModelProvider : IModelProvider
{
    public Provider Type => Provider.OpenAI;

    private readonly IReadOnlyList<IModelInfo> models =
        Array.AsReadOnly<IModelInfo>([new LegacyModelInfo()]);

    private bool discovered;

    public int RefreshCount { get; private set; }

    public bool IsDisposed { get; private set; }

    public Task<IReadOnlyList<IModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!this.discovered || refresh)
        {
            this.RefreshCount++;
            this.discovered = true;
        }
        return Task.FromResult(this.models);
    }

    public IChatClient GetChatClient(IModelInfo modelInfo) =>
        throw new NotSupportedException("The compatibility fixture does not generate chat responses.");

    public void Dispose() => this.IsDisposed = true;
}

public sealed class LegacyModelInfo : IModelInfo
{
    public string Publisher => "Compatibility";

    public string Id => "legacy-chat";

    public string Name => "Legacy model";

    public int MaxTokens => 4096;

    public int ContextLength => 8192;

    public Features Features => Features.None;

    public Modalities InputModality => Modalities.Text;

    public Modalities OutputModality => Modalities.Text;

    public IReadOnlyDictionary<string, object>? Properties => null;

    public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;

    public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);

    public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);

    public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);
}
