using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingGeneratorConcurrencyTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private static readonly ModelInfo Model = new ModelInfo("embedding")
    {
        Publisher = "Test",
        Name = "Embedding",
        ContextLength = 512,
        Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
        Embedding = new EmbeddingModelDetails { DefaultDimensions = 1, SupportsDimensionReduction = false },
        InputModality = Modalities.Text,
        OutputModality = Modalities.Vector,
        Reasoning = ReasoningCapabilities.None
    };

    [TestMethod]
    [DataRow(64, 65)]
    [DataRow(65, 64)]
    public async Task OverlappingDimensionRequests_KeepTheirResolvedWidths(int firstDimensions, int secondDimensions)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> calls = new();
        ModelInfo model = new ModelInfo("reduction")
        {
            Publisher = "Test",
            Name = "Reduction",
            ContextLength = 512,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 128, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };
        using LLamaEmbeddingGenerator generator = new(async (value, token) =>
        {
            calls.Enqueue(value);
            if (value == "first")
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }

            float[] vector = new float[128];
            vector[0] = 3;
            vector[1] = 4;
            vector[64] = 12;
            return [vector];
        }, model, _ => 1, 512, 512);
        EmbeddingGenerationOptions firstOptions = new() { Dimensions = firstDimensions };
        EmbeddingGenerationOptions secondOptions = new() { Dimensions = secondDimensions };
        Task<GeneratedEmbeddings<Embedding<float>>> first = generator.GenerateAsync(["first"], firstOptions);
        Task<GeneratedEmbeddings<Embedding<float>>>? second = null;
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            second = generator.GenerateAsync(["second"], secondOptions);
            firstOptions.Dimensions = 128;
            secondOptions.Dimensions = 128;
            Assert.IsFalse(second.IsCompleted);
            CollectionAssert.AreEqual(new[] { "first" }, calls.ToArray());
        }
        finally
        {
            release.TrySetResult();
            await first.WaitAsync(TestTimeout);
            if (second is not null)
            {
                await second.WaitAsync(TestTimeout);
            }
        }

        Embedding<float> firstResult = (await first)[0];
        Embedding<float> secondResult = (await second!)[0];
        CollectionAssert.AreEqual(new[] { "first", "second" }, calls.ToArray());
        Assert.AreEqual(firstDimensions, firstResult.Vector.Length);
        Assert.AreEqual(secondDimensions, secondResult.Vector.Length);
        Assert.AreEqual(firstDimensions == 64 ? 0.6f : 3f / 13, firstResult.Vector.Span[0], 0.000001f);
        Assert.AreEqual(secondDimensions == 64 ? 0.6f : 3f / 13, secondResult.Vector.Span[0], 0.000001f);
    }

    [TestMethod]
    public async Task OverlappingCalls_SerializeEmbeddingOperationAndPreserveResults()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> calls = new();
        ConcurrentQueue<string> tokenized = new();
        using LLamaEmbeddingGenerator generator = new(async (value, token) =>
        {
            calls.Enqueue(value);
            if (value == "first")
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }

            return [new[] { value == "first" ? 1f : 2f }];
        }, Model, value =>
        {
            tokenized.Enqueue(value);
            return 1;
        }, 512, 512);

        Task<GeneratedEmbeddings<Embedding<float>>> first = generator.GenerateAsync(["first"]);
        Task<GeneratedEmbeddings<Embedding<float>>>? second = null;
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            second = generator.GenerateAsync(["second"]);
            CollectionAssert.AreEqual(new[] { "first" }, calls.ToArray());
            CollectionAssert.AreEqual(new[] { "first" }, tokenized.ToArray());
            Assert.IsFalse(second.IsCompleted, "The second request must wait while the first embedding operation is active.");
        }
        finally
        {
            release.TrySetResult();
            await first.WaitAsync(TestTimeout);
            if (second is not null)
            {
                await second.WaitAsync(TestTimeout);
            }
        }

        GeneratedEmbeddings<Embedding<float>> firstResult = await first;
        GeneratedEmbeddings<Embedding<float>> secondResult = await second!;
        CollectionAssert.AreEqual(new[] { "first", "second" }, calls.ToArray());
        CollectionAssert.AreEqual(new[] { "first", "second" }, tokenized.ToArray());
        Assert.HasCount(1, firstResult);
        Assert.HasCount(1, secondResult);
        Assert.AreEqual(1f, firstResult[0].Vector.Span[0]);
        Assert.AreEqual(2f, secondResult[0].Vector.Span[0]);
    }

    [TestMethod]
    public async Task CancellationWhileWaiting_DoesNotInvokeEmbeddingOperationOrReleaseActivePermit()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> calls = new();
        ConcurrentQueue<string> tokenized = new();
        using LLamaEmbeddingGenerator generator = new(async (value, token) =>
        {
            calls.Enqueue(value);
            if (value == "first")
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }

            return [new[] { value == "first" ? 1f : 3f }];
        }, Model, value =>
        {
            tokenized.Enqueue(value);
            return 1;
        }, 512, 512);
        using CancellationTokenSource cancellation = new();

        Task<GeneratedEmbeddings<Embedding<float>>> first = generator.GenerateAsync(["first"]);
        Task<GeneratedEmbeddings<Embedding<float>>>? third = null;
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            Task<GeneratedEmbeddings<Embedding<float>>> cancelled = generator.GenerateAsync(["cancelled"], cancellationToken: cancellation.Token);
            Assert.IsFalse(cancelled.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.WaitAsync(TestTimeout));

            third = generator.GenerateAsync(["third"]);
            CollectionAssert.AreEqual(new[] { "first" }, calls.ToArray());
            CollectionAssert.AreEqual(new[] { "first" }, tokenized.ToArray());
            Assert.IsFalse(first.IsCompleted, "Cancelling the queued request must not affect the active request.");
            Assert.IsFalse(third.IsCompleted, "Cancelling a waiter must not release the active request's permit.");
        }
        finally
        {
            release.TrySetResult();
            await first.WaitAsync(TestTimeout);
            if (third is not null)
            {
                await third.WaitAsync(TestTimeout);
            }
        }

        GeneratedEmbeddings<Embedding<float>> firstResult = await first;
        GeneratedEmbeddings<Embedding<float>> thirdResult = await third!;
        CollectionAssert.AreEqual(new[] { "first", "third" }, calls.ToArray());
        CollectionAssert.AreEqual(new[] { "first", "third" }, tokenized.ToArray());
        Assert.HasCount(1, firstResult);
        Assert.HasCount(1, thirdResult);
        Assert.AreEqual(1f, firstResult[0].Vector.Span[0]);
        Assert.AreEqual(3f, thirdResult[0].Vector.Span[0]);
    }

    [TestMethod]
    public async Task FailedRequest_ReleasesPermitForSubsequentSuccessfulRequest()
    {
        InvalidOperationException failure = new("Embedding operation failed.");
        ConcurrentQueue<string> calls = new();
        using LLamaEmbeddingGenerator generator = new(async (value, _) =>
        {
            calls.Enqueue(value);
            await Task.Yield();
            if (value == "fail")
            {
                throw failure;
            }

            return [new[] { 2f }];
        }, Model, value => value.Length, 512, 512);

        InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => generator.GenerateAsync(["fail"]).WaitAsync(TestTimeout));
        Assert.AreSame(failure, actual);

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(["success"]).WaitAsync(TestTimeout);
        CollectionAssert.AreEqual(new[] { "fail", "success" }, calls.ToArray());
        Assert.HasCount(1, result);
        Assert.AreEqual(2f, result[0].Vector.Span[0]);
    }

    [TestMethod]
    public async Task CancellationDuringEmbedding_ReleasesPermitForQueuedRequest()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> calls = new();
        ConcurrentQueue<string> tokenized = new();
        using LLamaEmbeddingGenerator generator = new(async (value, token) =>
        {
            calls.Enqueue(value);
            if (value == "cancelled")
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }

            return [new[] { 2f }];
        }, Model, value =>
        {
            tokenized.Enqueue(value);
            return 1;
        }, 512, 512);
        using CancellationTokenSource cancellation = new();
        Task<GeneratedEmbeddings<Embedding<float>>> cancelled = generator.GenerateAsync(
            ["cancelled", "unreached"], cancellationToken: cancellation.Token);
        Task<GeneratedEmbeddings<Embedding<float>>>? queued = null;
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            queued = generator.GenerateAsync(["queued"]);
            Assert.IsFalse(queued.IsCompleted);
            CollectionAssert.AreEqual(new[] { "cancelled" }, tokenized.ToArray());
            CollectionAssert.AreEqual(new[] { "cancelled" }, calls.ToArray());
        }
        finally
        {
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.WaitAsync(TestTimeout));
            if (queued is not null)
            {
                await queued.WaitAsync(TestTimeout);
            }
        }

        GeneratedEmbeddings<Embedding<float>> result = await queued!;
        CollectionAssert.AreEqual(new[] { "cancelled", "queued" }, tokenized.ToArray());
        CollectionAssert.AreEqual(new[] { "cancelled", "queued" }, calls.ToArray());
        Assert.HasCount(1, result);
        Assert.AreEqual(2f, result[0].Vector.Span[0]);
    }

    [TestMethod]
    public async Task CancellationBetweenInputs_StopsBeforeTokenizationAndReleasesPermit()
    {
        using CancellationTokenSource cancellation = new();
        List<string> calls = [];
        List<string> tokenized = [];
        using LLamaEmbeddingGenerator generator = new((value, _) =>
        {
            calls.Add(value);
            if (value == "first")
            {
                cancellation.Cancel();
            }

            return Task.FromResult<IReadOnlyList<float[]>>([new float[1]]);
        }, Model, value =>
        {
            tokenized.Add(value);
            return 1;
        }, 512, 512);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => generator.GenerateAsync(["first", "second"], cancellationToken: cancellation.Token));

        CollectionAssert.AreEqual(new[] { "first" }, tokenized);
        CollectionAssert.AreEqual(new[] { "first" }, calls);
        Assert.HasCount(1, await generator.GenerateAsync(["recovery"]).WaitAsync(TestTimeout));
        CollectionAssert.AreEqual(new[] { "first", "recovery" }, tokenized);
        CollectionAssert.AreEqual(new[] { "first", "recovery" }, calls);
    }
}
