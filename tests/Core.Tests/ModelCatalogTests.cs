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
    private static readonly IModelInfo ReplacementChat = new ModelInfo("Publisher", "chat", "Updated chat", 1024, 4096, Features.Functions, Modalities.Text, Modalities.Text);
    private static readonly IEmbeddingModelInfo Embedding = new EmbeddingModelInfo("Publisher", "embedding", "Embedding", 4096, 384);
    private static readonly IRerankingModelInfo Reranking = new RerankingModelInfo("Publisher", "reranking", "Reranking", 40960);
    private static readonly IModelInfo[] Initial = [Reranking, Chat, Embedding];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task FirstCall_DiscoversAndCachesPerInstanceIncludingEmptyResults()
    {
        using CatalogProvider provider = new();
        Assert.AreEqual(0, provider.Discoveries);
        IReadOnlyList<IModelInfo> first = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(Initial, first.ToArray());
        Assert.AreSame(first, await provider.GetModelsAsync());
        Assert.AreEqual(1, provider.Discoveries);

        using CatalogProvider other = new() { Enumerate = _ => Task.FromResult<IReadOnlyList<IModelInfo>>([]) };
        Assert.AreEqual(0, other.Discoveries);
        IReadOnlyList<IModelInfo> empty = await other.GetModelsAsync();
        Assert.IsEmpty(empty);
        Assert.AreSame(empty, await other.GetModelsAsync());
        Assert.AreEqual(1, other.Discoveries);
        Assert.AreSame(first, await provider.GetModelsAsync());
    }

    [TestMethod]
    public async Task Refresh_ReturnsCopiedImmutableSnapshotPreservingOrderAndDuplicateIds()
    {
        MultiOperationModel combined = new();
        IModelInfo duplicate = new ModelInfo("Publisher", "chat", "Other chat", 1, 2, Features.None, Modalities.Text, Modalities.Text);
        List<IModelInfo> descriptors = [Reranking, combined, Embedding, Chat, duplicate];
        using CatalogProvider provider = new() { Enumerate = _ => Task.FromResult<IReadOnlyList<IModelInfo>>(descriptors) };
        IReadOnlyList<IModelInfo> first = await provider.GetModelsAsync();
        descriptors.Clear();
        CollectionAssert.AreEqual(new IModelInfo[] { Reranking, combined, Embedding, Chat, duplicate }, first.ToArray());
        CollectionAssert.AreEqual(new IModelInfo[] { combined, Chat, duplicate }, first.Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
        CollectionAssert.AreEqual(new IEmbeddingModelInfo[] { combined, Embedding }, first.OfType<IEmbeddingModelInfo>().ToArray());
        CollectionAssert.AreEqual(new IRerankingModelInfo[] { Reranking, combined }, first.OfType<IRerankingModelInfo>().ToArray());
        Assert.AreEqual(1, first.Count(model => ReferenceEquals(model, combined)));
        IList<IModelInfo> mutable = (IList<IModelInfo>)first;
        Assert.IsTrue(mutable.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => mutable.Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => mutable.Add(Chat));
        Assert.ThrowsExactly<NotSupportedException>(() => mutable[0] = Chat);

        IReadOnlyList<IModelInfo> empty = await provider.GetModelsAsync(refresh: true);
        Assert.IsEmpty(empty);
        Assert.AreNotSame(first, empty);
        Assert.AreSame(empty, await provider.GetModelsAsync());
        Assert.HasCount(5, first);
        Assert.AreEqual(2, provider.Discoveries);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConcurrentInitialCalls_ShareTheFirstSuccessfulDiscovery(bool empty)
    {
        TaskCompletionSource<IReadOnlyList<IModelInfo>> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CatalogProvider provider = new() { Enumerate = _ => result.Task };
        Task<IReadOnlyList<IModelInfo>>[] calls = Enumerable.Range(0, 12).Select(_ => provider.GetModelsAsync()).ToArray();
        Assert.AreEqual(1, provider.Discoveries);
        result.SetResult(empty ? [] : Initial);
        IReadOnlyList<IModelInfo>[] snapshots = await Task.WhenAll(calls).WaitAsync(Timeout);
        Assert.IsTrue(snapshots.All(snapshot => ReferenceEquals(snapshot, snapshots[0])));
        Assert.AreEqual(1, provider.Discoveries);
    }

    [TestMethod]
    public async Task ExplicitRefreshes_SerializeWhileCachedReadsReturnImmediately()
    {
        using CatalogProvider provider = new();
        IReadOnlyList<IModelInfo> initial = await provider.GetModelsAsync();
        TaskCompletionSource<IReadOnlyList<IModelInfo>> firstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<IModelInfo>> secondResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Enumerate = _ => provider.Discoveries == 2 ? firstResult.Task : StartSecond();
        Task<IReadOnlyList<IModelInfo>> StartSecond()
        {
            secondStarted.SetResult();
            return secondResult.Task;
        }
        Task<IReadOnlyList<IModelInfo>> first = provider.GetModelsAsync(refresh: true);
        Task<IReadOnlyList<IModelInfo>> second = provider.GetModelsAsync(refresh: true);
        try
        {
            Assert.IsFalse(secondStarted.Task.IsCompleted);
            Task<IReadOnlyList<IModelInfo>> read = provider.GetModelsAsync();
            Assert.IsTrue(read.IsCompletedSuccessfully);
            Assert.AreSame(initial, await read);
            firstResult.SetResult([ReplacementChat, Embedding]);
            await secondStarted.Task.WaitAsync(Timeout);
            IReadOnlyList<IModelInfo> firstSnapshot = await first.WaitAsync(Timeout);
            Assert.AreSame(firstSnapshot, await provider.GetModelsAsync());
            Assert.AreSame(ReplacementChat, firstSnapshot[0]);
        }
        finally
        {
            firstResult.TrySetResult([]);
            secondResult.TrySetResult([Reranking]);
            await Task.WhenAll(first, second).WaitAsync(Timeout);
        }
        Assert.AreSame(await second, await provider.GetModelsAsync());
        Assert.AreSame(Reranking, (await second).Single());
        Assert.AreEqual(3, provider.Discoveries);
        CollectionAssert.AreEqual(Initial, initial.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedDiscovery_PreservesSnapshotOrLeavesFirstCallUninitialized(bool initialized)
    {
        using CatalogProvider provider = new();
        IReadOnlyList<IModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        provider.Enumerate = _ => throw new InvalidOperationException("Discovery failed.");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync(refresh: initialized));
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<IModelInfo>>([ReplacementChat]);
        if (initialized)
        {
            Assert.AreSame(previous, await provider.GetModelsAsync());
        }
        IReadOnlyList<IModelInfo> recovered = await provider.GetModelsAsync(refresh: initialized);
        Assert.AreSame(ReplacementChat, recovered.Single());
        Assert.AreSame(recovered, await provider.GetModelsAsync());
        Assert.AreEqual(initialized ? 3 : 2, provider.Discoveries);
    }

    [TestMethod]
    public async Task WaitingInitialCall_RetriesAfterTheFirstDiscoveryFails()
    {
        TaskCompletionSource<IReadOnlyList<IModelInfo>> failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CatalogProvider provider = new();
        provider.Enumerate = _ => provider.Discoveries == 1 ? failed.Task : Task.FromResult<IReadOnlyList<IModelInfo>>(Initial);
        Task<IReadOnlyList<IModelInfo>> first = provider.GetModelsAsync();
        Task<IReadOnlyList<IModelInfo>> queued = provider.GetModelsAsync();
        failed.SetException(new InvalidOperationException("Discovery failed."));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => first.WaitAsync(Timeout));
        IReadOnlyList<IModelInfo> recovered = await queued.WaitAsync(Timeout);
        CollectionAssert.AreEqual(Initial, recovered.ToArray());
        Assert.AreSame(recovered, await provider.GetModelsAsync());
        Assert.AreEqual(2, provider.Discoveries);
    }

    [TestMethod]
    [DataRow(ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Reranking)]
    public async Task InvalidDescriptor_PreservesTheEntireSnapshot(ModelOperations operation)
    {
        using CatalogProvider provider = new();
        IReadOnlyList<IModelInfo> previous = await provider.GetModelsAsync();
        Mock<IModelInfo> invalid = new();
        invalid.SetupGet(model => model.Operations).Returns(ModelOperations.Chat | operation);
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<IModelInfo>>([ReplacementChat, invalid.Object]);
        ArgumentException error = await Assert.ThrowsExactlyAsync<ArgumentException>(() => provider.GetModelsAsync(refresh: true));
        Assert.AreEqual("descriptors", error.ParamName);
        StringAssert.Contains(error.Message, operation == ModelOperations.Embeddings ? nameof(IEmbeddingModelInfo) : nameof(IRerankingModelInfo));
        Assert.AreSame(previous, await provider.GetModelsAsync());
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CancellationAfterEnumerationOrDuringCopy_DoesNotPublish(bool initialized, bool duringCopy)
    {
        using CatalogProvider provider = new();
        IReadOnlyList<IModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        using CancellationTokenSource cancellation = new();
        provider.Enumerate = _ =>
        {
            if (duringCopy)
            {
                return Task.FromResult<IReadOnlyList<IModelInfo>>(new DeferredDescriptors(cancellation.Cancel));
            }
            cancellation.Cancel();
            return Task.FromResult<IReadOnlyList<IModelInfo>>([ReplacementChat]);
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(refresh: initialized, cancellationToken: cancellation.Token));
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<IModelInfo>>(Initial);
        if (initialized)
        {
            Assert.AreSame(previous, await provider.GetModelsAsync());
        }
        CollectionAssert.AreEqual(Initial, (await provider.GetModelsAsync(refresh: initialized)).ToArray());
    }

    [TestMethod]
    public async Task FailureDuringCopy_PreservesSnapshotAndAllowsRecovery()
    {
        using CatalogProvider provider = new();
        IReadOnlyList<IModelInfo> previous = await provider.GetModelsAsync();
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<IModelInfo>>(new DeferredDescriptors(() => throw new InvalidOperationException("Copy failed.")));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync(refresh: true));
        Assert.AreSame(previous, await provider.GetModelsAsync());
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<IModelInfo>>([]);
        Assert.IsEmpty(await provider.GetModelsAsync(refresh: true));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreCanceledCalls_ThrowBeforeDiscoveryOrCachedRetrieval(bool initialized)
    {
        using CatalogProvider provider = new();
        IReadOnlyList<IModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        int discoveries = provider.Discoveries;
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        foreach (bool refresh in new[] { false, true })
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(refresh, cancellation.Token));
            Assert.AreEqual(discoveries, provider.Discoveries);
        }
        if (initialized)
        {
            Assert.AreSame(previous, await provider.GetModelsAsync());
        }
        else
        {
            Assert.HasCount(3, await provider.GetModelsAsync());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QueuedCancellation_DoesNotEnumerateOrDisruptDiscovery(bool refresh)
    {
        TaskCompletionSource<IReadOnlyList<IModelInfo>> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CatalogProvider provider = new() { Enumerate = _ => result.Task };
        Task<IReadOnlyList<IModelInfo>> first = provider.GetModelsAsync();
        using CancellationTokenSource cancellation = new();
        Task<IReadOnlyList<IModelInfo>> queued = provider.GetModelsAsync(refresh, cancellation.Token);
        cancellation.Cancel();
        try
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => queued.WaitAsync(Timeout));
            Assert.AreEqual(1, provider.Discoveries);
        }
        finally
        {
            result.TrySetResult(Initial);
            await first.WaitAsync(Timeout);
        }
        Assert.AreSame(await first, await provider.GetModelsAsync());
    }

    [TestMethod]
    public async Task ChatCapabilityUpdates_SerializeWithRefreshAndPreserveOtherEntriesAndSnapshots()
    {
        using CatalogProvider provider = new();
        IReadOnlyList<IModelInfo> previous = await provider.GetModelsAsync();
        TaskCompletionSource<IReadOnlyList<IModelInfo>> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Enumerate = _ => result.Task;
        Task refresh = provider.GetModelsAsync(refresh: true);
        TaskCompletionSource updateStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task update = Task.Run(() =>
        {
            updateStarted.SetResult();
            provider.UpdateChatModels(model =>
            {
                Assert.AreSame(Chat, model);
                return ReplacementChat;
            });
        });
        try
        {
            await updateStarted.Task.WaitAsync(Timeout);
            Assert.IsFalse(update.IsCompleted);
            Assert.AreSame(previous, await provider.GetModelsAsync());
        }
        finally
        {
            result.TrySetResult(Initial);
            await Task.WhenAll(refresh, update).WaitAsync(Timeout);
        }
        IReadOnlyList<IModelInfo> current = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new IModelInfo[] { Reranking, ReplacementChat, Embedding }, current.ToArray());
        CollectionAssert.AreEqual(Initial, previous.ToArray());
        Assert.AreNotSame(previous, current);
    }

    [TestMethod]
    public async Task ChatCapabilityUpdateBeforeDiscovery_DoesNotInitializeCache()
    {
        using CatalogProvider provider = new();
        provider.UpdateChatModels(_ => throw new AssertFailedException("No models have been discovered."));
        Assert.AreEqual(0, provider.Discoveries);
        CollectionAssert.AreEqual(Initial, (await provider.GetModelsAsync()).ToArray());
        Assert.AreEqual(1, provider.Discoveries);
    }

    private sealed class CatalogProvider : ModelProvider, IModelProvider
    {
        internal CatalogProvider() : base(Provider.LLama) { }
        internal Func<CancellationToken, Task<IReadOnlyList<IModelInfo>>> Enumerate { get; set; } = _ => Task.FromResult<IReadOnlyList<IModelInfo>>(Initial);
        internal int Discoveries { get; private set; }
        protected override Task<IReadOnlyList<IModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
        {
            this.Discoveries++;
            return this.Enumerate(cancellationToken);
        }
        public IChatClient GetChatClient(IModelInfo modelInfo) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class DeferredDescriptors(Action onEnumerated) : IReadOnlyList<IModelInfo>
    {
        public int Count => Initial.Length;
        public IModelInfo this[int index] => throw new NotSupportedException();
        public IEnumerator<IModelInfo> GetEnumerator()
        {
            foreach (IModelInfo descriptor in Initial)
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
