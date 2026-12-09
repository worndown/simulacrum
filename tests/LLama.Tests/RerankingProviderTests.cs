using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.RerankingDiscoveryTests;
using static Simulacrum.AI.LLama.Tests.RerankingModelCacheTests;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingProviderTests
{
    [TestMethod]
    public async Task Refresh_ReplacesThreeCatalogsTogetherAndLeavesPreviousCollectionsUnchanged()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        WriteQwen(files, "rank.gguf");
        using LLamaProvider provider = Create(files);
        IReadOnlyList<IModelInfo> chat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        IReadOnlyList<IRerankingModelInfo> reranking = provider.SupportedRerankingModels;
        files.Model("chat-two.gguf");
        files.Embedding("embedding-two.gguf");
        WriteQwen(files, "rank-two.gguf");
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.HasCount(2, provider.SupportedModels);
        Assert.HasCount(2, provider.SupportedEmbeddingModels);
        Assert.HasCount(2, provider.SupportedRerankingModels);
        Assert.HasCount(1, chat);
        Assert.HasCount(1, embeddings);
        Assert.HasCount(1, reranking);
    }

    [TestMethod]
    [DataRow("configuration")]
    [DataRow("cache-storage")]
    [DataRow("cancellation")]
    public async Task FailedRefresh_PreservesAllCatalogsAndCache(string failure)
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        string rank = WriteQwen(files, "rank.gguf");
        using LLamaProvider provider = Create(files);
        IReadOnlyList<IModelInfo> chat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        IReadOnlyList<IRerankingModelInfo> reranking = provider.SupportedRerankingModels;
        string cachePath = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        string cache = File.ReadAllText(cachePath);
        WriteQwen(files, "rank-two.gguf");
        switch (failure)
        {
            case "configuration":
                File.WriteAllText(rank + ".simulacrum.json", """{"schemaVersion":1,"operations":"Chat"}""");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.RefreshModelsAsync(CancellationToken.None));
                break;
            case "cache-storage":
                using (FileStream locked = new(cachePath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Exception error = await Assert.ThrowsAsync<Exception>(() => provider.RefreshModelsAsync(CancellationToken.None));
                    Assert.IsTrue(error is IOException or UnauthorizedAccessException);
                }
                break;
            case "cancellation":
                using (CancellationTokenSource cancellation = new())
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAsync<OperationCanceledException>(() => provider.RefreshModelsAsync(cancellation.Token));
                }
                break;
        }

        Assert.AreSame(chat, provider.SupportedModels);
        Assert.AreSame(embeddings, provider.SupportedEmbeddingModels);
        Assert.AreSame(reranking, provider.SupportedRerankingModels);
        Assert.AreEqual(cache, File.ReadAllText(cachePath));
        Assert.IsEmpty(Directory.GetFiles(files.CacheDirectory, "*.tmp"));
    }
}
