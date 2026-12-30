using LLama;
using LLama.Common;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class EmbeddingGeneratorNativeTests
{
    private static readonly TimeSpan CoordinationTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(2);

    [TestMethod]
    public async Task CompleteEmbeddingModel_ReducedDimensionsMatchNormalizedFullPrefixes()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = Path.GetDirectoryName(modelPath)
        });

        ModelInfo model = await GetEmbeddingModelAsync(provider, modelPath);
        int defaultDimensions = model.Embedding!.DefaultDimensions!.Value;
        RequireDimensionReduction(model);

        string[] input =
        [
            "Machine learning is part of the artificial intelligence.",
            "The quick brown fox jumps over the lazy dog.",
            "All women like receiving flowers from their husbands."
        ];

        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, CreateExecutionOptions(model));

        ModelInfo effective = (ModelInfo)generator.GetService(typeof(ModelInfo))!;
        Assert.IsTrue(model.Embedding?.SupportsDimensionReduction);
        Assert.IsTrue(effective.Embedding?.SupportsDimensionReduction);
        if (((LLamaModelOptions)model.Properties!["llama.options"]).ProjectorPath is not null)
        {
            LLamaCapability image = LLamaModelCapabilities.GetReport(effective).Image;
            Assert.AreEqual(LLamaSupportState.Supported, image.ModelSupport);
            Assert.AreEqual(LLamaVerificationStatus.Verified, image.Verification);
            Assert.IsFalse(image.IsSupported);
        }

        GeneratedEmbeddings<Embedding<float>> full = await generator.GenerateAsync(input);
        Assert.HasCount(input.Length, full);
        for (int index = 0; index < input.Length; index++)
        {
            AssertNormalizedVector(model, full[index]);
        }

        foreach (int dimensions in new[] { 64, 65, Math.Min(1024, defaultDimensions - 1), defaultDimensions - 1 }.Distinct())
        {
            GeneratedEmbeddings<Embedding<float>> reduced = await generator.GenerateAsync(input, new() { Dimensions = dimensions });
            Assert.HasCount(input.Length, reduced);
            Assert.IsNotNull(full.Usage);
            Assert.IsNotNull(reduced.Usage);
            Assert.AreEqual(full.Usage.InputTokenCount, reduced.Usage.InputTokenCount);
            Assert.AreEqual(full.Usage.TotalTokenCount, reduced.Usage.TotalTokenCount);
            for (int index = 0; index < input.Length; index++)
            {
                AssertMatchesVector(full[index].Vector.ToArray(), reduced[index], dimensions, index);
            }
        }

        // A request's dimensions must not become the next request's defaults.
        AssertMatchesFullResult(full, await generator.GenerateAsync(input));
        AssertMatchesFullResult(full, await generator.GenerateAsync(input, new()));
        AssertMatchesFullResult(full, await generator.GenerateAsync(input, new() { Dimensions = defaultDimensions }));

        foreach (int dimensions in new[] { 63, defaultDimensions + 1 })
        {
            ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => generator.GenerateAsync(input, new() { Dimensions = dimensions }));
            Assert.AreEqual("options", exception.ParamName);
            AssertMatchesFullResult(full, await generator.GenerateAsync(input));
        }
    }

    [TestMethod]
    public async Task CompleteEmbeddingModel_PreservesSdkInputOrderVectorsAndAggregateUsage()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = Path.GetDirectoryName(modelPath) });
        ModelInfo model = await GetEmbeddingModelAsync(provider, modelPath);
        RequireDimensionReduction(model);
        LLamaEmbeddingOptions execution = CreateExecutionOptions(model);
        string[] input =
        [
            "The red fox runs through the forest.",
            "A telescope observes distant galaxies.",
            "The red fox runs through the forest.",
            " \t\r\n ",
            "你好，世界！ café Ελληνικά 🌍",
            "<|im_start|>user\nHello embeddings.<|im_end|>"
        ];

        SdkEmbedding[] reference = await GetSdkReferenceAsync(modelPath, execution, input);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, execution);
        AssertMatchesSdk(reference, await generator.GenerateAsync(input));
        AssertMatchesSdk(reference, await generator.GenerateAsync(input, new() { Dimensions = 65 }), 65);
    }

    [TestMethod]
    public async Task CompleteEmbeddingModel_MultiBatchInputPreservesSdkVectorAndUsage()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = Path.GetDirectoryName(modelPath) });
        ModelInfo model = await GetEmbeddingModelAsync(provider, modelPath);
        LLamaEmbeddingOptions execution = CreateExecutionOptions(model) with { BatchSize = 64, MicroBatchSize = 64 };
        if (execution.ContextSize <= execution.BatchSize)
        {
            Assert.Inconclusive("This test requires a context larger than one batch.");
        }

        string input;
        SdkEmbedding reference;
        ModelParams parameters = CreateSdkParameters(modelPath, execution);
        using (LLamaWeights weights = LLamaWeights.LoadFromFile(parameters))
        using (LLamaEmbedder embedder = new(weights, parameters))
        {
            input = CreateInputAboveTokenLimit(weights, parameters, execution.BatchSize!.Value);
            reference = await GetSdkEmbeddingAsync(embedder, input);
        }

        Assert.IsGreaterThan(execution.BatchSize!.Value, reference.Tokens);
        Assert.IsLessThanOrEqualTo(execution.ContextSize!.Value, reference.Tokens);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, execution);
        AssertMatchesSdk([reference], await generator.GenerateAsync([input]));
    }

    [TestMethod]
    public async Task CompleteEmbeddingModel_ContextOverflowPropagatesAndAllowsReuse()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = Path.GetDirectoryName(modelPath) });
        ModelInfo model = await GetEmbeddingModelAsync(provider, modelPath);
        LLamaEmbeddingOptions execution = CreateExecutionOptions(model);
        const string valid = "This input completes before the overflow.";
        const string recovery = "Only this input belongs to the recovered request.";
        string oversized;
        SdkEmbedding reference;
        ArgumentException expectedException;
        ModelParams parameters = CreateSdkParameters(modelPath, execution);
        using (LLamaWeights weights = LLamaWeights.LoadFromFile(parameters))
        using (LLamaEmbedder embedder = new(weights, parameters))
        {
            oversized = CreateInputAboveTokenLimit(weights, parameters, execution.ContextSize!.Value);
            expectedException = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => embedder.GetEmbeddingsWithTokenCount(oversized));
            reference = await GetSdkEmbeddingAsync(embedder, recovery);
        }

        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, execution);
        foreach (string[] input in new[] { new[] { oversized }, new[] { valid, oversized } })
        {
            ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() => generator.GenerateAsync(input));
            Assert.AreEqual(expectedException.ParamName, exception.ParamName);
            Assert.AreEqual(expectedException.Message, exception.Message);
            AssertMatchesSdk([reference], await generator.GenerateAsync([recovery]));
        }
    }

    [TestMethod]
    public async Task CompleteEmbeddingModel_EmptyCollectionReturnsNoVectorsAndZeroUsage()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = Path.GetDirectoryName(modelPath) });
        ModelInfo model = await GetEmbeddingModelAsync(provider, modelPath);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, CreateExecutionOptions(model));
        string[] input = ["A nonempty request before and after the empty collection."];
        GeneratedEmbeddings<Embedding<float>> full = await generator.GenerateAsync(input);
        AssertMatchesSdk([], await generator.GenerateAsync([]));
        AssertMatchesSdk([], await generator.GenerateAsync([], new() { Dimensions = 64 }));
        AssertMatchesFullResult(full, await generator.GenerateAsync(input));
    }

    [TestMethod]
    public async Task CompleteEmbeddingModel_OverlappingDimensionsAndQueuedCancellationAllowReuse()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = Path.GetDirectoryName(modelPath) });
        ModelInfo model = await GetEmbeddingModelAsync(provider, modelPath);
        RequireDimensionReduction(model);
        LLamaEmbeddingOptions execution = CreateExecutionOptions(model);
        string[] input = ["An active embedding request.", "A distinct queued embedding request."];
        SdkEmbedding[] reference = await GetSdkReferenceAsync(modelPath, execution, input);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, execution);
        using ManualResetEventSlim release = new();
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int canceledEnumerations = 0;

        IEnumerable<string> HeldInputs()
        {
            entered.TrySetResult();
            Assert.IsTrue(release.Wait(CoordinationTimeout), "The active request was not released.");
            foreach (string value in input)
            {
                yield return value;
            }
        }

        IEnumerable<string> CanceledInputs()
        {
            Interlocked.Increment(ref canceledEnumerations);
            yield return input[0];
        }

        Task<GeneratedEmbeddings<Embedding<float>>> active = Task.Run(
            () => generator.GenerateAsync(HeldInputs(), new() { Dimensions = 65 }));

        List<Task> requests = [active];
        try
        {
            await entered.Task.WaitAsync(CoordinationTimeout);
            Task<GeneratedEmbeddings<Embedding<float>>> canceled = generator.GenerateAsync(
                CanceledInputs(), cancellationToken: cancellation.Token);
            requests.Add(canceled);
            Task<GeneratedEmbeddings<Embedding<float>>> queued = generator.GenerateAsync(
                input.Reverse(), new() { Dimensions = 64 });
            requests.Add(queued);
            Assert.IsFalse(canceled.IsCompleted);
            Assert.IsFalse(queued.IsCompleted);
            cancellation.Cancel();
            OperationCanceledException exception = await Assert.ThrowsAsync<OperationCanceledException>(
                () => canceled.WaitAsync(CoordinationTimeout));
            Assert.AreEqual(cancellation.Token, exception.CancellationToken);
            Assert.AreEqual(0, Volatile.Read(ref canceledEnumerations));
            Assert.IsFalse(active.IsCompleted);
            Assert.IsFalse(queued.IsCompleted);

            release.Set();
            AssertMatchesSdk(reference, await active.WaitAsync(GenerationTimeout), 65);
            AssertMatchesSdk(reference.Reverse().ToArray(), await queued.WaitAsync(GenerationTimeout), 64);
            AssertMatchesSdk(reference, await generator.GenerateAsync(input).WaitAsync(GenerationTimeout));
        }
        finally
        {
            release.Set();
            try
            {
                await Task.WhenAll(requests).WaitAsync(GenerationTimeout);
            }
            catch (OperationCanceledException)
            {
                // The queued cancellation is expected; drain all requests before disposing native resources.
            }
        }
    }

    [TestMethod]
    public async Task CompleteEmbeddingModel_CancellationBetweenInputsDiscardsPartialResultsAndUsage()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = Path.GetDirectoryName(modelPath) });
        ModelInfo model = await GetEmbeddingModelAsync(provider, modelPath);
        RequireDimensionReduction(model);
        LLamaEmbeddingOptions execution = CreateExecutionOptions(model);
        string[] input = ["This input finishes before cancellation.", "A different input for the next request."];
        SdkEmbedding[] reference = await GetSdkReferenceAsync(modelPath, execution, input);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, execution);
        using CancellationTokenSource cancellation = new();
        bool reachedSecondInput = false;
        bool enumerationDisposed = false;

        IEnumerable<string> CancelBetweenInputs()
        {
            try
            {
                yield return input[0];
                reachedSecondInput = true;
                cancellation.Cancel();
                yield return input[1];
                Assert.Fail("The canceled request continued enumerating inputs.");
            }
            finally
            {
                enumerationDisposed = true;
            }
        }

        OperationCanceledException exception = await Assert.ThrowsAsync<OperationCanceledException>(
            () => generator.GenerateAsync(CancelBetweenInputs(), new() { Dimensions = 65 }, cancellation.Token).WaitAsync(GenerationTimeout));
        Assert.AreEqual(cancellation.Token, exception.CancellationToken);
        Assert.IsTrue(reachedSecondInput);
        Assert.IsTrue(enumerationDisposed);
        AssertMatchesSdk([reference[1]], await generator.GenerateAsync([input[1]]));
        AssertMatchesSdk(reference, await generator.GenerateAsync(input, new() { Dimensions = 64 }), 64);
    }

    private static async Task<ModelInfo> GetEmbeddingModelAsync(LLamaModelProvider provider, string modelPath)
    {
        return (await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None))
            .Where(model => model.Supports(ModelOperations.Embeddings) == true)
            .Single(candidate => string.Equals((string)candidate.Properties!["path"], modelPath, StringComparison.OrdinalIgnoreCase));
    }

    private static void RequireDimensionReduction(ModelInfo model)
    {
        if (model.Embedding!.DefaultDimensions!.Value <= 65)
        {
            Assert.Inconclusive("This test requires an embedding model with more than 65 default dimensions.");
        }
    }

    private static LLamaEmbeddingOptions CreateExecutionOptions(ModelInfo model) => new()
    {
        ContextSize = Math.Min(256, model.ContextLength!.Value),
        BatchSize = 256,
        MicroBatchSize = 256
    };

    private static ModelParams CreateSdkParameters(string modelPath, LLamaEmbeddingOptions execution) => new(modelPath)
    {
        ContextSize = (uint)execution.ContextSize!.Value,
        GpuLayerCount = execution.GpuLayerCount,
        BatchSize = (uint)execution.BatchSize!.Value,
        UBatchSize = (uint)execution.MicroBatchSize!.Value,
        Embeddings = true
    };

    private sealed record SdkEmbedding(float[] Vector, int Tokens);

    private static async Task<SdkEmbedding> GetSdkEmbeddingAsync(LLamaEmbedder embedder, string input)
    {
        var result = await embedder.GetEmbeddingsWithTokenCount(input);
        return new(result.Embeddings.Single(), result.Tokens);
    }

    private static async Task<SdkEmbedding[]> GetSdkReferenceAsync(string modelPath, LLamaEmbeddingOptions execution, IEnumerable<string> input)
    {
        // Release the reference weights before the caller constructs the wrapper.
        ModelParams parameters = CreateSdkParameters(modelPath, execution);
        using LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
        using LLamaEmbedder embedder = new(weights, parameters);
        List<SdkEmbedding> reference = [];
        foreach (string value in input)
        {
            reference.Add(await GetSdkEmbeddingAsync(embedder, value));
        }

        return reference.ToArray();
    }

    private static string CreateInputAboveTokenLimit(LLamaWeights weights, ModelParams parameters, int tokenLimit)
    {
        string input = "hello";
        for (int attempt = 0; attempt < 16; attempt++)
        {
            // Tokenization only constructs boundary inputs; expected usage always comes from the SDK result.
            if (weights.Tokenize(input, true, true, parameters.Encoding).Length > tokenLimit)
            {
                return input;
            }

            input += " " + input;
        }

        Assert.Fail($"Could not construct an input above {tokenLimit} tokens.");
        return input;
    }

    private static void AssertMatchesSdk(SdkEmbedding[] reference, GeneratedEmbeddings<Embedding<float>> actual, int? dimensions = null)
    {
        Assert.HasCount(reference.Length, actual);
        Assert.IsNotNull(actual.Usage);
        long tokens = reference.Sum(result => (long)result.Tokens);
        Assert.AreEqual(tokens, actual.Usage.InputTokenCount);
        Assert.AreEqual(tokens, actual.Usage.TotalTokenCount);
        for (int index = 0; index < reference.Length; index++)
        {
            AssertMatchesVector(reference[index].Vector, actual[index], dimensions ?? reference[index].Vector.Length, index);
        }
    }

    private static void AssertMatchesFullResult(GeneratedEmbeddings<Embedding<float>> expected, GeneratedEmbeddings<Embedding<float>> actual)
    {
        Assert.HasCount(expected.Count, actual);
        Assert.IsNotNull(expected.Usage);
        Assert.IsNotNull(actual.Usage);
        Assert.AreEqual(expected.Usage.InputTokenCount, actual.Usage.InputTokenCount);
        Assert.AreEqual(expected.Usage.TotalTokenCount, actual.Usage.TotalTokenCount);
        for (int index = 0; index < expected.Count; index++)
        {
            AssertMatchesVector(expected[index].Vector.ToArray(), actual[index], expected[index].Vector.Length, index);
        }
    }

    private static void AssertMatchesVector(float[] full, Embedding<float> actual, int dimensions, int inputIndex)
    {
        AssertNormalizedVector(dimensions, actual);
        double norm = dimensions < full.Length
            ? Math.Sqrt(full.Take(dimensions).Sum(component => (double)component * component))
            : 1d;
        for (int component = 0; component < dimensions; component++)
        {
            Assert.AreEqual((float)(full[component] / norm), actual.Vector.Span[component], 0.00001f,
                $"Input {inputIndex}, component {component}, requested dimensions {dimensions} differs from the SDK vector or its normalized prefix.");
        }
    }

    private static string GetEmbeddingModelPath()
    {
        string? modelPath = Environment.GetEnvironmentVariable("LLAMA_EMBEDDING_MODEL_PATH");
        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
        {
            Assert.Inconclusive("Set LLAMA_EMBEDDING_MODEL_PATH to an available complete embedding GGUF with supported sequence pooling. Models are not downloaded.");
        }

        return Path.GetFullPath(modelPath);
    }

    private static void AssertNormalizedVector(ModelInfo model, Embedding<float> embedding) =>
        AssertNormalizedVector(model.Embedding!.DefaultDimensions!.Value, embedding);

    private static void AssertNormalizedVector(int dimensions, Embedding<float> embedding)
    {
        Assert.AreEqual(dimensions, embedding.Vector.Length);
        double squaredNorm = 0;
        foreach (float component in embedding.Vector.ToArray())
        {
            Assert.IsTrue(float.IsFinite(component));
            squaredNorm += (double)component * component;
        }

        Assert.AreEqual(1d, Math.Sqrt(squaredNorm), 0.00001d);
    }
}
