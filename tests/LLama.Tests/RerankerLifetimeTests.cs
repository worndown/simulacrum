using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankerLifetimeTests
{
    [TestMethod]
    [Timeout(15000, CooperativeCancellation = true)]
    public async Task DisposalDuringActiveWork_WaitsAndRejectsQueuedAndNewCalls()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource disposalStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var (client, backend) = RerankerTestSupport.Client(new() { OnEvaluate = async _ => { entered.SetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(5)); } });
        Task<RerankResponse> active = client.RerankAsync("q", ["active"]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<RerankResponse> queued = client.RerankAsync("q", ["queued"]);
        Task disposal = Task.Run(() => { disposalStarted.SetResult(); client.Dispose(); });
        await disposalStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Observe the public disposed flag deterministically, while the native operation remains blocked.
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            Exception? error = null;
            try { await client.RerankAsync("", []); }
            catch (Exception ex) { error = ex; }
            if (error is ObjectDisposedException) break;
            Assert.IsInstanceOfType<ArgumentException>(error);
            if (DateTime.UtcNow > deadline) Assert.Fail("Disposal did not mark the client disposed.");
            await Task.Yield();
        }
        Assert.IsFalse(backend.Disposed);
        Assert.IsFalse(disposal.IsCompleted);
        Assert.IsFalse(queued.IsCompleted);
        Assert.AreEqual(1, backend.Resets);
        release.SetResult();
        Assert.HasCount(1, (await active.WaitAsync(TimeSpan.FromSeconds(5))).Results);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => queued);
        await disposal.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(backend.Disposed);
        Assert.AreEqual(1, backend.Disposals);
        Assert.HasCount(1, backend.Prompts);
        Assert.AreEqual(2, backend.Resets);
        client.Dispose();
        Assert.AreEqual(1, backend.Disposals);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.RerankAsync("q", ["later"]));
    }

    [TestMethod]
    public async Task ResetFailure_FaultsClientAndPreservesTheOriginalRequestException()
    {
        foreach (bool failEvaluation in new[] { false, true })
        {
            int resets = 0;
            InvalidOperationException resetFailure = new("reset failed");
            InvalidOperationException original = new("evaluate failed");
            var (client, backend) = RerankerTestSupport.Client(new()
            {
                OnEvaluate = _ => failEvaluation ? Task.FromException(original) : Task.CompletedTask,
                OnReset = () => { if (++resets == 2) throw resetFailure; }
            });
            using (client)
            {
                InvalidOperationException first = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.RerankAsync("q", ["one"]));
                if (failEvaluation) Assert.AreSame(original, first);
                else Assert.AreSame(resetFailure, first.InnerException);
                int backendCalls = backend.Prompts.Count;
                InvalidOperationException next = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.RerankAsync("q", ["two"]));
                Assert.AreSame(resetFailure, next.InnerException);
                Assert.HasCount(backendCalls, backend.Prompts);
                Assert.AreEqual(2, backend.Resets);
            }
        }
        int attempts = 0;
        var (initialResetClient, initialResetBackend) = RerankerTestSupport.Client(new()
        { OnReset = () => { if (++attempts == 1) throw new InvalidOperationException("initial reset"); } });
        using (initialResetClient)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => initialResetClient.RerankAsync("q", ["one"]));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => initialResetClient.RerankAsync("q", ["two"]));
            Assert.HasCount(0, initialResetBackend.Evaluations);
        }
    }

    [TestMethod]
    public async Task FailedConstructionAndDisposal_ReleaseOwnedResourcesAndRemainIdempotent()
    {
        ScriptedRerankingBackend invalid = new() { ContextSize = 0 };
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new LLamaRerankerClient(RerankerTestSupport.Model(), invalid, new ScriptedRerankingProfile()));
        Assert.AreEqual(1, invalid.Disposals);
        ScriptedRerankingBackend missingProfile = new();
        Assert.ThrowsExactly<ArgumentNullException>(() => new LLamaRerankerClient(RerankerTestSupport.Model(), missingProfile, null!));
        Assert.AreEqual(1, missingProfile.Disposals);
        var (client, backend) = RerankerTestSupport.Client(new() { OnDispose = () => throw new InvalidOperationException("dispose failed") });
        Assert.ThrowsExactly<InvalidOperationException>(() => client.Dispose());
        client.Dispose();
        Assert.AreEqual(1, backend.Disposals);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.RerankAsync("q", []));
    }
}
