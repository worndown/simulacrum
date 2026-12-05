using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingProviderTests
{
    [TestMethod]
    public void Factories_FollowExceptionMatrixWithoutLoadingWeightsOrValidatingArguments()
    {
        using GgufTestFiles files = new();
        files.Model();
        int clientCreations = 0;
        using LLamaProvider concrete = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (_, _, _) =>
            {
                clientCreations++;
                throw new AssertFailedException("Embedding stubs must not create a native client.");
            }, files.CacheDirectory);
        IAIProvider provider = concrete;
        IEmbeddingModelInfo model = new EmbeddingModelInfo("Unrelated publisher", "missing-path", "Embedding", 1, 1);
        LLamaEmbeddingOptions invalidOptions = new()
        {
            ContextSize = 0, GpuLayerCount = -2, BatchSize = -1, MicroBatchSize = 0,
            Pooling = (LLamaEmbeddingPooling)int.MaxValue, Attention = (LLamaEmbeddingAttention)int.MaxValue
        };
        Assert.HasCount(0, provider.SupportedEmbeddingModels);
        foreach (string? id in new[] { "unknown-model", "", null })
        {
            Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(id!));
        }

        Assert.ThrowsExactly<NotImplementedException>(() => provider.GetEmbeddingGenerator(model));
        Assert.ThrowsExactly<NotImplementedException>(() => provider.GetEmbeddingGenerator((IEmbeddingModelInfo)null!));
        Assert.ThrowsExactly<NotImplementedException>(() => provider.GetEmbeddingGenerator(model, new LLamaEmbeddingOptions()));
        Assert.ThrowsExactly<NotImplementedException>(() => provider.GetEmbeddingGenerator(model, invalidOptions));
        Assert.ThrowsExactly<NotImplementedException>(() => provider.GetEmbeddingGenerator(null!, null!));
        Assert.AreEqual(0, clientCreations);
    }

    [TestMethod]
    public void VerifiedChatUpdate_PreservesEmbeddingsAndDiscoveryCache()
    {
        using GgufTestFiles files = new();
        files.Model();
        using LLamaProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (model, context, _) => new LLamaChatClient(
                LlamaModelCapabilities.VerifyText(model, new LlamaLoadedModelChecks(
                    new Dictionary<string, string> { ["general.architecture"] = "llama" }, 8192, false, true, false, true)),
                context, _ => new ScriptedBackend()), files.CacheDirectory);
        string cacheFile = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        string previousCache = File.ReadAllText(cacheFile);
        IModelInfo discovery = provider.SupportedModels.Single();
        IEmbeddingModelInfo embedding = new EmbeddingModelInfo("Publisher", "embedding", "Embedding", 4096, 384);

        // Supply a mixed discovery result without implementing the later GGUF classification phase.
        using JsonDocument cache = JsonDocument.Parse(previousCache);
        provider.RefreshModelCatalog(() => new ModelCatalog([discovery, embedding], cache.RootElement.GetProperty("payload")), default);
        IReadOnlyList<IModelInfo> previousChat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        IAIProvider publicProvider = provider;
        Assert.AreSame(embeddings, publicProvider.SupportedEmbeddingModels);

        using IChatClient client = provider.GetChatClient(discovery, 2048);
        IModelInfo effective = (IModelInfo)client.GetService(typeof(IModelInfo))!;

        Assert.AreSame(effective, provider.SupportedModels.Single());
        Assert.AreEqual(8192, effective.ContextLength);
        Assert.AreEqual(LLamaVerificationStatus.Verified, LlamaModelCapabilities.GetReport(effective).Text.Verification);
        Assert.AreSame(embeddings, provider.SupportedEmbeddingModels);
        Assert.AreSame(embeddings, publicProvider.SupportedEmbeddingModels);
        Assert.AreSame(effective, publicProvider.SupportedModels.Single());
        Assert.AreSame(embedding, embeddings.Single());
        Assert.AreSame(discovery, previousChat.Single());
        Assert.AreEqual(LLamaVerificationStatus.Unverified, LlamaModelCapabilities.GetReport(discovery).Text.Verification);
        Assert.AreEqual(previousCache, File.ReadAllText(cacheFile));
    }
}
