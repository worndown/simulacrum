using System.Globalization;
using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class EmbeddingGeneratorNativeTests
{
    [TestMethod]
    public async Task CompleteEmbeddingModel_ReducedDimensionsMatchNormalizedFullPrefixes()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = Path.GetDirectoryName(modelPath)
        });
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(
            candidate => string.Equals((string)candidate.Properties!["path"], modelPath, StringComparison.OrdinalIgnoreCase));
        if (model.Embedding!.DefaultDimensions!.Value <= 64)
        {
            Assert.Inconclusive("This test requires an embedding model with more than 64 default dimensions.");
        }

        string[] input =
        [
            "Machine learning is part of the artificial intelligence.",
            "The quick brown fox jumps over the lazy dog.",
            "All women like receiving flowers from their husbands."
        ];
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, new()
        {
            ContextSize = Math.Min(256, model.ContextLength!.Value),
            BatchSize = 256,
            MicroBatchSize = 256
        });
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
        GeneratedEmbeddings<Embedding<float>> explicitDefault = await generator.GenerateAsync(input, new() { Dimensions = model.Embedding!.DefaultDimensions!.Value });
        Assert.HasCount(input.Length, full);
        Assert.HasCount(input.Length, explicitDefault);
        for (int index = 0; index < input.Length; index++)
        {
            AssertNormalizedVector(model, full[index]);
            AssertNormalizedVector(model, explicitDefault[index]);
            for (int i = 0; i < model.Embedding!.DefaultDimensions!.Value; i++)
            {
                Assert.AreEqual(full[index].Vector.Span[i], explicitDefault[index].Vector.Span[i], 0.00001f);
            }
        }

        foreach (int dimensions in new[] { 64, Math.Min(1024, model.Embedding!.DefaultDimensions!.Value - 1), model.Embedding!.DefaultDimensions!.Value - 1 }.Distinct())
        {
            GeneratedEmbeddings<Embedding<float>> reduced = await generator.GenerateAsync(input, new() { Dimensions = dimensions });
            Assert.HasCount(input.Length, reduced);
            Assert.IsNotNull(full.Usage);
            Assert.IsNotNull(reduced.Usage);
            Assert.AreEqual(full.Usage.InputTokenCount, reduced.Usage.InputTokenCount);
            Assert.AreEqual(full.Usage.TotalTokenCount, reduced.Usage.TotalTokenCount);
            for (int index = 0; index < input.Length; index++)
            {
                AssertNormalizedVector(dimensions, reduced[index]);
                float[] prefix = full[index].Vector.Span[..dimensions].ToArray();
                double norm = Math.Sqrt(prefix.Sum(component => (double)component * component));
                for (int i = 0; i < dimensions; i++)
                {
                    Assert.AreEqual((float)(prefix[i] / norm), reduced[index].Vector.Span[i], 0.00001f,
                        $"Input {index}, component {i}, requested dimensions {dimensions} differs from the normalized full prefix.");
                }
            }
        }
    }

    [TestMethod]
    public async Task CompleteEmbeddingModel_RejectsBatchAndContextOverflowAndMatchesFullBatchReference()
    {
        string modelPath = GetEmbeddingModelPath();
        using LLamaModelProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = Path.GetDirectoryName(modelPath)
        });
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);

        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(
            candidate => string.Equals((string)candidate.Properties!["path"], modelPath, StringComparison.OrdinalIgnoreCase));
        string architecture = (string)model.Properties!["arch"];
        LLamaPoolingType declaredPooling = (LLamaPoolingType)int.Parse(
            (string)model.Properties[$"{architecture}.pooling_type"], CultureInfo.InvariantCulture);

        // Guard the defaults used by model-free validation against changes to the pinned SDK.
        LLamaEmbeddingGenerator.ExecutionParameters defaults = LLamaEmbeddingGenerator.ValidateOptions(model, null);
        ModelParams parameters = new(modelPath);
        Assert.AreEqual(parameters.BatchSize, defaults.ResolvedBatchSize);
        Assert.AreEqual(parameters.UBatchSize, defaults.ResolvedUBatchSize);
        Assert.AreEqual(LLamaPoolingType.Unspecified, parameters.PoolingType);
        Assert.AreEqual(LLamaAttentionType.Unspecified, parameters.AttentionType);
        parameters.ContextSize = 256;
        parameters.GpuLayerCount = 0;
        parameters.BatchSize = 256;
        parameters.UBatchSize = 256;
        parameters.Embeddings = true;

        using LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
        using (LLamaContext context = weights.CreateContext(parameters))
        {
            Assert.AreEqual(declaredPooling, context.NativeHandle.PoolingType);
            LLamaEmbeddingGenerator.ValidateSequencePooling(context.NativeHandle.PoolingType);
        }

        string longInput = CreateInputAboveTokenLimit(weights, parameters, 64);
        int longInputTokens = weights.Tokenize(longInput, true, true, parameters.Encoding).Length;
        Assert.IsGreaterThan(64, longInputTokens);
        Assert.IsLessThanOrEqualTo(256, longInputTokens);
        string oversized = CreateInputAboveTokenLimit(weights, parameters, 256);
        int oversizedTokens = weights.Tokenize(oversized, true, true, parameters.Encoding).Length;
        Assert.IsGreaterThan(256, oversizedTokens);
        const string shortInput = "Hello embeddings.";
        int shortInputTokens = weights.Tokenize(shortInput, true, true, parameters.Encoding).Length;
        Assert.IsLessThanOrEqualTo(64, shortInputTokens);

        LLamaEmbeddingOptions options = new()
        {
            ContextSize = 256,
            GpuLayerCount = 0,
            BatchSize = 64,
            MicroBatchSize = 64
        };

        using (IEmbeddingGenerator<string, Embedding<float>> smallBatchGenerator = provider.GetEmbeddingGenerator(model, options))
        {
            ArgumentException batchException = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => smallBatchGenerator.GenerateAsync([longInput]));
            Assert.AreEqual("values", batchException.ParamName);
            StringAssert.Contains(batchException.Message, "index 0");
            StringAssert.Contains(batchException.Message, $"{longInputTokens} tokens");
            StringAssert.Contains(batchException.Message, "batch limit of 64");
            AssertNormalizedVector(model, (await smallBatchGenerator.GenerateAsync([shortInput]))[0]);

            ArgumentException contextException = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => smallBatchGenerator.GenerateAsync([oversized]));
            Assert.AreEqual("values", contextException.ParamName);
            StringAssert.Contains(contextException.Message, $"{oversizedTokens} tokens");
            StringAssert.Contains(contextException.Message, "longer than the context window of 256");
            AssertNormalizedVector(model, (await smallBatchGenerator.GenerateAsync([shortInput]))[0]);
        }

        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, options with
        {
            BatchSize = 256,
            MicroBatchSize = 256,
        });

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync([longInput, shortInput]);
        Assert.HasCount(2, result);
        Assert.IsNotNull(result.Usage);
        Assert.AreEqual((long)longInputTokens + shortInputTokens, result.Usage.InputTokenCount);
        Assert.AreEqual((long)longInputTokens + shortInputTokens, result.Usage.TotalTokenCount);
        foreach (Embedding<float> embedding in result)
        {
            AssertNormalizedVector(model, embedding);
        }

        using LLamaEmbedder reference = new(weights, parameters);
        IReadOnlyList<float[]> referenceVectors = await reference.GetEmbeddings(longInput);
        Assert.HasCount(1, referenceVectors);
        float[] actual = result[0].Vector.ToArray();
        Assert.HasCount(model.Embedding!.DefaultDimensions!.Value, referenceVectors[0]);
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.IsTrue(float.IsFinite(referenceVectors[0][i]));
            Assert.AreEqual(referenceVectors[0][i], actual[i], 0.00001f, $"Embedding component {i} differs from the full-batch LLamaSharp reference.");
        }

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => generator.GenerateAsync([oversized]));
        StringAssert.Contains(exception.Message, "longer than the context window");
        AssertNormalizedVector(model, (await generator.GenerateAsync([shortInput]))[0]);
    }

    private static string CreateInputAboveTokenLimit(LLamaWeights weights, ModelParams parameters, int tokenLimit)
    {
        string input = "hello";
        while (weights.Tokenize(input, true, true, parameters.Encoding).Length <= tokenLimit)
        {
            input += " hello";
        }

        return input;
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
