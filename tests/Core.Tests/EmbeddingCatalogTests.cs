using System.Collections;
using System.Text.Json;
using Moq;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingCatalogTests
{
    private static readonly IModelInfo Chat = new ModelInfo("Publisher", "chat", "Chat", 1024, 4096, Features.None, Modalities.Text, Modalities.Text);
    private static readonly IModelInfo ReplacementChat = new ModelInfo("Publisher", "replacement-chat", "Chat", 1024, 4096, Features.None, Modalities.Text, Modalities.Text);
    private static readonly IEmbeddingModelInfo Embedding = new EmbeddingModelInfo("Publisher", "embedding", "Embedding", 4096, 384);
    private static readonly IEmbeddingModelInfo ReplacementEmbedding = new EmbeddingModelInfo("Publisher", "replacement-embedding", "Embedding", 8192, 768, true);
    private static readonly IModelInfo[] KnownModels = [Chat, ReplacementChat, Embedding, ReplacementEmbedding];

    [TestMethod]
    public void InitializationAndWarmCache_PublishBothCatalogsInDiscoveryOrder()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        IModelInfo[] descriptors = [Embedding, Chat, ReplacementEmbedding, ReplacementChat];
        CatalogProvider cold = new(cache, descriptors);
        descriptors[0] = ReplacementChat;
        Assert.IsTrue(cold.Initialized);
        AssertCatalog(cold, [Chat, ReplacementChat], [Embedding, ReplacementEmbedding]);

        CatalogProvider warm = new(cache, []);
        Assert.IsFalse(warm.Initialized);
        AssertCatalog(warm, [Chat, ReplacementChat], [Embedding, ReplacementEmbedding]);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)warm.SupportedModels).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IEmbeddingModelInfo>)warm.SupportedEmbeddingModels).Clear());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Refresh_ReplacesBothCatalogsAndKeepsPreviouslyReturnedCollections(bool asynchronous)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        CatalogProvider provider = new(cache, [Chat, Embedding]);
        IReadOnlyList<IModelInfo> previousChat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        List<IModelInfo> replacement = [ReplacementEmbedding, ReplacementChat];

        await provider.Refresh(Catalog(replacement), asynchronous);
        replacement.Clear();

        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding]);
        Assert.AreNotSame(previousChat, provider.SupportedModels);
        Assert.AreNotSame(previousEmbeddings, provider.SupportedEmbeddingModels);
        Assert.AreSame(Chat, previousChat.Single());
        Assert.AreSame(Embedding, previousEmbeddings.Single());
        AssertCatalog(new CatalogProvider(cache, []), [ReplacementChat], [ReplacementEmbedding]);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task Refresh_ClearsCatalogsAbsentFromNewResults(int operation)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        CatalogProvider provider = new(cache, [Chat, Embedding]);
        IModelInfo[] descriptors = operation switch { 1 => [ReplacementChat], 2 => [ReplacementEmbedding], _ => [] };
        await provider.Refresh(Catalog(descriptors), asynchronous: true);
        IModelInfo[] expectedChat = operation == 1 ? [ReplacementChat] : [];
        IEmbeddingModelInfo[] expectedEmbeddings = operation == 2 ? [ReplacementEmbedding] : [];
        AssertCatalog(provider, expectedChat, expectedEmbeddings);
        CatalogProvider restored = new(cache, [Chat, Embedding]);
        Assert.IsFalse(restored.Initialized);
        AssertCatalog(restored, expectedChat, expectedEmbeddings);
    }

    [TestMethod]
    [DataRow(ModelOperations.None)]
    [DataRow(ModelOperations.Reranking)]
    public void Partitioning_UsesOperationsAndRequiresSpecializedDescriptorTypes(ModelOperations operation)
    {
        Mock<IEmbeddingModelInfo> excluded = new();
        excluded.SetupGet(model => model.Operations).Returns(operation);
        using ModelCacheTestDirectory directory = new();
        CatalogProvider provider = new(Cache(directory.Path), []);
        if (operation == ModelOperations.Reranking)
        {
            ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(() => provider.RefreshModelCatalog(
                () => new ModelCatalog([excluded.Object, Chat, Embedding], JsonSerializer.SerializeToElement(Array.Empty<string>())), default));
            StringAssert.Contains(exception.Message, nameof(IRerankingModelInfo));
            AssertCatalog(provider, [], []);
            return;
        }

        provider.RefreshModelCatalog(() => new ModelCatalog([excluded.Object, Chat, Embedding], JsonSerializer.SerializeToElement(Array.Empty<string>())), default);
        AssertCatalog(provider, [Chat], [Embedding]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedDescriptorEnumeration_PreservesBothCatalogsAndCache(bool asynchronous)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        CatalogProvider provider = new(cache, [Chat, Embedding]);
        IReadOnlyList<IModelInfo> previousChat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        string previousCache = File.ReadAllText(cache.FilePath!);
        ModelCatalog failed = new(new DeferredDescriptors(() => throw new InvalidOperationException("Descriptor enumeration failed.")),
            Catalog([ReplacementChat, ReplacementEmbedding]).Payload);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.Refresh(failed, asynchronous));

        Assert.AreSame(previousChat, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
        Assert.AreEqual(previousCache, File.ReadAllText(cache.FilePath!));
        await provider.Refresh(Catalog([ReplacementChat, ReplacementEmbedding]), asynchronous);
        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding]);
    }

    [TestMethod]
    public async Task FailedAsyncEnumeration_PreservesBothCatalogsAndCache()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        CatalogProvider provider = new(cache, [Chat, Embedding]);
        IReadOnlyList<IModelInfo> previousChat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        string previousCache = File.ReadAllText(cache.FilePath!);

        await Assert.ThrowsExactlyAsync<IOException>(() => provider.RefreshModelCatalogAsync(
            _ => Task.FromException<ModelCatalog>(new IOException("Enumeration failed.")), default));

        Assert.AreSame(previousChat, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
        Assert.AreEqual(previousCache, File.ReadAllText(cache.FilePath!));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CancellationAfterEnumeration_PreservesBothCatalogsAndCache(bool asynchronous, bool duringPartitioning)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        CatalogProvider provider = new(cache, [Chat, Embedding]);
        IReadOnlyList<IModelInfo> previousChat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        string previousCache = File.ReadAllText(cache.FilePath!);
        using CancellationTokenSource cancellation = new();
        ModelCatalog Enumerate()
        {
            ModelCatalog replacement = Catalog([ReplacementChat, ReplacementEmbedding]);
            if (duringPartitioning)
            {
                return new ModelCatalog(new DeferredDescriptors(cancellation.Cancel), replacement.Payload);
            }

            cancellation.Cancel();
            return replacement;
        }

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
        {
            if (asynchronous)
            {
                await provider.RefreshModelCatalogAsync(_ => Task.FromResult(Enumerate()), cancellation.Token);
            }
            else
            {
                provider.RefreshModelCatalog(Enumerate, cancellation.Token);
            }
        });

        Assert.AreSame(previousChat, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
        Assert.AreEqual(previousCache, File.ReadAllText(cache.FilePath!));
        await provider.Refresh(Catalog([]), asynchronous);
        AssertCatalog(provider, [], []);
    }

    [TestMethod]
    public async Task QueuedCancellationAndChatUpdate_ShareRefreshGateWithoutLosingEmbeddings()
    {
        using ModelCacheTestDirectory directory = new();
        CatalogProvider provider = new(Cache(directory.Path), [Chat, Embedding]);
        TaskCompletionSource<ModelCatalog> enumeration = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task refresh = provider.RefreshModelCatalogAsync(_ => enumeration.Task, default);
        using CancellationTokenSource cancellation = new();
        Task queued = provider.RefreshModelCatalogAsync(_ => throw new AssertFailedException("A cancelled waiter must not enumerate."), cancellation.Token);
        TaskCompletionSource updateStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task update = Task.Run(() =>
        {
            updateStarted.SetResult();
            provider.UpdateChatModels(models =>
            {
                Assert.AreSame(ReplacementChat, models.Single());
                return [Chat];
            });
        });
        try
        {
            await updateStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => queued);
            Assert.IsFalse(update.IsCompleted);
            AssertCatalog(provider, [Chat], [Embedding]);
        }
        finally
        {
            enumeration.TrySetResult(Catalog([ReplacementChat, ReplacementEmbedding]));
            await Task.WhenAll(refresh, update).WaitAsync(TimeSpan.FromSeconds(10));
        }

        AssertCatalog(provider, [Chat], [ReplacementEmbedding]);
    }

    [TestMethod]
    public void ProtectedChatSetter_CopiesEntriesAndPreservesEmbeddingCollectionAndCache()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        CatalogProvider provider = new(cache, [Chat, Embedding]);
        IReadOnlyList<IModelInfo> previousChat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        string previousCache = File.ReadAllText(cache.FilePath!);
        List<IModelInfo> replacement = [ReplacementChat];
        provider.ReplaceChat(replacement);
        replacement.Clear();

        AssertCatalog(provider, [ReplacementChat], [Embedding]);
        Assert.AreSame(Chat, previousChat.Single());
        Assert.AreSame(embeddings, provider.SupportedEmbeddingModels);
        Assert.AreEqual(previousCache, File.ReadAllText(cache.FilePath!));
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)provider.SupportedModels).Clear());
    }

    private static ModelCatalogCache Cache(string directory) => ModelCatalogCache.Cloud(
        Provider.OpenAI, new Uri("https://example.invalid/"), "key",
        payload => payload.Deserialize<string[]>()!.Select(id => KnownModels.Single(model => model.Id == id)).ToArray(), directory);

    private static ModelCatalog Catalog(IReadOnlyList<IModelInfo> descriptors)
        => new(descriptors, JsonSerializer.SerializeToElement(descriptors.Select(model => model.Id).ToArray()));

    private static void AssertCatalog(AIProvider provider, IModelInfo[] chat, IEmbeddingModelInfo[] embeddings)
    {
        CollectionAssert.AreEqual(chat, provider.SupportedModels.ToArray());
        CollectionAssert.AreEqual(embeddings, provider.SupportedEmbeddingModels.ToArray());
    }

    private sealed class CatalogProvider : AIProvider
    {
        internal CatalogProvider(ModelCatalogCache cache, IReadOnlyList<IModelInfo> initial) : base(Provider.OpenAI, cache)
        {
            this.InitializeModels(_ =>
            {
                this.Initialized = true;
                this.RefreshModelCatalog(() => Catalog(initial), default);
                return Task.CompletedTask;
            });
        }

        internal bool Initialized { get; private set; }
        internal void ReplaceChat(IReadOnlyList<IModelInfo> models) => this.SupportedModels = models;

        internal Task Refresh(ModelCatalog catalog, bool asynchronous)
        {
            if (asynchronous)
            {
                return this.RefreshModelCatalogAsync(_ => Task.FromResult(catalog), default);
            }

            this.RefreshModelCatalog(() => catalog, default);
            return Task.CompletedTask;
        }
    }

    private sealed class DeferredDescriptors(Action onEnumerated) : IReadOnlyList<IModelInfo>
    {
        public int Count => 2;
        public IModelInfo this[int index] => throw new NotSupportedException();

        public IEnumerator<IModelInfo> GetEnumerator()
        {
            yield return ReplacementChat;
            yield return ReplacementEmbedding;
            onEnumerated();
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
