using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ClientLifetimeTests
{
    [TestMethod]
    public async Task Success_DisposesBackendAfterReadingPerformance()
    {
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")]);
        Assert.IsTrue(backend.PerformanceRead && backend.Disposed);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(2L, response.Usage!.OutputTokenCount);
        Assert.IsNotNull(response.ResponseId);
        Assert.IsNotNull(response.CreatedAt);
    }

    [TestMethod]
    public async Task PreCancelledRequest_NeverCreatesBackend()
    {
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            created++;
            return new ScriptedBackend();
        });
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], cancellationToken: cancellation.Token));
        Assert.AreEqual(0, created);
    }

    [TestMethod]
    public async Task FailureAndCancellation_ReleaseBackendAndGate()
    {
        using CancellationTokenSource cancellation = new();
        ScriptedBackend failure = new() { OnDecode = () => throw new LLamaDecodeError(DecodeResult.DecodeFailed) };
        ScriptedBackend cancelled = new() { OnSample = cancellation.Cancel };
        ScriptedBackend success = new();
        Queue<ScriptedBackend> backends = new([failure, cancelled, success]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        await Assert.ThrowsExactlyAsync<LLamaDecodeError>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")]));
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], cancellationToken: cancellation.Token));
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")]);
        Assert.IsTrue(failure.Disposed && cancelled.Disposed && success.Disposed);
    }

    [TestMethod]
    public async Task QueuedCancellation_DoesNotStartAnotherBackend()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        int created = 0;
        ScriptedBackend backend = new()
        {
            OnDecode = () =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            Interlocked.Increment(ref created);
            return backend;
        });
        Task<ChatResponse> first = client.GetResponseAsync([new ChatMessage(ChatRole.User, "first")]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using CancellationTokenSource cancellation = new();
        try
        {
            Task<ChatResponse> second = client.GetResponseAsync([new ChatMessage(ChatRole.User, "second")], cancellationToken: cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => second);
            Assert.AreEqual(1, created);
        }
        finally
        {
            release.Set();
            await first;
        }
    }

    [TestMethod]
    public async Task Requests_AreSerializedAndInputsAreSnapshotted()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        ScriptedBackend firstBackend = new()
        {
            OnDecode = () =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        ScriptedBackend secondBackend = new();
        int created = 0;
        ChatOptions? receivedOptions = null;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, options =>
        {
            int index = Interlocked.Increment(ref created);
            if (index == 1)
            {
                return firstBackend;
            }

            Assert.IsTrue(firstBackend.Disposed);
            receivedOptions = options;
            return secondBackend;
        });
        Task<ChatResponse> first = client.GetResponseAsync([new ChatMessage(ChatRole.User, "first")]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        ChatMessage message = new(ChatRole.User, "original");
        ChatOptions options = new() { Instructions = "original instructions", StopSequences = ["STOP"] };
        Task<ChatResponse> second = client.GetResponseAsync([message], options);
        try
        {
            Assert.AreEqual(1, created);
            message.Contents.Clear();
            message.Contents.Add(new TextContent("modified"));
            options.Instructions = "modified instructions";
            options.StopSequences![0] = "modified stop";
        }
        finally
        {
            release.Set();
        }

        await Task.WhenAll(first, second);
        Assert.AreEqual("original", secondBackend.FormattedHistory!.Messages[^1].Content);
        Assert.AreEqual("original instructions", receivedOptions!.Instructions);
        Assert.AreEqual("STOP", receivedOptions.StopSequences![0]);
    }

    [TestMethod]
    public async Task Disposal_WaitsForResourcesAndIsIdempotent()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource disposalStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        int disposedWeights = 0;
        ScriptedBackend backend = new()
        {
            OnDecode = () =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend, new CallbackDisposable(() =>
        {
            Assert.IsTrue(backend.Disposed, "Model weights were disposed before the request backend.");
            Interlocked.Increment(ref disposedWeights);
        }));
        Task<ChatResponse> response = client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task disposal = Task.Run(() =>
        {
            disposalStarted.SetResult();
            client.Dispose();
        });
        try
        {
            await disposalStarted.Task;
            Assert.AreEqual(0, disposedWeights);
        }
        finally
        {
            release.Set();
        }

        await Task.WhenAll(response, disposal);
        client.Dispose();
        Assert.AreEqual(1, disposedWeights);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")]));
    }
}