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
        ModelInfo model = new ModelInfo("embedding")
        {
            Publisher = "Publisher",
            Name = "Model",
            ContextLength = 1,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };

        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model, new LLamaEmbeddingOptions()));
        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
    }

    [TestMethod]
    public void DefaultFactories_ThrowImmediatelyWithoutValidatingArgumentsOrRuntimeOptions()
    {
        using IModelProvider provider = new LegacyModelProvider();
        LLamaEmbeddingOptions options = new()
        {
            ContextSize = 0, GpuLayerCount = -2, BatchSize = -1, MicroBatchSize = 0
        };

        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator((ModelInfo)null!));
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
        ModelInfo model = new ModelInfo("embedding")
        {
            Publisher = "Publisher",
            Name = "Model",
            ContextLength = 8192,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1536, SupportsDimensionReduction = true },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };
        EmbeddingGenerationOptions options = new() { Dimensions = 512 };

        Assert.IsTrue(model.Embedding?.SupportsDimensionReduction);
        Assert.AreEqual(512, options.Dimensions);
        Assert.AreEqual(1536, model.Embedding?.DefaultDimensions);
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
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 4 }, Enum.GetValues<ModelOperations>().Select(operation => (int)operation).ToArray());
    }

    // Implements only the original required provider members, checking source compatibility.
    private sealed class LegacyModelProvider : IModelProvider
    {
        public Provider Type => Provider.OpenAI;
        public Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ModelInfo>>(Array.AsReadOnly<ModelInfo>([]));
        }
        public IChatClient GetChatClient(ModelInfo modelInfo) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
