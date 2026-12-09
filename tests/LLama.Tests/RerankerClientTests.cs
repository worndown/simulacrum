using System.Collections;
using System.Runtime.InteropServices;
using LLama.Native;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankerClientTests
{
    [TestMethod]
    public async Task ValidationAndEmptyRequests_DoNotEvaluate()
    {
        var (client, backend) = RerankerTestSupport.Client();
        using (client)
        {
            Assert.AreEqual("query", (await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => client.RerankAsync(null!, []))).ParamName);
            Assert.AreEqual("query", (await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RerankAsync(" \t", []))).ParamName);
            Assert.AreEqual("documents", (await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => client.RerankAsync("q", null!))).ParamName);
            foreach (int topN in new[] { 0, -1 })
                Assert.AreEqual("TopN", (await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.RerankAsync("q", [], new() { TopN = topN }))).ParamName);
            StringAssert.Contains((await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RerankAsync("q", ["ok", null!]))).Message, "index 1");
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => client.RerankAsync("q", [], cancellationToken: cancellation.Token));
            RerankResponse empty = await client.RerankAsync("q", []);
            Assert.HasCount(0, empty.Results);
            Assert.AreEqual(0L, empty.Usage!.InputTokenCount);
            Assert.AreEqual(0L, empty.Usage.TotalTokenCount);
            Assert.AreEqual(0L, empty.Usage.OutputTokenCount);
            Assert.AreEqual("Qwen3-Reranker-test", empty.ModelId);
            Assert.AreEqual(RerankScoreKind.Logit, empty.ScoreKind);
            Assert.IsNull(empty.RawRepresentation);
            Assert.AreEqual(0, backend.Resets);
            Assert.HasCount(0, backend.Prompts);
            Assert.HasCount(0, backend.Evaluations);
        }
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.RerankAsync("q", []));
    }

    [TestMethod]
    public async Task NativeOrderingAndTopN_PrecedeNormalizationAndPreserveDuplicates()
    {
        foreach (int? topN in new int?[] { null, 1, 3, 10 })
        {
            var (client, backend) = RerankerTestSupport.Client();
            using (client)
            {
                foreach (float score in new[] { 100f, 101f, 101f, -100f }) backend.Outputs.Enqueue([score]);
                RerankResponse response = await client.RerankAsync("q", ["duplicate", "duplicate", "", " "], new() { TopN = topN, NormalizeScores = true });
                int[] expected = new[] { 1, 2, 0, 3 }.Take(topN ?? 4).ToArray();
                CollectionAssert.AreEqual(expected, response.Results.Select(result => result.Index).ToArray());
                Assert.AreEqual(1f, response.Results[0].Score);
                Assert.AreEqual(RerankScoreKind.Probability, response.ScoreKind);
                Assert.HasCount(4, backend.Evaluations);
                Assert.AreEqual(12L, response.Usage!.InputTokenCount);
                Assert.AreEqual(12L, response.Usage.TotalTokenCount);
                Assert.AreEqual(0L, response.Usage.OutputTokenCount);
                Assert.AreEqual(5, backend.Resets);
            }
        }
        var (rawClient, rawBackend) = RerankerTestSupport.Client();
        using (rawClient)
        {
            rawBackend.Outputs.Enqueue([-2]);
            RerankResponse raw = await rawClient.RerankAsync("q", ["doc"]);
            Assert.AreEqual(-2f, raw.Results[0].Score);
            Assert.AreEqual(RerankScoreKind.Logit, raw.ScoreKind);
        }
    }

    [TestMethod]
    public async Task ContextPreflightAndChunking_UseTheSamePreparedArrayAndCountOverheadOnce()
    {
        ScriptedRerankingBackend backend = new()
        {
            ContextSize = 10, BatchSize = 4,
            Tokenizer = text => Enumerable.Range(0, text.EndsWith("bad") ? 11 : 10).Select(i => (LLamaToken)i).ToArray()
        };
        var (client, _) = RerankerTestSupport.Client(backend);
        using (client)
        {
            ArgumentException error = await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RerankAsync("q", ["valid", "bad"]));
            Assert.AreEqual("documents", error.ParamName);
            StringAssert.Contains(error.Message, "index 1");
            StringAssert.Contains(error.Message, "11 prepared tokens");
            StringAssert.Contains(error.Message, "context limit of 10");
            Assert.HasCount(0, backend.Evaluations);
            backend.Prepared.Clear();
            RerankResponse response = await client.RerankAsync("q", ["valid"]);
            Assert.AreEqual(10L, response.Usage!.InputTokenCount);
            CollectionAssert.AreEqual(new[] { 0, 4, 8 }, backend.Evaluations.Select(e => e.Position).ToArray());
            CollectionAssert.AreEqual(new[] { false, false, true }, backend.Evaluations.Select(e => e.Final).ToArray());
            foreach (RerankEvaluation evaluation in backend.Evaluations)
            {
                Assert.IsTrue(MemoryMarshal.TryGetArray(evaluation.Tokens, out ArraySegment<LLamaToken> segment));
                Assert.AreSame(backend.Prepared[0], segment.Array);
            }
            CollectionAssert.AreEqual(backend.Prepared[0], backend.Evaluations.SelectMany(e => e.Tokens.ToArray()).ToArray());
        }
        ScriptedRerankingBackend noncausal = new() { ContextSize = 10, BatchSize = 3, Tokenizer = _ => new LLamaToken[4] };
        var (noncausalClient, _) = RerankerTestSupport.Client(noncausal, new ScriptedRerankingProfile { IsCausal = false });
        using (noncausalClient)
        {
            ArgumentException error = await Assert.ThrowsExactlyAsync<ArgumentException>(() => noncausalClient.RerankAsync("q", ["doc"]));
            StringAssert.Contains(error.Message, "noncausal profile requires full-sequence");
            StringAssert.Contains(error.Message, "batch limit of 3");
            Assert.HasCount(0, noncausal.Evaluations);
        }
        var (exactClient, _) = RerankerTestSupport.Client(new() { ContextSize = 3, BatchSize = 3 }, new ScriptedRerankingProfile { IsCausal = false });
        using (exactClient) Assert.HasCount(1, (await exactClient.RerankAsync("q", ["doc"])).Results);
    }

    [TestMethod]
    public async Task InvalidScoresAndBackendFailures_ReturnNoPartialResponseAndRecoverAfterReset()
    {
        foreach (float score in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var (client, backend) = RerankerTestSupport.Client();
            using (client)
            {
                backend.Outputs.Enqueue([1]); backend.Outputs.Enqueue([score]);
                StringAssert.Contains((await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.RerankAsync("q", ["a", "b"]))).Message, "index 1");
                Assert.AreEqual(3, backend.Resets);
                Assert.HasCount(1, (await client.RerankAsync("q", ["recovery"])).Results);
            }
        }
        int evaluations = 0;
        InvalidOperationException original = new("evaluation failed");
        var (failedClient, failedBackend) = RerankerTestSupport.Client(new()
        { OnEvaluate = _ => ++evaluations == 1 ? Task.FromException(original) : Task.CompletedTask });
        using (failedClient)
        {
            Assert.AreSame(original, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => failedClient.RerankAsync("q", ["a"])));
            Assert.AreEqual(2, failedBackend.Resets);
            Assert.HasCount(1, (await failedClient.RerankAsync("q", ["a"])).Results);
        }
    }

    [TestMethod]
    public async Task OneEnumerationAndSnapshot_TakePlaceBeforeWaitingForTheGate()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var (client, backend) = RerankerTestSupport.Client(new()
        { OnEvaluate = async _ => { if (++calls == 1) { entered.SetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(5)); } } });
        using (client)
        {
            Task<RerankResponse> first = client.RerankAsync("q", ["hold"]);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            CountingDocuments documents = new(["first", "second"]);
            RerankOptions options = new() { TopN = 1, Instruction = "original", NormalizeScores = true };
            Task<RerankResponse> queued = client.RerankAsync("q", documents, options);
            Assert.AreEqual(1, documents.Enumerations);
            options.TopN = 2; options.Instruction = "changed"; options.NormalizeScores = false;
            documents.Values[0] = "changed";
            release.SetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            RerankResponse response = await queued.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.HasCount(1, response.Results);
            Assert.AreEqual(RerankScoreKind.Probability, response.ScoreKind);
            CollectionAssert.AreEqual(new[] { "default:q:hold", "original:q:first", "original:q:second" }, backend.Prompts);
            Assert.AreEqual(1, documents.Enumerations);
        }
    }

    private sealed class CountingDocuments(string[] values) : IEnumerable<string>
    {
        internal string[] Values => values;
        internal int Enumerations { get; private set; }
        public IEnumerator<string> GetEnumerator()
        {
            this.Enumerations++;
            if (this.Enumerations > 1) throw new InvalidOperationException("Enumerated twice.");
            return ((IEnumerable<string>)values).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
