using Simulacrum.AI.Utilities;

namespace Simulacrum.AI
{
    /// <summary>
    /// AI provider base class.
    /// </summary>
    public abstract class AIProvider
    {
        private readonly SemaphoreSlim refreshGate = new(1, 1);
        private readonly ModelCatalogCache? modelCache;
        private readonly bool loadedModelCache;

        /// <summary>
        /// Initializes a new instance of the AIProvider class.
        /// </summary>
        /// <param name="type"></param>
        protected AIProvider(Provider type)
        {
            this.Type = type;
        }

        internal AIProvider(Provider type, ModelCatalogCache modelCache)
            : this(type)
        {
            this.modelCache = modelCache;
            this.loadedModelCache = modelCache.TryLoad(out IReadOnlyList<IModelInfo> models);
            if (this.loadedModelCache)
            {
                this.SupportedModels = models;
            }
        }

        /// <summary>
        /// Gets provider type.
        /// </summary>
        public Provider Type { get; }

        /// <summary>
        /// Returns list of supported models.
        /// </summary>
        public IReadOnlyList<IModelInfo> SupportedModels { get; protected set; } = [];

        // Called only after derived clients and configuration are initialized.
        internal void InitializeModels(Func<CancellationToken, Task> refresh)
        {
            if (!this.loadedModelCache)
            {
                Task.Run(() => refresh(CancellationToken.None)).GetAwaiter().GetResult();
            }
        }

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

        protected static void EnsureModelPublisher(IModelInfo modelInfo, string publisher)
        {
            ArgumentNullException.ThrowIfNull(modelInfo);
            if (!StringComparer.OrdinalIgnoreCase.Equals(modelInfo.Publisher, publisher))
            {
                throw new ArgumentException($"Model definition publisher mismatch. Expected: '{publisher}', received: '{modelInfo.Publisher}'.", nameof(modelInfo));
            }
        }

        private void PublishCatalog(ModelCatalog catalog, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Commit and publish together: cancellation cannot leave disk and memory out of sync.
            this.modelCache?.Store(catalog.Payload);
            this.SupportedModels = catalog.Models;
        }

        
    }
}
