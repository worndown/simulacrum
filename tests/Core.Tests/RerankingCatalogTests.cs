using System.Collections;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Moq;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingCatalogTests
{
    private static readonly IModelInfo Chat = new ModelInfo("Publisher", "chat", "Chat", 1024, 4096, Features.None, Modalities.Text, Modalities.Text);
    private static readonly IModelInfo ReplacementChat = new ModelInfo("Publisher", "replacement-chat", "Chat", 1024, 4096, Features.Functions, Modalities.Text, Modalities.Text);
    private static readonly IEmbeddingModelInfo Embedding = new EmbeddingModelInfo("Publisher", "embedding", "Embedding", 4096, 384);
    private static readonly IEmbeddingModelInfo ReplacementEmbedding = new EmbeddingModelInfo("Publisher", "replacement-embedding", "Embedding", 8192, 768);
    private static readonly IRerankingModelInfo Reranking = new RerankingModelInfo("Publisher", "reranking", "Reranking", 40960);
    private static readonly IRerankingModelInfo ReplacementReranking = new RerankingModelInfo("Publisher", "replacement-reranking", "Reranking", 8192);
    private static readonly IModelInfo[] Initial = [Chat, Embedding, Reranking];
    private static readonly IModelInfo[] Replacement = [ReplacementReranking, ReplacementEmbedding, ReplacementChat];
    private static readonly IModelInfo[] KnownModels = [.. Initial, .. Replacement];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public void InitializationAndWarmCache_PublishThreeImmutableCatalogsInDiscoveryOrder()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        IModelInfo[] descriptors = [Reranking, Embedding, Chat, ReplacementReranking, ReplacementEmbedding, ReplacementChat];
        using CatalogProvider cold = new(cache, descriptors);
        descriptors[0] = Chat;
        Assert.IsTrue(cold.Initialized);
        AssertCatalog(cold, [Chat, ReplacementChat], [Embedding, ReplacementEmbedding], [Reranking, ReplacementReranking]);

        using CatalogProvider warm = new(cache, []);
        Assert.IsFalse(warm.Initialized);
        AssertCatalog(warm, [Chat, ReplacementChat], [Embedding, ReplacementEmbedding], [Reranking, ReplacementReranking]);
        Assert.AreSame(warm.SupportedRerankingModels, ((IAIProvider)warm).SupportedRerankingModels);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)warm.SupportedModels).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IEmbeddingModelInfo>)warm.SupportedEmbeddingModels).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IRerankingModelInfo>)warm.SupportedRerankingModels).Clear());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Refresh_ReplacesThreeCatalogsAndPreservesPreviouslyReturnedCollections(bool asynchronous)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        ModelCatalogSnapshot previous = Capture(provider);
        List<IModelInfo> replacement = [.. Replacement];
        await provider.Refresh(Catalog(replacement), asynchronous);
        replacement.Clear();

        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
        Assert.AreNotSame(previous.Models, provider.SupportedModels);
        Assert.AreNotSame(previous.EmbeddingModels, provider.SupportedEmbeddingModels);
        Assert.AreNotSame(previous.RerankingModels, provider.SupportedRerankingModels);
        Assert.AreSame(Chat, previous.Models.Single());
        Assert.AreSame(Embedding, previous.EmbeddingModels.Single());
        Assert.AreSame(Reranking, previous.RerankingModels.Single());
        using CatalogProvider warm = new(cache, []);
        AssertCatalog(warm, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task Refresh_ClearsCatalogsAbsentFromNewResultsAndRestoresEmptyPartitions(int operation)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        IModelInfo[] descriptors = operation switch
        {
            1 => [ReplacementChat], 2 => [ReplacementEmbedding], 3 => [ReplacementReranking], _ => []
        };
        await provider.Refresh(Catalog(descriptors), asynchronous: true);
        IModelInfo[] chat = operation == 1 ? [ReplacementChat] : [];
        IEmbeddingModelInfo[] embeddings = operation == 2 ? [ReplacementEmbedding] : [];
        IRerankingModelInfo[] rerankers = operation == 3 ? [ReplacementReranking] : [];
        AssertCatalog(provider, chat, embeddings, rerankers);
        using CatalogProvider warm = new(cache, Initial);
        Assert.IsFalse(warm.Initialized);
        AssertCatalog(warm, chat, embeddings, rerankers);
    }

    [TestMethod]
    public void Partitioning_UsesOperationFlagsIncludingDescriptorsSupportingAllThreeOperations()
    {
        MultiOperationModel combined = new();
        Mock<IRerankingModelInfo> excluded = new();
        excluded.SetupGet(model => model.Operations).Returns(ModelOperations.None);
        ModelCatalogSnapshot snapshot = ModelCatalogSnapshot.Create([excluded.Object, Reranking, combined, Embedding, Chat]);
        CollectionAssert.AreEqual(new IModelInfo[] { combined, Chat }, snapshot.Models.ToArray());
        CollectionAssert.AreEqual(new IEmbeddingModelInfo[] { combined, Embedding }, snapshot.EmbeddingModels.ToArray());
        CollectionAssert.AreEqual(new IRerankingModelInfo[] { Reranking, combined }, snapshot.RerankingModels.ToArray());
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task InvalidRerankingDescriptor_FailsBeforePublishingAnyPartitionOrCache(bool asynchronous, bool embeddingDescriptor)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        ModelCatalogSnapshot previous = Capture(provider);
        string previousCache = File.ReadAllText(cache.FilePath!);
        Mock<IModelInfo> invalid = embeddingDescriptor ? new Mock<IEmbeddingModelInfo>().As<IModelInfo>() : new();
        invalid.SetupGet(model => model.Operations).Returns(ModelOperations.Reranking | ModelOperations.Chat);
        ModelCatalog failed = new([.. Replacement, invalid.Object], Catalog(Replacement).Payload);

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() => provider.Refresh(failed, asynchronous));
        Assert.AreEqual("descriptors", exception.ParamName);
        StringAssert.Contains(exception.Message, nameof(IRerankingModelInfo));
        AssertUnchanged(provider, previous, cache, previousCache);
        await provider.Refresh(Catalog(Replacement), asynchronous);
        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InvalidRerankingDescriptor_FailsColdAndWarmInitializationBeforeCacheChanges(bool warm)
    {
        using ModelCacheTestDirectory directory = new();
        Mock<IModelInfo> invalid = new();
        invalid.SetupGet(model => model.Operations).Returns(ModelOperations.Reranking);
        ModelCatalogCache cache = new(Provider.LLama, "invalid-descriptor", _ => [.. Initial, invalid.Object], directory.Path);
        string? previous = null;
        if (warm)
        {
            cache.Store(Catalog(Initial).Payload);
            previous = File.ReadAllText(cache.FilePath!);
        }

        Assert.ThrowsExactly<ArgumentException>(() => new CatalogProvider(cache, [.. Initial, invalid.Object]));
        Assert.AreEqual(warm, File.Exists(cache.FilePath));
        if (warm)
        {
            Assert.AreEqual(previous, File.ReadAllText(cache.FilePath!));
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task FailedEnumeration_PreservesThreeCatalogsAndCache(bool asynchronous, bool duringPartitioning)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        ModelCatalogSnapshot previous = Capture(provider);
        string previousCache = File.ReadAllText(cache.FilePath!);
        ModelCatalog Enumerate()
        {
            if (!duringPartitioning)
            {
                throw new InvalidOperationException("Discovery failed.");
            }

            return new ModelCatalog(new DeferredDescriptors(() => throw new InvalidOperationException("Descriptor enumeration failed.")),
                Catalog(Replacement).Payload);
        }

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.Refresh(Enumerate, asynchronous));
        AssertUnchanged(provider, previous, cache, previousCache);
        await provider.Refresh(Catalog(Replacement), asynchronous);
        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CancellationAfterEnumeration_PreservesThreeCatalogsAndCache(bool asynchronous, bool duringPartitioning)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        ModelCatalogSnapshot previous = Capture(provider);
        string previousCache = File.ReadAllText(cache.FilePath!);
        using CancellationTokenSource cancellation = new();
        ModelCatalog Enumerate()
        {
            if (duringPartitioning)
            {
                return new ModelCatalog(new DeferredDescriptors(cancellation.Cancel), Catalog(Replacement).Payload);
            }

            cancellation.Cancel();
            return Catalog(Replacement);
        }

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => provider.Refresh(Enumerate, asynchronous, cancellation.Token));
        AssertUnchanged(provider, previous, cache, previousCache);
        await provider.Refresh(Catalog([]), asynchronous);
        AssertCatalog(provider, [], [], []);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedCacheReplacement_PreservesThreeCatalogsAndCacheAndAllowsRetry(bool asynchronous)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("This check requires Windows file-sharing semantics.");
        }

        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        ModelCatalogSnapshot previous = Capture(provider);
        string previousCache = File.ReadAllText(cache.FilePath!);
        using (FileStream locked = new(cache.FilePath!, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception exception = await Assert.ThrowsAsync<Exception>(() => provider.Refresh(Catalog(Replacement), asynchronous));
            Assert.IsTrue(exception is IOException or UnauthorizedAccessException);
        }

        AssertUnchanged(provider, previous, cache, previousCache);
        Assert.IsEmpty(Directory.GetFiles(directory.Path, "*.tmp"));
        using CatalogProvider warm = new(cache, []);
        AssertCatalog(warm, [Chat], [Embedding], [Reranking]);
        await provider.Refresh(Catalog(Replacement), asynchronous);
        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    public async Task QueuedCancellationAndChatUpdate_ShareRefreshGateWithoutLosingOtherCatalogs()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        ModelCatalogSnapshot previous = Capture(provider);
        string previousCache = File.ReadAllText(cache.FilePath!);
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
            await updateStarted.Task.WaitAsync(Timeout);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => queued.WaitAsync(Timeout));
            Assert.IsFalse(update.IsCompleted);
            AssertUnchanged(provider, previous, cache, previousCache);
        }
        finally
        {
            enumeration.TrySetResult(Catalog(Replacement));
            await Task.WhenAll(refresh, update).WaitAsync(Timeout);
        }

        AssertCatalog(provider, [Chat], [ReplacementEmbedding], [ReplacementReranking]);
        using CatalogProvider warm = new(cache, []);
        AssertCatalog(warm, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_SerializeEnumerationAndPublishCompleteCatalogGenerations()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        TaskCompletionSource<ModelCatalog> firstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ModelCatalog> secondResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task first = provider.RefreshModelCatalogAsync(_ => firstResult.Task, default);
        Task second = provider.RefreshModelCatalogAsync(_ =>
        {
            secondStarted.SetResult();
            return secondResult.Task;
        }, default);
        try
        {
            Assert.IsFalse(secondStarted.Task.IsCompleted);
            AssertCatalog(provider, [Chat], [Embedding], [Reranking]);
            firstResult.SetResult(Catalog(Replacement));
            await secondStarted.Task.WaitAsync(Timeout);
            await first.WaitAsync(Timeout);
            AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
            using CatalogProvider warm = new(cache, []);
            AssertCatalog(warm, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
        }
        finally
        {
            firstResult.TrySetResult(Catalog(Replacement));
            secondResult.TrySetResult(Catalog([Reranking]));
            await Task.WhenAll(first, second).WaitAsync(Timeout);
        }

        AssertCatalog(provider, [], [], [Reranking]);
        using CatalogProvider restored = new(cache, []);
        AssertCatalog(restored, [], [], [Reranking]);
    }

    [TestMethod]
    public void ProtectedChatSetter_CopiesEntriesAndPreservesBothOtherCollectionsAndCache()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = Cache(directory.Path);
        using CatalogProvider provider = new(cache, Initial);
        ModelCatalogSnapshot previous = Capture(provider);
        string previousCache = File.ReadAllText(cache.FilePath!);
        List<IModelInfo> replacement = [ReplacementChat];
        provider.ReplaceChat(replacement);
        replacement.Clear();

        AssertCatalog(provider, [ReplacementChat], [Embedding], [Reranking]);
        Assert.AreSame(Chat, previous.Models.Single());
        Assert.AreSame(previous.EmbeddingModels, provider.SupportedEmbeddingModels);
        Assert.AreSame(previous.RerankingModels, provider.SupportedRerankingModels);
        Assert.AreEqual(previousCache, File.ReadAllText(cache.FilePath!));
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)provider.SupportedModels).Clear());
    }

    private static ModelCatalogCache Cache(string directory) => ModelCatalogCache.Cloud(
        Provider.LLama, new Uri("https://example.invalid/"), "key",
        payload => payload.Deserialize<string[]>()!.Select(id => KnownModels.Single(model => model.Id == id)).ToArray(), directory);

    private static ModelCatalog Catalog(IReadOnlyList<IModelInfo> descriptors)
        => new(descriptors, JsonSerializer.SerializeToElement(descriptors.Select(model => model.Id).ToArray()));

    private static ModelCatalogSnapshot Capture(CatalogProvider provider)
        => new(provider.SupportedModels, provider.SupportedEmbeddingModels, provider.SupportedRerankingModels);

    private static void AssertUnchanged(CatalogProvider provider, ModelCatalogSnapshot previous, ModelCatalogCache cache, string previousCache)
    {
        Assert.AreSame(previous.Models, provider.SupportedModels);
        Assert.AreSame(previous.EmbeddingModels, provider.SupportedEmbeddingModels);
        Assert.AreSame(previous.RerankingModels, provider.SupportedRerankingModels);
        Assert.AreEqual(previousCache, File.ReadAllText(cache.FilePath!));
    }

    private static void AssertCatalog(CatalogProvider provider, IModelInfo[] chat, IEmbeddingModelInfo[] embeddings, IRerankingModelInfo[] rerankers)
    {
        CollectionAssert.AreEqual(chat, provider.SupportedModels.ToArray());
        CollectionAssert.AreEqual(embeddings, provider.SupportedEmbeddingModels.ToArray());
        CollectionAssert.AreEqual(rerankers, provider.SupportedRerankingModels.ToArray());
    }

    private sealed class CatalogProvider : AIProvider, IAIProvider
    {
        internal CatalogProvider(ModelCatalogCache cache, IReadOnlyList<IModelInfo> initial) : base(Provider.LLama, cache)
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
        internal Task Refresh(ModelCatalog catalog, bool asynchronous) => this.Refresh(() => catalog, asynchronous);
        internal async Task Refresh(Func<ModelCatalog> enumerate, bool asynchronous, CancellationToken cancellationToken = default)
        {
            if (asynchronous)
            {
                await this.RefreshModelCatalogAsync(_ => Task.FromResult(enumerate()), cancellationToken);
            }
            else
            {
                this.RefreshModelCatalog(enumerate, cancellationToken);
            }
        }

        public Task RefreshModelsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IChatClient GetChatClient(IModelInfo modelInfo) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class DeferredDescriptors(Action onEnumerated) : IReadOnlyList<IModelInfo>
    {
        public int Count => Replacement.Length;
        public IModelInfo this[int index] => throw new NotSupportedException();
        public IEnumerator<IModelInfo> GetEnumerator()
        {
            foreach (IModelInfo descriptor in Replacement)
            {
                yield return descriptor;
            }

            onEnumerated();
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }

    private sealed class MultiOperationModel : IEmbeddingModelInfo, IRerankingModelInfo
    {
        public string Publisher => "Publisher";
        public string Id => "combined";
        public string Name => "Combined";
        public ModelOperations Operations => ModelOperations.Chat | ModelOperations.Embeddings | ModelOperations.Reranking;
        public int MaxTokens => 1024;
        public int ContextLength => 4096;
        public int DefaultDimensions => 384;
        public bool SupportsDimensionReduction => false;
        public Features Features => Features.None;
        public Modalities InputModality => Modalities.Text;
        public Modalities OutputModality => Modalities.Text | Modalities.Vector | Modalities.Scalar;
        public IReadOnlyDictionary<string, object>? Properties => null;
        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;
        public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);
        public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);
        public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);
    }
}
