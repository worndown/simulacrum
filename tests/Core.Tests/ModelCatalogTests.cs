using System.Collections;
using Microsoft.Extensions.AI;
using Moq;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelCatalogTests
{
    private static readonly IModelInfo Chat = new ModelInfo("Publisher", "chat", "Chat", 1024, 4096, Features.None, Modalities.Text, Modalities.Text);
    private static readonly IModelInfo ReplacementChat = new ModelInfo("Publisher", "replacement-chat", "Chat", 1024, 4096, Features.Functions, Modalities.Text, Modalities.Text);
    private static readonly IEmbeddingModelInfo Embedding = new EmbeddingModelInfo("Publisher", "embedding", "Embedding", 4096, 384);
    private static readonly IEmbeddingModelInfo ReplacementEmbedding = new EmbeddingModelInfo("Publisher", "replacement-embedding", "Embedding", 8192, 768);
    private static readonly IRerankingModelInfo Reranking = new RerankingModelInfo("Publisher", "reranking", "Reranking", 40960);
    private static readonly IRerankingModelInfo ReplacementReranking = new RerankingModelInfo("Publisher", "replacement-reranking", "Reranking", 8192);
    private static readonly IModelInfo[] Initial = [Chat, Embedding, Reranking];
    private static readonly IModelInfo[] Replacement = [ReplacementReranking, ReplacementEmbedding, ReplacementChat];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public void Refresh_PublishesIndependentImmutableCatalogsInDiscoveryOrder()
    {
        using CatalogProvider provider = new();
        AssertCatalog(provider, [], [], []);
        IModelInfo[] descriptors = [Reranking, Embedding, Chat, ReplacementReranking, ReplacementEmbedding, ReplacementChat];
        provider.RefreshModelCatalog(() => descriptors, default);
        descriptors[0] = Chat;
        AssertCatalog(provider, [Chat, ReplacementChat], [Embedding, ReplacementEmbedding], [Reranking, ReplacementReranking]);

        using CatalogProvider other = new();
        AssertCatalog(other, [], [], []);
        Assert.AreSame(provider.SupportedRerankingModels, ((IModelProvider)provider).SupportedRerankingModels);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)provider.SupportedModels).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IEmbeddingModelInfo>)provider.SupportedEmbeddingModels).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IRerankingModelInfo>)provider.SupportedRerankingModels).Clear());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Refresh_ReplacesThreeCatalogsAndPreservesPreviouslyReturnedCollections(bool asynchronous)
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        ModelCatalogSnapshot previous = Capture(provider);
        List<IModelInfo> replacement = [.. Replacement];
        await provider.Refresh(replacement, asynchronous);
        replacement.Clear();

        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
        Assert.AreNotSame(previous.Models, provider.SupportedModels);
        Assert.AreNotSame(previous.EmbeddingModels, provider.SupportedEmbeddingModels);
        Assert.AreNotSame(previous.RerankingModels, provider.SupportedRerankingModels);
        Assert.AreSame(Chat, previous.Models.Single());
        Assert.AreSame(Embedding, previous.EmbeddingModels.Single());
        Assert.AreSame(Reranking, previous.RerankingModels.Single());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task Refresh_ClearsCatalogsAbsentFromNewResults(int operation)
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        IModelInfo[] descriptors = operation switch
        {
            1 => [ReplacementChat], 2 => [ReplacementEmbedding], 3 => [ReplacementReranking], _ => []
        };
        await provider.Refresh(descriptors, asynchronous: true);
        IModelInfo[] chat = operation == 1 ? [ReplacementChat] : [];
        IEmbeddingModelInfo[] embeddings = operation == 2 ? [ReplacementEmbedding] : [];
        IRerankingModelInfo[] rerankers = operation == 3 ? [ReplacementReranking] : [];
        AssertCatalog(provider, chat, embeddings, rerankers);
    }

    [TestMethod]
    public void InvalidEmbeddingDescriptor_PreservesAllCatalogs()
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        ModelCatalogSnapshot previous = Capture(provider);
        Mock<IModelInfo> invalid = new();
        invalid.SetupGet(model => model.Operations).Returns(ModelOperations.Chat | ModelOperations.Embeddings);

        ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() =>
            provider.RefreshModelCatalog(() => [.. Replacement, invalid.Object], default));
        StringAssert.Contains(error.Message, nameof(IEmbeddingModelInfo));
        AssertUnchanged(provider, previous);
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
    public async Task InvalidRerankingDescriptor_FailsBeforePublishingAnyPartition(bool asynchronous, bool embeddingDescriptor)
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        ModelCatalogSnapshot previous = Capture(provider);
        Mock<IModelInfo> invalid = embeddingDescriptor ? new Mock<IEmbeddingModelInfo>().As<IModelInfo>() : new();
        invalid.SetupGet(model => model.Operations).Returns(ModelOperations.Reranking | ModelOperations.Chat);
        IModelInfo[] failed = [.. Replacement, invalid.Object];

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() => provider.Refresh(failed, asynchronous));
        Assert.AreEqual("descriptors", exception.ParamName);
        StringAssert.Contains(exception.Message, nameof(IRerankingModelInfo));
        AssertUnchanged(provider, previous);
        await provider.Refresh(Replacement, asynchronous);
        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task FailedEnumeration_PreservesThreeCatalogs(bool asynchronous, bool duringPartitioning)
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        ModelCatalogSnapshot previous = Capture(provider);
        IReadOnlyList<IModelInfo> Enumerate()
        {
            if (!duringPartitioning)
            {
                throw new InvalidOperationException("Discovery failed.");
            }

            return new DeferredDescriptors(() => throw new InvalidOperationException("Descriptor enumeration failed."));
        }

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.Refresh(Enumerate, asynchronous));
        AssertUnchanged(provider, previous);
        await provider.Refresh(Replacement, asynchronous);
        AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CancellationAfterEnumeration_PreservesThreeCatalogs(bool asynchronous, bool duringPartitioning)
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        ModelCatalogSnapshot previous = Capture(provider);
        using CancellationTokenSource cancellation = new();
        IReadOnlyList<IModelInfo> Enumerate()
        {
            if (duringPartitioning)
            {
                return new DeferredDescriptors(cancellation.Cancel);
            }

            cancellation.Cancel();
            return Replacement;
        }

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => provider.Refresh(Enumerate, asynchronous, cancellation.Token));
        AssertUnchanged(provider, previous);
        await provider.Refresh([], asynchronous);
        AssertCatalog(provider, [], [], []);
    }

    [TestMethod]
    public async Task QueuedCancellationAndChatUpdate_ShareRefreshGateWithoutLosingOtherCatalogs()
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        ModelCatalogSnapshot previous = Capture(provider);
        TaskCompletionSource<IReadOnlyList<IModelInfo>> enumeration = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
            AssertUnchanged(provider, previous);
        }
        finally
        {
            enumeration.TrySetResult(Replacement);
            await Task.WhenAll(refresh, update).WaitAsync(Timeout);
        }

        AssertCatalog(provider, [Chat], [ReplacementEmbedding], [ReplacementReranking]);
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_SerializeEnumerationAndPublishCompleteCatalogGenerations()
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        TaskCompletionSource<IReadOnlyList<IModelInfo>> firstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<IModelInfo>> secondResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
            firstResult.SetResult(Replacement);
            await secondStarted.Task.WaitAsync(Timeout);
            await first.WaitAsync(Timeout);
            AssertCatalog(provider, [ReplacementChat], [ReplacementEmbedding], [ReplacementReranking]);
        }
        finally
        {
            firstResult.TrySetResult(Replacement);
            secondResult.TrySetResult([Reranking]);
            await Task.WhenAll(first, second).WaitAsync(Timeout);
        }

        AssertCatalog(provider, [], [], [Reranking]);
    }

    [TestMethod]
    public void ProtectedChatSetter_CopiesEntriesAndPreservesBothOtherCollections()
    {
        using CatalogProvider provider = new();
        provider.RefreshModelCatalog(() => Initial, default);
        ModelCatalogSnapshot previous = Capture(provider);
        List<IModelInfo> replacement = [ReplacementChat];
        provider.ReplaceChat(replacement);
        replacement.Clear();

        AssertCatalog(provider, [ReplacementChat], [Embedding], [Reranking]);
        Assert.AreSame(Chat, previous.Models.Single());
        Assert.AreSame(previous.EmbeddingModels, provider.SupportedEmbeddingModels);
        Assert.AreSame(previous.RerankingModels, provider.SupportedRerankingModels);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)provider.SupportedModels).Clear());
    }

    private static ModelCatalogSnapshot Capture(CatalogProvider provider)
        => new(provider.SupportedModels, provider.SupportedEmbeddingModels, provider.SupportedRerankingModels);

    private static void AssertUnchanged(CatalogProvider provider, ModelCatalogSnapshot previous)
    {
        Assert.AreSame(previous.Models, provider.SupportedModels);
        Assert.AreSame(previous.EmbeddingModels, provider.SupportedEmbeddingModels);
        Assert.AreSame(previous.RerankingModels, provider.SupportedRerankingModels);
    }

    private static void AssertCatalog(CatalogProvider provider, IModelInfo[] chat, IEmbeddingModelInfo[] embeddings, IRerankingModelInfo[] rerankers)
    {
        CollectionAssert.AreEqual(chat, provider.SupportedModels.ToArray());
        CollectionAssert.AreEqual(embeddings, provider.SupportedEmbeddingModels.ToArray());
        CollectionAssert.AreEqual(rerankers, provider.SupportedRerankingModels.ToArray());
    }

    private sealed class CatalogProvider : ModelProvider, IModelProvider
    {
        internal CatalogProvider() : base(Provider.LLama) { }

        internal void ReplaceChat(IReadOnlyList<IModelInfo> models) => this.SupportedModels = models;
        internal Task Refresh(IReadOnlyList<IModelInfo> catalog, bool asynchronous) => this.Refresh(() => catalog, asynchronous);
        internal async Task Refresh(Func<IReadOnlyList<IModelInfo>> enumerate, bool asynchronous, CancellationToken cancellationToken = default)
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
