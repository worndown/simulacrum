using LLama.Native;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingGeneratorTests
{
    private static readonly ModelInfo Model = new ModelInfo("embedding")
    {
        Publisher = "Test",
        Name = "Embedding",
        ContextLength = 4096,
        Properties = new Dictionary<string, object>
        {
            ["path"] = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.gguf")
        },
        Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
        Embedding = new EmbeddingModelDetails { DefaultDimensions = 3, SupportsDimensionReduction = false },
        InputModality = Modalities.Text,
        OutputModality = Modalities.Vector,
        Reasoning = ReasoningCapabilities.None
    };

    private static readonly ModelInfo ReductionModel = new ModelInfo("reduction")
    {
        Publisher = "Test",
        Name = "Reduction",
        ContextLength = 512,
        Properties = Model.Properties,
        Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
        Embedding = new EmbeddingModelDetails { DefaultDimensions = 128, SupportsDimensionReduction = false },
        InputModality = Modalities.Text,
        OutputModality = Modalities.Vector,
        Reasoning = ReasoningCapabilities.None
    };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DefaultOptions_UseModelContextAndIndependentSdkBatchDefaults(bool explicitOptions)
    {
        LLamaEmbeddingGenerator.ExecutionParameters parameters = LLamaEmbeddingGenerator.ValidateOptions(Model, explicitOptions ? new() : null);

        Assert.AreEqual(Model.Properties!["path"], parameters.ModelPath);
        Assert.AreEqual(4096u, parameters.ContextSize);
        Assert.AreEqual(-1, parameters.GpuLayerCount);
        Assert.IsNull(parameters.BatchSize);
        Assert.IsNull(parameters.UBatchSize);
        Assert.AreEqual(512u, parameters.ResolvedBatchSize);
        Assert.AreEqual(512u, parameters.ResolvedUBatchSize);
    }

    [TestMethod]
    [DataRow(1, -1, 1)]
    [DataRow(1024, 0, 128)]
    [DataRow(4096, 12, 1024)]
    public void ExplicitSizesAndGpuLayers_AreApplied(int contextSize, int gpuLayers, int batchSize)
    {
        LLamaEmbeddingGenerator.ExecutionParameters parameters = LLamaEmbeddingGenerator.ValidateOptions(Model, new()
        {
            ContextSize = contextSize,
            GpuLayerCount = gpuLayers,
            BatchSize = batchSize,
            MicroBatchSize = batchSize,
        });

        Assert.AreEqual((uint)contextSize, parameters.ContextSize);
        Assert.AreEqual(gpuLayers, parameters.GpuLayerCount);
        Assert.AreEqual((uint?)batchSize, parameters.BatchSize);
        Assert.AreEqual((uint?)batchSize, parameters.UBatchSize);
    }

    [TestMethod]
    [DataRow(null, 512)]
    [DataRow(512, null)]
    public void NullBatchSize_RetainsItsSdkDefaultIndependently(int? batchSize, int? microBatchSize)
    {
        LLamaEmbeddingGenerator.ExecutionParameters parameters = LLamaEmbeddingGenerator.ValidateOptions(Model, new()
        {
            BatchSize = batchSize, MicroBatchSize = microBatchSize
        });
        Assert.AreEqual((uint?)batchSize, parameters.BatchSize);
        Assert.AreEqual((uint?)microBatchSize, parameters.UBatchSize);
        Assert.AreEqual(512u, parameters.ResolvedBatchSize);
        Assert.AreEqual(512u, parameters.ResolvedUBatchSize);
    }

    public static IEnumerable<object[]> InvalidOptions =>
    [
        [new LLamaEmbeddingOptions { ContextSize = 0 }, "ContextSize"],
        [new LLamaEmbeddingOptions { ContextSize = -1 }, "ContextSize"],
        [new LLamaEmbeddingOptions { ContextSize = int.MinValue }, "ContextSize"],
        [new LLamaEmbeddingOptions { ContextSize = 4097 }, "ContextSize"],
        [new LLamaEmbeddingOptions { ContextSize = int.MaxValue }, "ContextSize"],
        [new LLamaEmbeddingOptions { GpuLayerCount = -2 }, "GpuLayerCount"],
        [new LLamaEmbeddingOptions { BatchSize = 0 }, "BatchSize"],
        [new LLamaEmbeddingOptions { BatchSize = -1 }, "BatchSize"],
        [new LLamaEmbeddingOptions { MicroBatchSize = 0 }, "MicroBatchSize"],
        [new LLamaEmbeddingOptions { MicroBatchSize = -1 }, "MicroBatchSize"],
    ];

    [TestMethod]
    [DynamicData(nameof(InvalidOptions))]
    public void InvalidOptions_FailBeforeNativeLoading(LLamaEmbeddingOptions options, string parameterName)
    {
        Assert.IsFalse(File.Exists((string)Model.Properties!["path"]));
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new LLamaEmbeddingGenerator(Model, options));
        Assert.AreEqual(parameterName, exception.ParamName);
    }

    [TestMethod]
    public void NullModel_FailsBeforeNativeLoading()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new LLamaEmbeddingGenerator(null!));
    }

    [TestMethod]
    [DataRow(512, 128)]
    [DataRow(128, 512)]
    [DataRow(null, 128)]
    [DataRow(128, null)]
    public void UnequalResolvedBatches_AreRejectedBeforeNativeLoading(int? batchSize, int? microBatchSize)
    {
        NotSupportedException exception = Assert.ThrowsExactly<NotSupportedException>(
            () => new LLamaEmbeddingGenerator(Model, new()
            {
                BatchSize = batchSize, MicroBatchSize = microBatchSize
            }));
        StringAssert.Contains(exception.Message, "equal resolved BatchSize and MicroBatchSize");
        StringAssert.Contains(exception.Message, "128");
        StringAssert.Contains(exception.Message, "512");
    }

    [TestMethod]
    [DataRow(LLamaPoolingType.Mean)]
    [DataRow(LLamaPoolingType.CLS)]
    [DataRow(LLamaPoolingType.Last)]
    public void EffectiveSequencePooling_IsAccepted(LLamaPoolingType pooling)
    {
        LLamaEmbeddingGenerator.ValidateSequencePooling(pooling);
    }

    [TestMethod]
    [DataRow(LLamaPoolingType.None)]
    [DataRow(LLamaPoolingType.Rank)]
    [DataRow(LLamaPoolingType.Unspecified)]
    [DataRow((LLamaPoolingType)(-2))]
    [DataRow((LLamaPoolingType)int.MaxValue)]
    public void EffectiveNonSequencePooling_IsRejected(LLamaPoolingType pooling)
    {
        NotSupportedException exception = Assert.ThrowsExactly<NotSupportedException>(
            () => LLamaEmbeddingGenerator.ValidateSequencePooling(pooling));
        StringAssert.Contains(exception.Message, $"Effective model-default pooling '{pooling}'");
        StringAssert.Contains(exception.Message, "Supported model-default sequence pooling (Mean, CLS, or Last) is required");
    }
}
