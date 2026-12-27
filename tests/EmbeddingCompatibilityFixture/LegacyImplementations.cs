using Microsoft.Extensions.AI;

namespace Simulacrum.AI.EmbeddingCompatibilityFixture;

// Recompiled source provider: implement required members using the shared descriptor.
// Optional ID, embedding, and reranking factories retain throwing interface defaults.
public sealed class LegacyModelProvider : IModelProvider
{
    public Provider Type => Provider.OpenAI;

    private readonly IReadOnlyList<ModelInfo> models =
        Array.AsReadOnly<ModelInfo>([new ModelInfo("legacy-chat")
        {
            Publisher = "Compatibility",
            Name = "Legacy model",
            MaxOutputTokens = 4096,
            ContextLength = 8192,
            Capabilities = new ModelCapabilities { Chat = true, Functions = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.None
        }]);

    private bool discovered;

    public int RefreshCount { get; private set; }

    public bool IsDisposed { get; private set; }

    public Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!this.discovered || refresh)
        {
            this.RefreshCount++;
            this.discovered = true;
        }
        return Task.FromResult(this.models);
    }

    public IChatClient GetChatClient(ModelInfo modelInfo) =>
        throw new NotSupportedException("The compatibility fixture does not generate chat responses.");

    public void Dispose() => this.IsDisposed = true;
}
