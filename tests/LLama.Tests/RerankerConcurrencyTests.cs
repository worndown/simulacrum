using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankerConcurrencyTests
{
    [TestMethod]
    [Timeout(15000, CooperativeCancellation = true)]
    public async Task OverlappingRequests_SerializeAndQueuedCancellationDoesNoBackendWork()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int evaluations = 0;
        var (client, backend) = RerankerTestSupport.Client(new()
        { OnEvaluate = async _ => { if (++evaluations == 1) { entered.SetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(5)); } } });
        using (client)
        {
            Task<RerankResponse> active = client.RerankAsync("q", ["active"]);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using CancellationTokenSource cancellation = new();
            Task<RerankResponse> cancelled = client.RerankAsync("q", ["cancelled"], cancellationToken: cancellation.Token);
            Task<RerankResponse> queued = client.RerankAsync("q", ["queued"]);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Assert.HasCount(1, backend.Prompts);
            Assert.HasCount(1, backend.Evaluations);
            Assert.AreEqual(1, backend.Resets);
            Assert.IsFalse(active.IsCompleted);
            Assert.IsFalse(queued.IsCompleted);
            release.SetResult();
            await Task.WhenAll(active, queued).WaitAsync(TimeSpan.FromSeconds(5));
            CollectionAssert.AreEqual(new[] { "default:q:active", "default:q:queued" }, backend.Prompts);
            Assert.AreEqual(2, backend.Reads);
            Assert.AreEqual(4, backend.Resets);
        }
    }

    [TestMethod]
    [Timeout(15000, CooperativeCancellation = true)]
    public async Task CancellationDuringNativeWork_AwaitsItBeforeResetOrReleasingGate()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int evaluations = 0;
        var (client, backend) = RerankerTestSupport.Client(new()
        { OnEvaluate = async _ => { if (++evaluations == 1) { entered.SetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(5)); } } });
        using (client)
        using (CancellationTokenSource cancellation = new())
        {
            Task<RerankResponse> active = client.RerankAsync("q", ["active"], cancellationToken: cancellation.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task<RerankResponse> queued = client.RerankAsync("q", ["queued"]);
            cancellation.Cancel();
            Assert.IsFalse(active.IsCompleted);
            Assert.IsFalse(queued.IsCompleted);
            Assert.AreEqual(1, backend.Resets);
            Assert.HasCount(1, backend.Prompts);
            release.SetResult();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => active);
            Assert.HasCount(1, (await queued.WaitAsync(TimeSpan.FromSeconds(5))).Results);
            Assert.AreEqual(1, backend.Reads);
            Assert.AreEqual(4, backend.Resets);
        }
    }

    [TestMethod]
    public async Task CancellationBetweenChunksPairsAndAfterFinalOutput_ReturnsNoResponse()
    {
        foreach (string phase in new[] { "chunk", "pair", "last" })
        {
            using CancellationTokenSource cancellation = new();
            int evaluations = 0, reads = 0;
            var (client, backend) = RerankerTestSupport.Client(new()
            {
                BatchSize = phase == "chunk" ? 1 : 8,
                OnEvaluate = _ => { if (phase == "chunk" && ++evaluations == 1) cancellation.Cancel(); return Task.CompletedTask; },
                OnRead = () => { if ((phase == "pair" && ++reads == 1) || phase == "last") cancellation.Cancel(); }
            });
            using (client)
            {
                await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => client.RerankAsync("q",
                    phase == "last" ? ["one"] : ["one", "two"], cancellationToken: cancellation.Token));
                Assert.HasCount(1, backend.Evaluations);
                Assert.AreEqual(2, backend.Resets);
                Assert.HasCount(1, (await client.RerankAsync("q", ["recovery"])).Results);
            }
        }
    }
}
