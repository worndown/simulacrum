using System.Collections;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelCatalogTests
{
    private static readonly ModelInfo Chat = new ModelInfo("chat")
    {
        Publisher = "Publisher",
        Name = "Chat",
        MaxOutputTokens = 1024,
        ContextLength = 4096,
        InputModality = Modalities.Text,
        OutputModality = Modalities.Text,
        Capabilities = new ModelCapabilities { Chat = true, Functions = false },
        Reasoning = ReasoningCapabilities.None
    };
    private static readonly ModelInfo ReplacementChat = new ModelInfo("chat")
    {
        Publisher = "Publisher",
        Name = "Updated chat",
        MaxOutputTokens = 1024,
        ContextLength = 4096,
        InputModality = Modalities.Text,
        OutputModality = Modalities.Text,
        Capabilities = new ModelCapabilities { Chat = true, Functions = true },
        Reasoning = ReasoningCapabilities.None
    };
    private static readonly ModelInfo Embedding = new ModelInfo("embedding")
    {
        Publisher = "Publisher",
        Name = "Embedding",
        ContextLength = 4096,
        Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
        Embedding = new EmbeddingModelDetails { DefaultDimensions = 384, SupportsDimensionReduction = false },
        InputModality = Modalities.Text,
        OutputModality = Modalities.Vector,
        Reasoning = ReasoningCapabilities.None
    };
    private static readonly ModelInfo Reranking = new ModelInfo("reranking")
    {
        Publisher = "Publisher",
        Name = "Reranking",
        ContextLength = 40960,
        Capabilities = new ModelCapabilities { Reranking = true, Functions = false },
        InputModality = Modalities.Text,
        OutputModality = Modalities.Scalar,
        Reasoning = ReasoningCapabilities.None
    };
    private static readonly ModelInfo[] Initial = [Reranking, Chat, Embedding];
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task FirstCall_DiscoversAndCachesPerInstanceIncludingEmptyResults()
    {
        using CatalogProvider provider = new();
        Assert.AreEqual(0, provider.Discoveries);
        IReadOnlyList<ModelInfo> first = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(Initial, first.ToArray());
        Assert.AreSame(first, await provider.GetModelsAsync());
        Assert.AreEqual(1, provider.Discoveries);

        using CatalogProvider other = new() { Enumerate = _ => Task.FromResult<IReadOnlyList<ModelInfo>>([]) };
        Assert.AreEqual(0, other.Discoveries);
        IReadOnlyList<ModelInfo> empty = await other.GetModelsAsync();
        Assert.IsEmpty(empty);
        Assert.AreSame(empty, await other.GetModelsAsync());
        Assert.AreEqual(1, other.Discoveries);
        Assert.AreSame(first, await provider.GetModelsAsync());
    }

    [TestMethod]
    public async Task Refresh_ReturnsCopiedImmutableSnapshotPreservingOrderAndDuplicateIds()
    {
        ModelInfo combined = new("combined") { Capabilities = new() { Chat = true, Embeddings = true, Reranking = true } };
        ModelInfo duplicate = new ModelInfo("chat")
        {
            Publisher = "Publisher",
            Name = "Other chat",
            MaxOutputTokens = 1,
            ContextLength = 2,
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Capabilities = new ModelCapabilities { Chat = true, Functions = false },
            Reasoning = ReasoningCapabilities.None
        };
        List<ModelInfo> descriptors = [Reranking, combined, Embedding, Chat, duplicate];
        using CatalogProvider provider = new() { Enumerate = _ => Task.FromResult<IReadOnlyList<ModelInfo>>(descriptors) };
        IReadOnlyList<ModelInfo> first = await provider.GetModelsAsync();
        descriptors.Clear();
        CollectionAssert.AreEqual(new ModelInfo[] { Reranking, combined, Embedding, Chat, duplicate }, first.ToArray());
        CollectionAssert.AreEqual(new ModelInfo[] { combined, Chat, duplicate }, first.Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        CollectionAssert.AreEqual(new ModelInfo[] { combined, Embedding }, first.Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        CollectionAssert.AreEqual(new ModelInfo[] { Reranking, combined }, first.Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        Assert.AreEqual(1, first.Count(model => ReferenceEquals(model, combined)));
        IList<ModelInfo> mutable = (IList<ModelInfo>)first;
        Assert.IsTrue(mutable.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => mutable.Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => mutable.Add(Chat));
        Assert.ThrowsExactly<NotSupportedException>(() => mutable[0] = Chat);

        IReadOnlyList<ModelInfo> empty = await provider.GetModelsAsync(refresh: true);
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
        TaskCompletionSource<IReadOnlyList<ModelInfo>> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CatalogProvider provider = new() { Enumerate = _ => result.Task };
        Task<IReadOnlyList<ModelInfo>>[] calls = Enumerable.Range(0, 12).Select(_ => provider.GetModelsAsync()).ToArray();
        Assert.AreEqual(1, provider.Discoveries);
        result.SetResult(empty ? [] : Initial);
        IReadOnlyList<ModelInfo>[] snapshots = await Task.WhenAll(calls).WaitAsync(Timeout);
        Assert.IsTrue(snapshots.All(snapshot => ReferenceEquals(snapshot, snapshots[0])));
        Assert.AreEqual(1, provider.Discoveries);
    }

    [TestMethod]
    public async Task ExplicitRefreshes_SerializeWhileCachedReadsReturnImmediately()
    {
        using CatalogProvider provider = new();
        IReadOnlyList<ModelInfo> initial = await provider.GetModelsAsync();
        TaskCompletionSource<IReadOnlyList<ModelInfo>> firstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<ModelInfo>> secondResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Enumerate = _ => provider.Discoveries == 2 ? firstResult.Task : StartSecond();
        Task<IReadOnlyList<ModelInfo>> StartSecond()
        {
            secondStarted.SetResult();
            return secondResult.Task;
        }
        Task<IReadOnlyList<ModelInfo>> first = provider.GetModelsAsync(refresh: true);
        Task<IReadOnlyList<ModelInfo>> second = provider.GetModelsAsync(refresh: true);
        try
        {
            Assert.IsFalse(secondStarted.Task.IsCompleted);
            Task<IReadOnlyList<ModelInfo>> read = provider.GetModelsAsync();
            Assert.IsTrue(read.IsCompletedSuccessfully);
            Assert.AreSame(initial, await read);
            firstResult.SetResult([ReplacementChat, Embedding]);
            await secondStarted.Task.WaitAsync(Timeout);
            IReadOnlyList<ModelInfo> firstSnapshot = await first.WaitAsync(Timeout);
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
        IReadOnlyList<ModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        provider.Enumerate = _ => throw new InvalidOperationException("Discovery failed.");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync(refresh: initialized));
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<ModelInfo>>([ReplacementChat]);
        if (initialized)
        {
            Assert.AreSame(previous, await provider.GetModelsAsync());
        }
        IReadOnlyList<ModelInfo> recovered = await provider.GetModelsAsync(refresh: initialized);
        Assert.AreSame(ReplacementChat, recovered.Single());
        Assert.AreSame(recovered, await provider.GetModelsAsync());
        Assert.AreEqual(initialized ? 3 : 2, provider.Discoveries);
    }

    [TestMethod]
    public async Task WaitingInitialCall_RetriesAfterTheFirstDiscoveryFails()
    {
        TaskCompletionSource<IReadOnlyList<ModelInfo>> failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CatalogProvider provider = new();
        provider.Enumerate = _ => provider.Discoveries == 1 ? failed.Task : Task.FromResult<IReadOnlyList<ModelInfo>>(Initial);
        Task<IReadOnlyList<ModelInfo>> first = provider.GetModelsAsync();
        Task<IReadOnlyList<ModelInfo>> queued = provider.GetModelsAsync();
        failed.SetException(new InvalidOperationException("Discovery failed."));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => first.WaitAsync(Timeout));
        IReadOnlyList<ModelInfo> recovered = await queued.WaitAsync(Timeout);
        CollectionAssert.AreEqual(Initial, recovered.ToArray());
        Assert.AreSame(recovered, await provider.GetModelsAsync());
        Assert.AreEqual(2, provider.Discoveries);
    }

    [TestMethod]
    public async Task PartialAndMultiOperationDescriptors_AreAcceptedWithoutDetails()
    {
        using CatalogProvider provider = new();
        ModelInfo unknown = new("unknown");
        ModelInfo combined = new("combined") { Capabilities = new() { Chat = true, Embeddings = true } };
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<ModelInfo>>([unknown, combined]);
        IReadOnlyList<ModelInfo> snapshot = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new[] { unknown, combined }, snapshot.ToArray());
        Assert.IsNull(snapshot[1].Embedding);
        Assert.IsNull(snapshot[0].Supports(ModelOperations.Chat));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CancellationAfterEnumerationOrDuringCopy_DoesNotPublish(bool initialized, bool duringCopy)
    {
        using CatalogProvider provider = new();
        IReadOnlyList<ModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        using CancellationTokenSource cancellation = new();
        provider.Enumerate = _ =>
        {
            if (duringCopy)
            {
                return Task.FromResult<IReadOnlyList<ModelInfo>>(new DeferredDescriptors(cancellation.Cancel));
            }
            cancellation.Cancel();
            return Task.FromResult<IReadOnlyList<ModelInfo>>([ReplacementChat]);
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(refresh: initialized, cancellationToken: cancellation.Token));
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<ModelInfo>>(Initial);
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
        IReadOnlyList<ModelInfo> previous = await provider.GetModelsAsync();
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<ModelInfo>>(new DeferredDescriptors(() => throw new InvalidOperationException("Copy failed.")));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync(refresh: true));
        Assert.AreSame(previous, await provider.GetModelsAsync());
        provider.Enumerate = _ => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        Assert.IsEmpty(await provider.GetModelsAsync(refresh: true));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreCanceledCalls_ThrowBeforeDiscoveryOrCachedRetrieval(bool initialized)
    {
        using CatalogProvider provider = new();
        IReadOnlyList<ModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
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
        TaskCompletionSource<IReadOnlyList<ModelInfo>> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CatalogProvider provider = new() { Enumerate = _ => result.Task };
        Task<IReadOnlyList<ModelInfo>> first = provider.GetModelsAsync();
        using CancellationTokenSource cancellation = new();
        Task<IReadOnlyList<ModelInfo>> queued = provider.GetModelsAsync(refresh, cancellation.Token);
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
        IReadOnlyList<ModelInfo> previous = await provider.GetModelsAsync();
        TaskCompletionSource<IReadOnlyList<ModelInfo>> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
        IReadOnlyList<ModelInfo> current = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new ModelInfo[] { Reranking, ReplacementChat, Embedding }, current.ToArray());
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
        internal Func<CancellationToken, Task<IReadOnlyList<ModelInfo>>> Enumerate { get; set; } = _ => Task.FromResult<IReadOnlyList<ModelInfo>>(Initial);
        internal int Discoveries { get; private set; }
        protected override Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
        {
            this.Discoveries++;
            return this.Enumerate(cancellationToken);
        }
        public IChatClient GetChatClient(ModelInfo modelInfo) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class DeferredDescriptors(Action onEnumerated) : IReadOnlyList<ModelInfo>
    {
        public int Count => Initial.Length;
        public ModelInfo this[int index] => throw new NotSupportedException();
        public IEnumerator<ModelInfo> GetEnumerator()
        {
            foreach (ModelInfo descriptor in Initial)
            {
                yield return descriptor;
            }
            onEnumerated();
        }
        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }

}
