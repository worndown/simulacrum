using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingContractTests
{
    [TestMethod]
    public async Task LegacySourceProvider_DefaultsToEmptyCatalogAndUnsupportedFactories()
    {
        using IModelProvider provider = new LegacyModelProvider();
        IEmbeddingModelInfo model = new EmbeddingModelInfo("Publisher", "embedding", "Model", 1, 1);

        Assert.HasCount(0, (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray());
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model, new LLamaEmbeddingOptions()));
        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
    }

    [TestMethod]
    public void DefaultFactories_ThrowImmediatelyWithoutValidatingArgumentsOrRuntimeOptions()
    {
        using IModelProvider provider = new LegacyModelProvider();
        LLamaEmbeddingOptions options = new()
        {
            ContextSize = 0, GpuLayerCount = -2, BatchSize = -1, MicroBatchSize = 0
        };

        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator((IEmbeddingModelInfo)null!));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(null!, options));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(null!, null!));
    }

    [TestMethod]
    public void LocalOptions_DefaultToInheritedSizesAndAllGpuLayers()
    {
        LLamaEmbeddingOptions options = new();

        Assert.IsNull(options.ContextSize);
        Assert.AreEqual(-1, options.GpuLayerCount);
        Assert.IsNull(options.BatchSize);
        Assert.IsNull(options.MicroBatchSize);
    }

    [TestMethod]
    public void LocalOptions_CanBeConfiguredAndCopiedWithoutChangingOriginal()
    {
        LLamaEmbeddingOptions original = new();
        LLamaEmbeddingOptions configured = original with
        {
            ContextSize = 2048, GpuLayerCount = 0, BatchSize = 512, MicroBatchSize = 128
        };

        Assert.AreEqual(2048, configured.ContextSize);
        Assert.AreEqual(0, configured.GpuLayerCount);
        Assert.AreEqual(512, configured.BatchSize);
        Assert.AreEqual(128, configured.MicroBatchSize);
        Assert.AreEqual(new LLamaEmbeddingOptions(), original);
    }

    [TestMethod]
    public void RequestedDimensions_UseMicrosoftEmbeddingGenerationOptions()
    {
        IEmbeddingModelInfo model = new EmbeddingModelInfo("Publisher", "embedding", "Model", 8192, 1536, true);
        EmbeddingGenerationOptions options = new() { Dimensions = 512 };

        Assert.IsTrue(model.SupportsDimensionReduction);
        Assert.AreEqual(512, options.Dimensions);
        Assert.AreEqual(1536, model.DefaultDimensions);
    }

    [TestMethod]
    public void ModelOperations_KeepDistinctFlagValues()
    {
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 4 },
            Enum.GetValues<ModelOperations>().Select(operation => (int)operation).ToArray());
        ModelOperations combined = ModelOperations.Chat | ModelOperations.Embeddings | ModelOperations.Reranking;
        Assert.AreEqual(7, (int)combined);
        Assert.IsTrue(combined.HasFlag(ModelOperations.Embeddings));
        Assert.IsTrue(typeof(ModelOperations).IsDefined(typeof(FlagsAttribute), false));
    }

    [TestMethod]
    [DataRow(Modalities.Text, 1)]
    [DataRow(Modalities.Image, 2)]
    [DataRow(Modalities.Audio, 4)]
    [DataRow(Modalities.Video, 8)]
    [DataRow(Modalities.Pdf, 16)]
    [DataRow(Modalities.File, 32)]
    [DataRow(Modalities.Vector, 64)]
    public void Modalities_PreserveNumericValues(Modalities modality, int expectedValue)
    {
        Assert.AreEqual(expectedValue, (int)modality);
    }

    [TestMethod]
    public async Task VectorModality_PreservesExistingEnumValuesAndFlags()
    {
        Modalities legacy = Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf | Modalities.File;
        Assert.AreEqual(63, (int)legacy);
        Assert.IsFalse(legacy.HasFlag(Modalities.Vector));
        Assert.IsTrue((Modalities.Text | Modalities.Vector).HasFlag(Modalities.Vector));
        CollectionAssert.AreEqual(new[] { 0, 1 }, Enum.GetValues<Features>().Select(feature => (int)feature).ToArray());
    }

    // Implements only the original required provider members, checking source compatibility.
    private sealed class LegacyModelProvider : IModelProvider
    {
        public Provider Type => Provider.OpenAI;
        public Task<IReadOnlyList<IModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<IModelInfo>>(Array.AsReadOnly<IModelInfo>([]));
        }
        public IChatClient GetChatClient(IModelInfo modelInfo) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
