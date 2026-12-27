using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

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

    [TestMethod]
    public async Task SequenceVectors_PreserveInputOrderAndReturnedComponents()
    {
        List<string> calls = [];
        using LLamaEmbeddingGenerator generator = new((value, _) =>
        {
            calls.Add(value);
            return Task.FromResult<IReadOnlyList<float[]>>([value == "first" ? [3f, 4f, 0f] : [0f, 0f, 2f]]);
        }, Model, value => value.Length, 4096, 512);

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
        using LLamaEmbeddingGenerator generator = new((value, _) => Task.FromResult<IReadOnlyList<float[]>>(
            value == "invalid" ? Enumerable.Range(0, vectorCount).Select(_ => new float[3]).ToArray() : [new float[3]]),
            Model, value => value.Length, 4096, 512);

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
        using LLamaEmbeddingGenerator generator = new((value, _) => Task.FromResult<IReadOnlyList<float[]>>(
            [new float[value == "invalid" ? dimensions : 3]]), Model, value => value.Length, 4096, 512);

        InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => generator.GenerateAsync(["invalid"]));
        StringAssert.Contains(exception.Message, $"with {dimensions} dimensions; expected 3");
        Assert.HasCount(1, await generator.GenerateAsync(["valid"]).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    [DataRow(1024, 512, 511)]
    [DataRow(1024, 512, 512)]
    [DataRow(256, 512, 255)]
    [DataRow(256, 512, 256)]
    public async Task InputsWithinContextAndBatchLimits_AreEmbedded(int contextSize, int batchSize, int tokenCount)
    {
        List<string> calls = [];
        using LLamaEmbeddingGenerator generator = CreateRecordingGenerator(calls, _ => tokenCount, (uint)contextSize, (uint)batchSize);

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(["input"]);

        CollectionAssert.AreEqual(new[] { "input" }, calls);
        Assert.HasCount(1, result);
        Assert.IsNotNull(result.Usage);
        Assert.AreEqual((long)tokenCount, result.Usage.InputTokenCount);
        Assert.AreEqual((long)tokenCount, result.Usage.TotalTokenCount);
    }

    [TestMethod]
    [DataRow(1024, 512, 513, "batch limit of 512")]
    [DataRow(256, 512, 257, "longer than the context window of 256")]
    [DataRow(256, 64, 257, "longer than the context window of 256")]
    public async Task OversizedInput_IsRejectedBeforeEmbeddingAndReleasesPermit(
        int contextSize, int batchSize, int tokenCount, string expectedMessage)
    {
        List<string> calls = [];
        using LLamaEmbeddingGenerator generator = CreateRecordingGenerator(
            calls, value => value == "oversized" ? tokenCount : 1, (uint)contextSize, (uint)batchSize);

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => generator.GenerateAsync(["oversized"]));

        Assert.AreEqual("values", exception.ParamName);
        StringAssert.Contains(exception.Message, "index 0");
        StringAssert.Contains(exception.Message, $"{tokenCount} tokens");
        StringAssert.Contains(exception.Message, expectedMessage);
        if (tokenCount <= contextSize)
        {
            StringAssert.Contains(exception.Message, "Increase BatchSize and MicroBatchSize together");
            StringAssert.Contains(exception.Message, $"configured context limit of {contextSize}");
        }

        Assert.HasCount(0, calls);
        Assert.HasCount(1, await generator.GenerateAsync(["valid"]).WaitAsync(TimeSpan.FromSeconds(10)));
        CollectionAssert.AreEqual(new[] { "valid" }, calls);
    }

    [TestMethod]
    [DataRow(2048)]
    [DataRow(4096)]
    public async Task LargerContextWithDefaultBatches_StillRejectsInputsAbove512Tokens(int contextSize)
    {
        LLamaEmbeddingGenerator.ExecutionParameters parameters = LLamaEmbeddingGenerator.ValidateOptions(
            Model, new() { ContextSize = contextSize });
        List<string> calls = [];
        using LLamaEmbeddingGenerator generator = CreateRecordingGenerator(calls, _ => 513, parameters.ContextSize, parameters.ResolvedBatchSize);

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => generator.GenerateAsync(["input"]));

        StringAssert.Contains(exception.Message, "batch limit of 512");
        Assert.HasCount(0, calls);
    }

    [TestMethod]
    public async Task LargerEqualBatches_AcceptPreviouslyRejectedInput()
    {
        LLamaEmbeddingGenerator.ExecutionParameters defaults = LLamaEmbeddingGenerator.ValidateOptions(Model, null);
        LLamaEmbeddingGenerator.ExecutionParameters larger = LLamaEmbeddingGenerator.ValidateOptions(
            Model, new() { BatchSize = 1024, MicroBatchSize = 1024 });
        List<string> calls = [];
        using LLamaEmbeddingGenerator defaultGenerator = CreateRecordingGenerator(calls, _ => 600, defaults.ContextSize, defaults.ResolvedBatchSize);
        using LLamaEmbeddingGenerator largerGenerator = CreateRecordingGenerator(calls, _ => 600, larger.ContextSize, larger.ResolvedBatchSize);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => defaultGenerator.GenerateAsync(["input"]));
        Assert.HasCount(0, calls);
        Assert.HasCount(1, await largerGenerator.GenerateAsync(["input"]));
        CollectionAssert.AreEqual(new[] { "input" }, calls);
    }

    [TestMethod]
    [DataRow(513, "batch limit of 512")]
    [DataRow(1025, "longer than the context window of 1024")]
    public async Task MultipleInputs_StopBeforeEmbeddingOffendingInputAndReturnNoPartialResult(
        int oversizedTokens, string expectedMessage)
    {
        List<string> calls = [];
        List<string> tokenized = [];
        using LLamaEmbeddingGenerator generator = CreateRecordingGenerator(calls, value =>
        {
            tokenized.Add(value);
            return value == "oversized" ? oversizedTokens : 512;
        }, 1024, 512);

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => generator.GenerateAsync(["first", "oversized", "third"]));

        Assert.AreEqual("values", exception.ParamName);
        StringAssert.Contains(exception.Message, "index 1");
        StringAssert.Contains(exception.Message, $"{oversizedTokens} tokens");
        StringAssert.Contains(exception.Message, expectedMessage);
        CollectionAssert.AreEqual(new[] { "first", "oversized" }, tokenized);
        CollectionAssert.AreEqual(new[] { "first" }, calls);
    }

    [TestMethod]
    public async Task MultipleInputs_ApplyLimitsIndependentlyAndSumActualTokenCounts()
    {
        List<string> calls = [];
        using LLamaEmbeddingGenerator generator = CreateRecordingGenerator(
            calls, value => value == "first" ? 511 : 512, 512, 512);

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(["first", "second"]);

        CollectionAssert.AreEqual(new[] { "first", "second" }, calls);
        Assert.HasCount(2, result);
        Assert.IsNotNull(result.Usage);
        Assert.AreEqual(1023L, result.Usage.InputTokenCount);
        Assert.AreEqual(1023L, result.Usage.TotalTokenCount);
    }

    [TestMethod]
    public async Task TokenizationFailure_PropagatesWithoutEmbeddingAndReleasesPermit()
    {
        InvalidOperationException failure = new("Tokenization failed.");
        List<string> calls = [];
        using LLamaEmbeddingGenerator generator = CreateRecordingGenerator(
            calls, value => value == "invalid" ? throw failure : 1, 512, 512);

        InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => generator.GenerateAsync(["invalid"]));

        Assert.AreSame(failure, actual);
        Assert.HasCount(0, calls);
        Assert.HasCount(1, await generator.GenerateAsync(["valid"]).WaitAsync(TimeSpan.FromSeconds(10)));
        CollectionAssert.AreEqual(new[] { "valid" }, calls);
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public async Task ExplicitDimensionsBelow64_AreRejectedEvenWhenMatchingTheDefault(int dimensions)
    {
        List<string> calls = [];
        int tokenizations = 0;
        using LLamaEmbeddingGenerator generator = CreateRecordingGenerator(calls, _ =>
        {
            tokenizations++;
            return 1;
        }, 4096, 512);
        EmbeddingGenerationOptions options = new() { Dimensions = dimensions };

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() => generator.GenerateAsync(["input"], options));
        Assert.AreEqual("options", exception.ParamName);
        Assert.AreEqual(0, tokenizations);
        Assert.HasCount(0, calls);
        Assert.HasCount(1, await generator.GenerateAsync(["input"]));
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(null, true)]
    [DataRow(64, true)]
    [DataRow(65, true)]
    [DataRow(127, true)]
    [DataRow(128, true)]
    public async Task DimensionRequests_ReturnNormalizedPrefixesAndPreserveDefaults(int? dimensions, bool supplyOptions)
    {
        float[] first = new float[ReductionModel.Embedding!.DefaultDimensions!.Value];
        first[0] = 3f / 13;
        first[1] = 4f / 13;
        first[64] = 12f / 13;
        float[] second = new float[ReductionModel.Embedding!.DefaultDimensions!.Value];
        second[1] = 1;
        float[] originalFirst = (float[])first.Clone();
        float[] originalSecond = (float[])second.Clone();
        List<string> calls = [];
        using LLamaEmbeddingGenerator generator = new((value, _) =>
        {
            calls.Add(value);
            return Task.FromResult<IReadOnlyList<float[]>>([value == "first" ? first : second]);
        }, ReductionModel, value => value.Length, 512, 512);

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(
            ["first", "second"], supplyOptions ? new() { Dimensions = dimensions } : null);

        int expectedWidth = dimensions ?? ReductionModel.Embedding!.DefaultDimensions!.Value;
        Assert.HasCount(2, result);
        CollectionAssert.AreEqual(new[] { "first", "second" }, calls);
        Assert.AreEqual(expectedWidth, result[0].Vector.Length);
        Assert.AreEqual(expectedWidth, result[1].Vector.Length);
        Assert.AreEqual(expectedWidth == 64 ? 0.6f : first[0], result[0].Vector.Span[0], 0.000001f);
        Assert.AreEqual(expectedWidth == 64 ? 0.8f : first[1], result[0].Vector.Span[1], 0.000001f);
        Assert.AreEqual(1f, result[1].Vector.Span[1]);
        for (int i = 2; i < expectedWidth; i++)
        {
            Assert.AreEqual(first[i], result[0].Vector.Span[i], 0.000001f);
            Assert.AreEqual(second[i], result[1].Vector.Span[i]);
        }

        double squaredNorm = result[0].Vector.ToArray().Sum(component => (double)component * component);
        Assert.AreEqual(1d, Math.Sqrt(squaredNorm), 0.000001d);
        CollectionAssert.AreEqual(originalFirst, first);
        CollectionAssert.AreEqual(originalSecond, second);
        if (expectedWidth == ReductionModel.Embedding!.DefaultDimensions!.Value)
        {
            CollectionAssert.AreEqual(originalFirst, result[0].Vector.ToArray());
            CollectionAssert.AreEqual(originalSecond, result[1].Vector.ToArray());
        }

        Assert.IsNotNull(result.Usage);
        Assert.AreEqual(11L, result.Usage.InputTokenCount);
        Assert.AreEqual(11L, result.Usage.TotalTokenCount);
    }

    [TestMethod]
    [DataRow(int.MinValue)]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(63)]
    [DataRow(129)]
    [DataRow(int.MaxValue)]
    public async Task InvalidDimensions_FailBeforeEnumerationTokenizationOrEmbedding(int dimensions)
    {
        int enumerations = 0;
        int tokenizations = 0;
        int embeddings = 0;
        IEnumerable<string> values = new[] { "input" }.Select(value =>
        {
            enumerations++;
            return value;
        });
        using LLamaEmbeddingGenerator generator = new((_, _) =>
        {
            embeddings++;
            return Task.FromResult<IReadOnlyList<float[]>>([new float[ReductionModel.Embedding!.DefaultDimensions!.Value]]);
        }, ReductionModel, _ => ++tokenizations, 512, 512);

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(
            () => generator.GenerateAsync(values, new() { Dimensions = dimensions }));

        // Microsoft options rejects nonpositive dimensions before the generator receives them.
        if (dimensions > 0)
        {
            Assert.AreEqual(typeof(ArgumentException), exception.GetType());
            Assert.AreEqual("options", exception.ParamName);
            StringAssert.Contains(exception.Message, ReductionModel.Id);
            StringAssert.Contains(exception.Message, "from 64 to 128");
        }
        else
        {
            Assert.IsInstanceOfType<ArgumentOutOfRangeException>(exception);
        }
        Assert.AreEqual(0, enumerations);
        Assert.AreEqual(0, tokenizations);
        Assert.AreEqual(0, embeddings);
        Assert.HasCount(1, await generator.GenerateAsync(["valid"]).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public async Task DefaultWidth64_AcceptsExplicitDefaultWithoutReduction()
    {
        ModelInfo model = new ModelInfo("minimum")
        {
            Publisher = "Test",
            Name = "Minimum",
            ContextLength = 512,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 64, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };
        float[] vector = new float[64];
        vector[0] = 3;
        vector[1] = 4;
        using LLamaEmbeddingGenerator generator = new((_, _) => Task.FromResult<IReadOnlyList<float[]>>([vector]),
            model, _ => 1, 512, 512);

        Embedding<float> result = (await generator.GenerateAsync(["input"], new() { Dimensions = 64 }))[0];

        Assert.IsFalse(generator.ModelInfo.Embedding?.SupportsDimensionReduction);
        CollectionAssert.AreEqual(vector, result.Vector.ToArray());
    }

    [TestMethod]
    [DataRow(0f)]
    [DataRow(float.Epsilon)]
    [DataRow(float.MaxValue)]
    public async Task ReducedPrefixes_HandleZeroAndExtremeNormsWithoutChangingTheSource(float scale)
    {
        float[] vector = new float[ReductionModel.Embedding!.DefaultDimensions!.Value];
        vector[0] = scale;
        vector[1] = scale;
        vector[^1] = 1;
        float[] original = (float[])vector.Clone();
        using LLamaEmbeddingGenerator generator = new((_, _) => Task.FromResult<IReadOnlyList<float[]>>([vector]),
            ReductionModel, _ => 1, 512, 512);

        Embedding<float> result = (await generator.GenerateAsync(["input"], new() { Dimensions = 64 }))[0];

        float expected = scale == 0 ? 0 : (float)Math.Sqrt(0.5);
        Assert.AreEqual(expected, result.Vector.Span[0], 0.000001f);
        Assert.AreEqual(expected, result.Vector.Span[1], 0.000001f);
        Assert.IsTrue(result.Vector.ToArray().All(float.IsFinite));
        Assert.IsTrue(result.Vector.Span[2..].ToArray().All(component => component == 0));
        CollectionAssert.AreEqual(original, vector);
    }

    [TestMethod]
    [DataRow(0, 128)]
    [DataRow(2, 128)]
    [DataRow(1, 0)]
    [DataRow(1, 64)]
    [DataRow(1, 127)]
    [DataRow(1, 129)]
    public async Task ReducedRequests_ValidateNativeCountAndWidthBeforeTruncation(int count, int width)
    {
        using LLamaEmbeddingGenerator generator = new((value, _) => Task.FromResult<IReadOnlyList<float[]>>(
            value == "invalid" ? Enumerable.Range(0, count).Select(_ => new float[width]).ToArray() : [new float[128]]),
            ReductionModel, _ => 1, 512, 512);

        InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => generator.GenerateAsync(["invalid"], new() { Dimensions = 64 }));

        StringAssert.Contains(exception.Message, count == 1 ? $"with {width} dimensions; expected 128" : $"returned {count} embedding vectors");
        Embedding<float> result = (await generator.GenerateAsync(["valid"], new() { Dimensions = 64 })
            .WaitAsync(TimeSpan.FromSeconds(10)))[0];
        Assert.AreEqual(64, result.Vector.Length);
    }

    [TestMethod]
    [DataRow(3, true)]
    [DataRow(64, true)]
    [DataRow(65, false)]
    [DataRow(128, false)]
    [DataRow(128, true)]
    public void GeneratorMetadata_ReportsLocalReductionAndPreservesProperties(int width, bool declaredSupport)
    {
        object evidence = new();
        ModelInfo model = new ModelInfo("metadata")
        {
            Publisher = "Test",
            Name = "Metadata",
            ContextLength = 512,
            Properties = new Dictionary<string, object> { ["evidence"] = evidence },
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = width, SupportsDimensionReduction = declaredSupport },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };
        using LLamaEmbeddingGenerator generator = new((_, _) => Task.FromResult<IReadOnlyList<float[]>>([new float[width]]),
            model, _ => 1, 512, 512);

        ModelInfo snapshot = generator.ModelInfo;
        Assert.AreEqual(width > 64, snapshot.Embedding?.SupportsDimensionReduction);
        Assert.AreEqual(model.Publisher, snapshot.Publisher);
        Assert.AreEqual(model.Id, snapshot.Id);
        Assert.AreEqual(model.Name, snapshot.Name);
        Assert.AreEqual(model.ContextLength!.Value, snapshot.ContextLength!.Value);
        Assert.AreEqual(width, snapshot.Embedding!.DefaultDimensions!.Value);
        Assert.AreSame(evidence, snapshot.Properties!["evidence"]);
        Assert.AreSame(snapshot, generator.GetService(typeof(ModelInfo)));
        Assert.AreEqual(declaredSupport, model.Embedding?.SupportsDimensionReduction);
        if (declaredSupport == (width > 64))
        {
            Assert.AreSame(model, snapshot);
        }
    }

    private static LLamaEmbeddingGenerator CreateRecordingGenerator(
        List<string> calls, Func<string, int> countTokens, uint contextSize, uint batchSize) => new((value, _) =>
        {
            calls.Add(value);
            return Task.FromResult<IReadOnlyList<float[]>>([new float[Model.Embedding!.DefaultDimensions!.Value]]);
        }, Model, countTokens, contextSize, batchSize);
}
