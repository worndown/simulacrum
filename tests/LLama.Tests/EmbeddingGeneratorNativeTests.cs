using LLama.Common;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class EmbeddingGeneratorNativeTests
{
    [TestMethod]
    public async Task CompleteEmbeddingModel_ProducesNormalizedSequenceVectorsAndRejectsContextOverflow()
    {
        string? modelPath = Environment.GetEnvironmentVariable("LLAMA_EMBEDDING_MODEL_PATH");
        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
        {
            Assert.Inconclusive("Set LLAMA_EMBEDDING_MODEL_PATH to an available complete sequence-pooling embedding GGUF. Models are not downloaded.");
        }

        modelPath = Path.GetFullPath(modelPath);
        using LLamaProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = Path.GetDirectoryName(modelPath)
        });
        IEmbeddingModelInfo model = provider.SupportedEmbeddingModels.Single(
            candidate => string.Equals((string)candidate.Properties!["path"], modelPath, StringComparison.OrdinalIgnoreCase));

        // Guard the defaults used by model-free validation against changes to the pinned SDK.
        LlamaEmbeddingGenerator.ExecutionParameters defaults = LlamaEmbeddingGenerator.ValidateOptions(model, null);
        ModelParams sdkDefaults = new(modelPath);
        Assert.AreEqual(sdkDefaults.BatchSize, defaults.ResolvedBatchSize);
        Assert.AreEqual(sdkDefaults.UBatchSize, defaults.ResolvedUBatchSize);

        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model, new()
        {
            ContextSize = 256,
            GpuLayerCount = 0,
            BatchSize = 256,
            MicroBatchSize = 256,
        });
        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(["Hello embeddings.", "A second input."]);
        Assert.HasCount(2, result);
        foreach (Embedding<float> embedding in result)
        {
            Assert.AreEqual(model.DefaultDimensions, embedding.Vector.Length);
            double squaredNorm = 0;
            foreach (float component in embedding.Vector.ToArray())
            {
                Assert.IsTrue(float.IsFinite(component));
                squaredNorm += (double)component * component;
            }

            Assert.AreEqual(1d, Math.Sqrt(squaredNorm), 0.00001d);
        }

        string oversized = string.Concat(Enumerable.Repeat("hello ", 1024));
        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => generator.GenerateAsync([oversized]));
        StringAssert.Contains(exception.Message, "longer than the context window");
        Assert.HasCount(1, await generator.GenerateAsync(["Still works after overflow."]));
    }
}
