using LLama.Exceptions;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class StreamingGenerationTests
{
    [TestMethod]
    public async Task Content_ArrivesBeforeGenerationCompletes()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            Tokens = [new ScriptedToken("first"), new ScriptedToken("second"), new ScriptedToken("", true)],
            OnDecode = () =>
            {
                if (backend!.Samples == 1)
                {
                    entered.TrySetResult();
                    Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
                }
            }
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]).GetAsyncEnumerator();
        List<ChatResponseUpdate> updates = [];
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            updates.Add(stream.Current);
            Assert.AreEqual("first", stream.Current.Text);
            Assert.IsNull(stream.Current.FinishReason);
            Assert.IsFalse(backend.PerformanceRead);
        }
        finally
        {
            release.Set();
        }

        while (await stream.MoveNextAsync())
        {
            updates.Add(stream.Current);
        }

        Assert.AreEqual("firstsecond", updates.ToChatResponseWithRawRepresentation().Text);
        Assert.IsTrue(backend.Disposed && backend.PerformanceRead);
        Assert.AreEqual(ChatFinishReason.Stop, updates[^1].FinishReason);
    }

    [TestMethod]
    public async Task PreCancelledEnumeration_DoesNotCreateBackend()
    {
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            created++;
            return new ScriptedBackend();
        });
        IAsyncEnumerable<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => CollectAsync(stream, cancellation.Token));
        Assert.AreEqual(0, created);
    }

    [TestMethod]
    [DataRow("prefill")]
    [DataRow("sample")]
    [DataRow("performance")]
    public async Task Cancellation_ReleasesBackendAndGate(string stage)
    {
        using CancellationTokenSource cancellation = new();
        ScriptedBackend cancelled = new()
        {
            OnDecode = stage == "prefill" ? cancellation.Cancel : null,
            OnSample = stage == "sample" ? cancellation.Cancel : null,
            OnPerformance = stage == "performance" ? cancellation.Cancel : null
        };
        ScriptedBackend success = new();
        Queue<ScriptedBackend> backends = new([cancelled, success]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        List<ChatResponseUpdate> updates = [];
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")], cancellationToken: cancellation.Token))
            {
                updates.Add(update);
            }
        });
        Assert.IsFalse(updates.Any(u => u.FinishReason is not null || u.Contents.Any(c => c is UsageContent)));
        Assert.IsTrue(cancelled.Disposed);
        await CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]));
        Assert.IsTrue(success.Disposed);
    }

    [TestMethod]
    [DataRow("decode")]
    [DataRow("sample")]
    [DataRow("performance")]
    [DataRow("dispose")]
    public async Task BackendFailures_PropagateWithoutSuccessfulCompletion(string stage)
    {
        Action fail = () => throw new InvalidOperationException("Backend failure.");
        ScriptedBackend failure = new()
        {
            OnDecode = stage == "decode" ? fail : null,
            OnSample = stage == "sample" ? fail : null,
            OnPerformance = stage == "performance" ? fail : null,
            OnDispose = stage == "dispose" ? fail : null
        };
        ScriptedBackend success = new();
        Queue<ScriptedBackend> backends = new([failure, success]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        List<ChatResponseUpdate> updates = [];
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]))
            {
                updates.Add(update);
            }
        });
        Assert.IsFalse(updates.Any(u => u.FinishReason is not null || u.Contents.Any(c => c is UsageContent)));
        Assert.IsTrue(failure.Disposed);
        await CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]));
        Assert.IsTrue(success.Disposed);
    }

    [TestMethod]
    [DataRow(104, 4096, -1, 4)]
    [DataRow(4096, 102, -1, 2)]
    [DataRow(100, 4096, -1, 0)]
    [DataRow(4096, 4096, 0, 0)]
    [DataRow(4096, 4096, 3, 3)]
    public async Task ContextAndOutputBudgets_CountEverySample(int nativeCapacity, int requestedCapacity, int maximum, int expectedOutput)
    {
        ScriptedBackend backend = new()
        {
            ContextSize = nativeCapacity,
            Tokens = Enumerable.Range(0, expectedOutput).Select(_ => new ScriptedToken("x")).ToArray()
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), requestedCapacity, _ => backend);
        ChatResponse response = (await CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")],
            new ChatOptions { MaxOutputTokens = maximum < 0 ? null : maximum }))).ToChatResponseWithRawRepresentation();
        Assert.AreEqual(new string('x', expectedOutput), response.Text);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual(100L, response.Usage!.InputTokenCount);
        Assert.AreEqual((long)expectedOutput, response.Usage.OutputTokenCount);
        Assert.AreEqual(100L + expectedOutput, response.Usage.TotalTokenCount);
        Assert.AreEqual(expectedOutput, backend.Samples);
        Assert.IsTrue(backend.Evaluations.All(e => e.Position + e.Tokens.Length <= Math.Min(nativeCapacity, requestedCapacity)));
        Assert.IsTrue(backend.Disposed && backend.PerformanceRead);
    }

    [TestMethod]
    public async Task InvisibleAndTerminalTokens_CountTowardUsage()
    {
        ScriptedBackend backend = new() { Tokens = [new ScriptedToken(""), new ScriptedToken("answer"), new ScriptedToken("must not decode", true)] };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        ChatResponse response = (await CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")], new ChatOptions { MaxOutputTokens = 3 }))).ToChatResponseWithRawRepresentation();
        Assert.AreEqual("answer", response.Text);
        Assert.AreEqual(3L, response.Usage!.OutputTokenCount);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
    }

    [TestMethod]
    [DataRow("answer <E", "ND>discarded", "<END>", "answer ", true)]
    [DataRow("answer STOP then END", "", "STOP", "answer ", true)]
    [DataRow("User: Alice; Assistant: Bob <EN", "", "<END>", "User: Alice; Assistant: Bob <EN", false)]
    public async Task Stops_DoNotLeakAndUnmatchedPrefixesAreFlushed(string first, string second, string stop, string expected, bool stopped)
    {
        ScriptedToken[] tokens = string.IsNullOrEmpty(second) ? [new ScriptedToken(first)] : [new ScriptedToken(first), new ScriptedToken(second)];
        ScriptedBackend backend = new() { Tokens = tokens };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        List<ChatResponseUpdate> updates = await CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")],
            new ChatOptions { MaxOutputTokens = tokens.Length, StopSequences = ["END", stop] }));
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual(expected, string.Concat(updates.Select(u => u.Text)));
        Assert.AreEqual(expected, response.Text);
        Assert.AreEqual(stopped ? ChatFinishReason.Stop : ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual((long)tokens.Length, response.Usage!.OutputTokenCount);
    }

    [TestMethod]
    public async Task OversizedPrompt_DisposesBackendWithoutEvaluation()
    {
        ScriptedBackend backend = new() { PromptLength = 101, ContextSize = 100 };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 100, _ => backend);
        await Assert.ThrowsExactlyAsync<ContextOverflowException>(() => CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")])));
        Assert.IsEmpty(backend.Evaluations);
        Assert.AreEqual(0, backend.Samples);
        Assert.IsTrue(backend.Disposed);
    }

    [TestMethod]
    public async Task StopBuffering_PreservesUnicodeInEachUpdate()
    {
        ScriptedBackend backend = new() { Tokens = [new ScriptedToken("😊"), new ScriptedToken("x"), new ScriptedToken("", true)] };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        List<ChatResponseUpdate> updates = await CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")],
            new ChatOptions { StopSequences = ["ZZ"] }));
        Assert.AreEqual("😊x", updates.ToChatResponseWithRawRepresentation().Text);

        // Strict UTF-8 encoding rejects either half of a split UTF-16 surrogate pair.
        System.Text.UTF8Encoding encoding = new(false, throwOnInvalidBytes: true);
        foreach (TextContent content in updates.SelectMany(u => u.Contents.OfType<TextContent>()))
        {
            encoding.GetBytes(content.Text);
        }
    }

    [TestMethod]
    public async Task Streams_ShareGateAndSnapshotInputs()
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
        ScriptedBackend secondBackend = new() { Tokens = [new ScriptedToken("answer STOPdiscarded")] };
        int created = 0;
        ChatOptions? receivedOptions = null;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, options =>
        {
            if (Interlocked.Increment(ref created) == 1)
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
        Task<List<ChatResponseUpdate>> second = CollectAsync(client.GetStreamingResponseAsync([message], options));
        try
        {
            using CancellationTokenSource cancellation = new();
            Task<List<ChatResponseUpdate>> queued = CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "cancelled")]), cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => queued);
            Assert.AreEqual(1, created);
            message.Contents.Clear();
            message.Contents.Add(new TextContent("modified"));
            options.Instructions = "modified";
            options.StopSequences![0] = "modified";
        }
        finally
        {
            release.Set();
        }

        await first;
        Assert.AreEqual("answer ", (await second).ToChatResponseWithRawRepresentation().Text);
        Assert.AreEqual("original", secondBackend.FormattedHistory!.Messages[^1].Content);
        Assert.AreEqual("original instructions", receivedOptions!.Instructions);
        Assert.AreEqual("STOP", receivedOptions.StopSequences![0]);
        Assert.AreEqual(2, created);
    }

    [TestMethod]
    public async Task EarlyStreamDisposal_StopsWorkerAndReleasesGate()
    {
        ScriptedBackend abandoned = new() { Tokens = Enumerable.Range(0, 1000).Select(_ => new ScriptedToken("x")).ToArray() };
        ScriptedBackend success = new();
        Queue<ScriptedBackend> backends = new([abandoned, success]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]).GetAsyncEnumerator())
        {
            Assert.IsTrue(await stream.MoveNextAsync());
        }

        Assert.IsTrue(abandoned.Disposed);
        Assert.IsLessThan(1000, abandoned.Samples);
        await CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]));
        Assert.IsTrue(success.Disposed);
    }

    [TestMethod]
    public async Task ClientDisposal_CancelsWorkerWithUnreadUpdates()
    {
        ScriptedBackend backend = new() { Tokens = Enumerable.Range(0, 1000).Select(_ => new ScriptedToken("x")).ToArray() };
        int disposedWeights = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend, new CallbackDisposable(() =>
        {
            Assert.IsTrue(backend.Disposed);
            disposedWeights++;
        }));
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]).GetAsyncEnumerator();
        Assert.IsTrue(await stream.MoveNextAsync());
        await Task.Run(client.Dispose).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(1, disposedWeights);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => CollectAsync(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")])));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")]));
    }

    [TestMethod]
    [DataRow("qwen35", "<think>\n", "reason</think>answer", "<think>\nreason</think>answer")]
    [DataRow("phi3", "", "<think>reason</think>answer", "<think>reason</think>answer")]
    [DataRow("phi3", "<|assistant|>\n<think>\n", "reason</think>answer", "<think>\nreason</think>answer")]
    [DataRow("gpt-oss", "<|start|>assistant<|channel|>analysis<|message|>", "reason<|end|><|start|>assistant<|channel|>final<|message|>answer", "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>final<|message|>answer")]
    public async Task ReassembledReasoning_PreservesRawHistory(string architecture, string prefix, string generated, string expectedRaw)
    {
        ScriptedBackend first = new() { AssistantPrefix = prefix, Tokens = [new ScriptedToken(generated), new ScriptedToken("", true)] };
        ScriptedBackend second = new();
        Queue<ScriptedBackend> backends = new([first, second]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(architecture), 4096, _ => backends.Dequeue());
        Conversation conversation = new(client);
        ChatMessage question = new(ChatRole.User, "question");
        List<ChatResponseUpdate> updates = await CollectAsync(conversation.CompleteStreamingAsync(question));
        Assert.IsTrue(updates.All(u => u.Contents.Count > 0));
        Assert.HasCount(1, updates.Where(u => u.RawRepresentation is not null).ToList());
        Assert.AreEqual(expectedRaw, updates[^1].RawRepresentation);
        Assert.AreEqual(expectedRaw, updates[^1].AdditionalProperties![LlamaConverter.RawResponseProperty]);
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual("reason", response.Messages[0].ReasoningText);
        Assert.AreEqual("answer", response.Text);
        Assert.AreEqual(expectedRaw, response.Messages[0].RawRepresentation);
        Assert.AreEqual(expectedRaw, response.Messages[0].AdditionalProperties![LlamaConverter.RawResponseProperty]);
        Assert.AreEqual(expectedRaw, conversation.Messages[1].RawRepresentation);
        await CollectAsync(conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "follow up")));
        Assert.AreEqual(expectedRaw, second.FormattedHistory!.Messages[1].Content);
    }

    private static async Task<List<ChatResponseUpdate>> CollectAsync(IAsyncEnumerable<ChatResponseUpdate> stream, CancellationToken token = default)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in stream.WithCancellation(token))
        {
            updates.Add(update);
        }

        return updates;
    }
}