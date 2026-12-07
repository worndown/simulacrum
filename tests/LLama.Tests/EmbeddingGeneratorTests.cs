using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingGeneratorTests
{
    private static readonly IEmbeddingModelInfo Model = new EmbeddingModelInfo(
        "Test", "embedding", "Embedding", 4096, 3,
        properties: new Dictionary<string, object>
        {
            ["path"] = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.gguf")
        });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DefaultOptions_UseModelContextAndIndependentSdkBatchDefaults(bool explicitOptions)
    {
        LlamaEmbeddingGenerator.ExecutionParameters parameters = LlamaEmbeddingGenerator.ValidateOptions(Model, explicitOptions ? new() : null);

        Assert.AreEqual(Model.Properties!["path"], parameters.ModelPath);
        Assert.AreEqual(4096u, parameters.ContextSize);
        Assert.AreEqual(-1, parameters.GpuLayerCount);
        Assert.IsNull(parameters.BatchSize);
        Assert.IsNull(parameters.UBatchSize);
        Assert.AreEqual(512u, parameters.ResolvedBatchSize);
        Assert.AreEqual(512u, parameters.ResolvedUBatchSize);
        Assert.AreEqual(LLamaPoolingType.Unspecified, parameters.PoolingType);
        Assert.AreEqual(LLamaAttentionType.Unspecified, parameters.AttentionType);
    }

    [TestMethod]
    [DataRow(LLamaEmbeddingPooling.Auto, LLamaPoolingType.Unspecified)]
    [DataRow(LLamaEmbeddingPooling.Mean, LLamaPoolingType.Mean)]
    [DataRow(LLamaEmbeddingPooling.Cls, LLamaPoolingType.CLS)]
    [DataRow(LLamaEmbeddingPooling.Last, LLamaPoolingType.Last)]
    public void PoolingOptions_MapToNativeValues(LLamaEmbeddingPooling pooling, LLamaPoolingType expected)
    {
        LlamaEmbeddingGenerator.ExecutionParameters parameters = LlamaEmbeddingGenerator.ValidateOptions(Model, new() { Pooling = pooling });
        Assert.AreEqual(expected, parameters.PoolingType);
    }

    [TestMethod]
    [DataRow(LLamaEmbeddingAttention.Auto, LLamaAttentionType.Unspecified)]
    [DataRow(LLamaEmbeddingAttention.Causal, LLamaAttentionType.Causal)]
    [DataRow(LLamaEmbeddingAttention.NonCausal, LLamaAttentionType.NonCausal)]
    public void AttentionOptions_MapToNativeValues(LLamaEmbeddingAttention attention, LLamaAttentionType expected)
    {
        LlamaEmbeddingGenerator.ExecutionParameters parameters = LlamaEmbeddingGenerator.ValidateOptions(Model, new() { Attention = attention });
        Assert.AreEqual(expected, parameters.AttentionType);
    }

    [TestMethod]
    [DataRow(1, -1, 1)]
    [DataRow(1024, 0, 128)]
    [DataRow(4096, 12, 1024)]
    public void ExplicitSizesAndGpuLayers_AreApplied(int contextSize, int gpuLayers, int batchSize)
    {
        LlamaEmbeddingGenerator.ExecutionParameters parameters = LlamaEmbeddingGenerator.ValidateOptions(Model, new()
        {
            ContextSize = contextSize,
            GpuLayerCount = gpuLayers,
            BatchSize = batchSize,
            MicroBatchSize = batchSize,
            Pooling = LLamaEmbeddingPooling.Last,
            Attention = LLamaEmbeddingAttention.Causal,
        });

        Assert.AreEqual((uint)contextSize, parameters.ContextSize);
        Assert.AreEqual(gpuLayers, parameters.GpuLayerCount);
        Assert.AreEqual((uint?)batchSize, parameters.BatchSize);
        Assert.AreEqual((uint?)batchSize, parameters.UBatchSize);
        Assert.AreEqual(LLamaPoolingType.Last, parameters.PoolingType);
        Assert.AreEqual(LLamaAttentionType.Causal, parameters.AttentionType);
    }

    [TestMethod]
    [DataRow(null, 512)]
    [DataRow(512, null)]
    public void NullBatchSize_RetainsItsSdkDefaultIndependently(int? batchSize, int? microBatchSize)
    {
        LlamaEmbeddingGenerator.ExecutionParameters parameters = LlamaEmbeddingGenerator.ValidateOptions(Model, new()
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
        [new LLamaEmbeddingOptions { Pooling = (LLamaEmbeddingPooling)(-1) }, "Pooling"],
        [new LLamaEmbeddingOptions { Pooling = (LLamaEmbeddingPooling)4 }, "Pooling"],
        [new LLamaEmbeddingOptions { Pooling = (LLamaEmbeddingPooling)int.MaxValue }, "Pooling"],
        [new LLamaEmbeddingOptions { Attention = (LLamaEmbeddingAttention)(-1) }, "Attention"],
        [new LLamaEmbeddingOptions { Attention = (LLamaEmbeddingAttention)3 }, "Attention"],
        [new LLamaEmbeddingOptions { Attention = (LLamaEmbeddingAttention)int.MaxValue }, "Attention"],
    ];

    [TestMethod]
    [DynamicData(nameof(InvalidOptions))]
    public void InvalidOptions_FailBeforeNativeLoading(LLamaEmbeddingOptions options, string parameterName)
    {
        Assert.IsFalse(File.Exists((string)Model.Properties!["path"]));
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new LlamaEmbeddingGenerator(Model, options));
        Assert.AreEqual(parameterName, exception.ParamName);
    }

    [TestMethod]
    public void NullModel_FailsBeforeNativeLoading()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new LlamaEmbeddingGenerator(null!));
    }

    [TestMethod]
    public void UnnormalizedOutput_IsRejectedBeforeNativeLoading()
    {
        NotSupportedException exception = Assert.ThrowsExactly<NotSupportedException>(
            () => new LlamaEmbeddingGenerator(Model, new() { Normalize = false }));
        StringAssert.Contains(exception.Message, "Normalize = false");
        StringAssert.Contains(exception.Message, "L2-normalizes");
    }

    [TestMethod]
    [DataRow(512, 128)]
    [DataRow(128, 512)]
    [DataRow(null, 128)]
    [DataRow(128, null)]
    public void UnequalResolvedBatches_AreRejectedBeforeNativeLoading(int? batchSize, int? microBatchSize)
    {
        NotSupportedException exception = Assert.ThrowsExactly<NotSupportedException>(
            () => new LlamaEmbeddingGenerator(Model, new()
            {
                BatchSize = batchSize, MicroBatchSize = microBatchSize, Attention = LLamaEmbeddingAttention.Causal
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
        LlamaEmbeddingGenerator.ValidateSequencePooling(pooling);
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
            () => LlamaEmbeddingGenerator.ValidateSequencePooling(pooling));
        StringAssert.Contains(exception.Message, "Mean, Cls, or Last");
    }

    [TestMethod]
    public async Task SequenceVectors_PreserveInputOrderAndReturnedComponents()
    {
        List<string> calls = [];
        using LlamaEmbeddingGenerator generator = new((value, _) =>
        {
            calls.Add(value);
            return Task.FromResult<IReadOnlyList<float[]>>([value == "first" ? [3f, 4f, 0f] : [0f, 0f, 2f]]);
        }, Model);

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(["first", "second"]);
        CollectionAssert.AreEqual(new[] { "first", "second" }, calls);
        Assert.HasCount(2, result);
        CollectionAssert.AreEqual(new[] { 3f, 4f, 0f }, result[0].Vector.ToArray());
        CollectionAssert.AreEqual(new[] { 0f, 0f, 2f }, result[1].Vector.ToArray());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task UnexpectedVectorCount_IsRejectedAndReleasesPermit(int vectorCount)
    {
        using LlamaEmbeddingGenerator generator = new((value, _) => Task.FromResult<IReadOnlyList<float[]>>(
            value == "invalid" ? Enumerable.Range(0, vectorCount).Select(_ => new float[3]).ToArray() : [new float[3]]), Model);

        InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => generator.GenerateAsync(["invalid"]));
        StringAssert.Contains(exception.Message, $"returned {vectorCount} embedding vectors");
        Assert.HasCount(1, await generator.GenerateAsync(["valid"]).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    [DataRow(4)]
    public async Task UnexpectedVectorWidth_IsRejectedAndReleasesPermit(int dimensions)
    {
        using LlamaEmbeddingGenerator generator = new((value, _) => Task.FromResult<IReadOnlyList<float[]>>(
            [new float[value == "invalid" ? dimensions : 3]]), Model);

        InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => generator.GenerateAsync(["invalid"]));
        StringAssert.Contains(exception.Message, $"with {dimensions} dimensions; expected 3");
        Assert.HasCount(1, await generator.GenerateAsync(["valid"]).WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
