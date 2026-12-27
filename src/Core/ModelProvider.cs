using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core;

/// <summary>
/// Model provider base class.
/// </summary>
internal abstract class ModelProvider
{
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private IReadOnlyList<ModelInfo>? catalogSnapshot;

    /// <summary>
    /// Initializes a new instance of the ModelProvider class.
    /// </summary>
    /// <param name="type"></param>
    protected ModelProvider(Provider type)
    {
        this.Type = type;
    }

    /// <summary>
    /// Gets provider type.
    /// </summary>
    public Provider Type { get; }

    /// <summary>
    /// Discovers models once per instance unless an explicit refresh is requested.
    /// </summary>
    public async Task<IReadOnlyList<ModelInfo>> GetModelsAsync(
        bool refresh = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ModelInfo>? snapshot = Volatile.Read(ref this.catalogSnapshot);
        if (!refresh && snapshot is not null)
        {
            return snapshot;
        }

        await this.refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = this.catalogSnapshot;
            if (!refresh && snapshot is not null)
            {
                return snapshot;
            }

            IReadOnlyList<ModelInfo> descriptors = await this.EnumerateModelsAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = ModelCatalogSnapshot.Create(descriptors);
            cancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref this.catalogSnapshot, snapshot);
            return snapshot;
        }
        finally
        {
            this.refreshGate.Release();
        }
    }

    /// <summary>
    /// Retrieves descriptors from the provider's discovery source.
    /// </summary>
    protected abstract Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Throws if the model's publisher does not match the expected publisher.
    /// </summary>
    protected static void EnsureModelPublisher(ModelInfo modelInfo, string publisher)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        if (!StringComparer.OrdinalIgnoreCase.Equals(modelInfo.Publisher, publisher))
        {
            throw new ArgumentException($"Model definition publisher mismatch. Expected: '{publisher}', received: '{modelInfo.Publisher}'.", nameof(modelInfo));
        }
    }

    /// <summary>
    /// Updates discovered chat entries under the discovery gate, preserving other entries and old snapshots.
    /// </summary>
    internal void UpdateChatModels(Func<ModelInfo, ModelInfo> update)
    {
        this.refreshGate.Wait();
        try
        {
            // Creating a client before discovery must not initialize the cache.
            if (this.catalogSnapshot is not { } current)
            {
                return;
            }

            IReadOnlyList<ModelInfo> snapshot = ModelCatalogSnapshot.Create(current.Select(model =>
                model.Supports(ModelOperations.Chat) == true ? update(model) : model));
            Volatile.Write(ref this.catalogSnapshot, snapshot);
        }
        finally
        {
            this.refreshGate.Release();
        }
    }
}
