using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core;

/// <summary>
/// AI provider base class.
/// </summary>
internal abstract class AIProvider
{
    private readonly bool loadedModelCache;
    private readonly ModelCatalogCache? modelCache;
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private ModelCatalogSnapshot catalogSnapshot = ModelCatalogSnapshot.Empty;

    /// <summary>
    /// Initializes a new instance of the AIProvider class.
    /// </summary>
    /// <param name="type"></param>
    protected AIProvider(Provider type)
    {
        this.Type = type;
    }

    /// <summary>
    /// Initializes a provider and loads its supported models from the catalog cache when available.
    /// </summary>
    internal AIProvider(Provider type, ModelCatalogCache modelCache)
        : this(type)
    {
        this.modelCache = modelCache;
        this.loadedModelCache = modelCache.TryLoad(out IReadOnlyList<IModelInfo> models);
        if (this.loadedModelCache)
        {
            this.catalogSnapshot = ModelCatalogSnapshot.Create(models);
        }
    }

    /// <summary>
    /// Gets provider type.
    /// </summary>
    public Provider Type { get; }

    /// <summary>
    /// Returns an immutable snapshot of supported chat models.
    /// </summary>
    public IReadOnlyList<IModelInfo> SupportedModels
    {
        get => Volatile.Read(ref this.catalogSnapshot).Models;
        protected set => this.UpdateChatModels(_ => value);
    }

    /// <summary>
    /// Returns an immutable snapshot of supported embedding models.
    /// </summary>
    public IReadOnlyList<IEmbeddingModelInfo> SupportedEmbeddingModels
        => Volatile.Read(ref this.catalogSnapshot).EmbeddingModels;

    /// <summary>
    /// Returns an immutable snapshot of supported reranking models.
    /// </summary>
    public IReadOnlyList<IRerankingModelInfo> SupportedRerankingModels
        => Volatile.Read(ref this.catalogSnapshot).RerankingModels;

    /// <summary>
    /// Throws if the model's publisher does not match the expected publisher.
    /// </summary>
    protected static void EnsureModelPublisher(IModelInfo modelInfo, string publisher)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        if (!StringComparer.OrdinalIgnoreCase.Equals(modelInfo.Publisher, publisher))
        {
            throw new ArgumentException($"Model definition publisher mismatch. Expected: '{publisher}', received: '{modelInfo.Publisher}'.", nameof(modelInfo));
        }
    }

    // Called only after derived clients and configuration are initialized.
    /// <summary>
    /// Refreshes the model catalog when no cached catalog was loaded, after provider initialization.
    /// </summary>
    internal void InitializeModels(Func<CancellationToken, Task> refresh)
    {
        if (!this.loadedModelCache)
        {
            Task.Run(() => refresh(CancellationToken.None)).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Serializes asynchronous catalog refreshes and publishes the resulting catalog.
    /// </summary>
    internal async Task RefreshModelCatalogAsync(
        Func<CancellationToken, Task<ModelCatalog>> enumerate,
        CancellationToken cancellationToken)
    {
        await this.refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ModelCatalog catalog = await enumerate(cancellationToken).ConfigureAwait(false);
            this.PublishCatalog(catalog, cancellationToken);
        }
        finally
        {
            this.refreshGate.Release();
        }
    }

    /// <summary>
    /// Serializes synchronous catalog refreshes and publishes the resulting catalog.
    /// </summary>
    internal void RefreshModelCatalog(Func<ModelCatalog> enumerate, CancellationToken cancellationToken)
    {
        this.refreshGate.Wait(cancellationToken);

        try
        {
            this.PublishCatalog(enumerate(), cancellationToken);
        }
        finally
        {
            this.refreshGate.Release();
        }
    }

    /// <summary>
    /// Serializes chat capability updates with refreshes and preserves embedding and reranking entries.
    /// </summary>
    internal void UpdateChatModels(Func<IReadOnlyList<IModelInfo>, IReadOnlyList<IModelInfo>> update)
    {
        this.refreshGate.Wait();
        try
        {
            ModelCatalogSnapshot current = this.catalogSnapshot;
            Volatile.Write(ref this.catalogSnapshot, current.WithModels(update(current.Models)));
        }
        finally
        {
            this.refreshGate.Release();
        }
    }

    /// <summary>
    /// Stores and publishes a catalog after checking for cancellation.
    /// </summary>
    private void PublishCatalog(ModelCatalog catalog, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Fully enumerate, validate, and copy all three collections before committing any state.
        ModelCatalogSnapshot snapshot = ModelCatalogSnapshot.Create(catalog.Models);
        cancellationToken.ThrowIfCancellationRequested();

        // Commit and publish together: cancellation cannot leave disk and memory out of sync.
        this.modelCache?.Store(catalog.Payload, throwOnFailure: true);
        Volatile.Write(ref this.catalogSnapshot, snapshot);
    }
}
