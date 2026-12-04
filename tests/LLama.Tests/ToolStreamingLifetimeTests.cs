using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ToolStreamingLifetimeTests
{
    [TestMethod]
    [DataRow("qwen-json", "stream")]
    [DataRow("qwen-xml", "stream")]
    [DataRow("llama3-json", "stream")]
    [DataRow("gpt-oss-harmony", "stream")]
    [DataRow("qwen-json", "cancel")]
    [DataRow("qwen-xml", "cancel")]
    [DataRow("llama3-json", "cancel")]
    [DataRow("gpt-oss-harmony", "cancel")]
    [DataRow("qwen-json", "client")]
    [DataRow("qwen-xml", "client")]
    [DataRow("llama3-json", "client")]
    [DataRow("gpt-oss-harmony", "client")]
    public async Task UnreadNativeText_ReleasesChannelPromptAndGate(string profile, string action)
    {
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource thirdRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedPreparedPrompt prompt = new();
        int disposedModel = 0;
        ScriptedBackend? abandoned = null;
        string first = profile.StartsWith("qwen", StringComparison.Ordinal) ? "<think>reason " :
            profile == "gpt-oss-harmony" ? "<|start|>assistant<|channel|>analysis<|message|>reason " : "answer ";
        abandoned = new ScriptedBackend
        {
            PromptFactory = (_, _) => prompt,
            Tokens = [new ScriptedToken(first), .. Enumerable.Range(0, 1000).Select(_ => new ScriptedToken("word "))],
            OnRead = () =>
            {
                if (abandoned!.Samples == 3)
                {
                    thirdRead.TrySetResult();
                }
            },
            OnDispose = () => Assert.IsTrue(prompt.Disposed)
        };
        ScriptedBackend recovery = GenericFunctionTests.Backend(ToolStreamingTests.Answer(profile));
        Queue<ScriptedBackend> backends = new([abandoned, recovery]);
        using LLamaChatClient client = new(ToolStreamingTests.Model(profile), 4096, _ => backends.Dequeue(), new CallbackDisposable(() =>
        {
            Assert.IsTrue(abandoned.Disposed && prompt.Disposed);
            disposedModel++;
        }));
        IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options(), cancellation.Token).GetAsyncEnumerator();
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync());
            Assert.IsEmpty(stream.Current.Contents.OfType<FunctionCallContent>());
            await thirdRead.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // One update is unread and the next write cannot advance without a consumer.
            Assert.AreEqual(3, abandoned.Samples);
            if (action == "client")
            {
                await Task.Run(client.Dispose).WaitAsync(TimeSpan.FromSeconds(10));
            }
            else if (action == "cancel")
            {
                cancellation.Cancel();
            }

            await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(prompt.Disposed && abandoned.Disposed);
            Assert.IsFalse(abandoned.PerformanceRead);
            if (action == "client")
            {
                Assert.AreEqual(1, disposedModel);
                await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")], Options()));
            }
            else
            {
                await ToolStreamingTests.Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options())).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsTrue(recovery.Disposed);
            }
        }
        finally
        {
            await stream.DisposeAsync();
        }
    }

    [TestMethod]
    [DataRow("generic-json")]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public async Task CancelledPayload_StaysHiddenAndQueuedToolsStaySnapshotted(string profile)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        using CancellationTokenSource cancellation = new();
        ScriptedPreparedPrompt prompt = new()
        {
            OnEvaluate = _ =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        string raw = ToolStreamingTests.Call(profile);
        ScriptedBackend? cancelled = null;
        cancelled = new ScriptedBackend
        {
            PromptFactory = (_, _) => prompt,
            Tokens = [.. raw.Select(c => new ScriptedToken(c.ToString())), new ScriptedToken("", true)],
            OnRead = () =>
            {
                if (cancelled!.Samples == raw.Length / 2)
                {
                    cancellation.Cancel();
                }
            },
            OnDispose = () => Assert.IsTrue(prompt.Disposed)
        };
        ScriptedBackend recovery = GenericFunctionTests.Backend(ToolStreamingTests.Call(profile));
        int created = 0;
        using LLamaChatClient client = new(ToolStreamingTests.Model(profile), 4096, options =>
        {
            if (Interlocked.Increment(ref created) == 1)
            {
                return cancelled;
            }

            Assert.IsTrue(cancelled.Disposed && prompt.Disposed);
            Assert.AreEqual("weather", options!.Tools!.Single().Name);
            return recovery;
        });
        List<ChatResponseUpdate> published = [];
        Task active = CollectCancelled();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        ChatOptions options = Options();
        Task<List<ChatResponseUpdate>> queued = ToolStreamingTests.Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], options));
        try
        {
            using CancellationTokenSource queueCancellation = new();
            Task<List<ChatResponseUpdate>> removed = ToolStreamingTests.Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options(), queueCancellation.Token));
            queueCancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => removed);
            Assert.AreEqual(1, created);
            options.Tools!.Clear();
            options.ToolMode = ChatToolMode.None;
        }
        finally
        {
            release.Set();
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => active);
        Assert.IsEmpty(published);
        ChatResponse result = (await queued.WaitAsync(TimeSpan.FromSeconds(10))).ToChatResponseWithRawRepresentation();
        Assert.AreEqual(ChatFinishReason.ToolCalls, result.FinishReason);
        Assert.HasCount(1, result.Messages.Single().Contents.OfType<FunctionCallContent>().ToList());
        Assert.AreEqual(2, created);
        Assert.IsTrue(recovery.Disposed);

        async Task CollectCancelled()
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options(), cancellation.Token))
            {
                published.Add(update);
            }
        }
    }

    [TestMethod]
    [DataRow("generic-json", "prepare")]
    [DataRow("qwen-json", "prepare")]
    [DataRow("qwen-xml", "prepare")]
    [DataRow("llama3-json", "prepare")]
    [DataRow("gpt-oss-harmony", "prepare")]
    [DataRow("generic-json", "prompt-dispose")]
    [DataRow("qwen-json", "prompt-dispose")]
    [DataRow("qwen-xml", "prompt-dispose")]
    [DataRow("llama3-json", "prompt-dispose")]
    [DataRow("gpt-oss-harmony", "prompt-dispose")]
    [DataRow("generic-json", "backend-dispose")]
    [DataRow("qwen-json", "backend-dispose")]
    [DataRow("qwen-xml", "backend-dispose")]
    [DataRow("llama3-json", "backend-dispose")]
    [DataRow("gpt-oss-harmony", "backend-dispose")]
    public async Task ResourceFailures_WithholdCallsAndRollBackConversation(string profile, string stage)
    {
        InvalidOperationException failure = new("resource failure");
        ScriptedPreparedPrompt prompt = new() { OnDispose = stage == "prompt-dispose" ? () => throw failure : null };
        ScriptedBackend broken = new()
        {
            PromptFactory = (_, _) =>
            {
                if (stage == "prepare")
                {
                    prompt.Dispose();
                    throw failure;
                }

                return prompt;
            },
            Tokens = [new ScriptedToken(ToolStreamingTests.Call(profile)), new ScriptedToken("", true)],
            OnDispose = () =>
            {
                Assert.IsTrue(prompt.Disposed);
                if (stage == "backend-dispose")
                {
                    throw failure;
                }
            }
        };
        ScriptedBackend recovery = GenericFunctionTests.Backend(ToolStreamingTests.Answer(profile));
        Queue<ScriptedBackend> backends = new([broken, recovery]);
        using LLamaChatClient client = new(ToolStreamingTests.Model(profile), 4096, _ => backends.Dequeue());
        Conversation conversation = new(client);
        List<ChatResponseUpdate> updates = [];
        InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
        {
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "q"), Options()))
            {
                updates.Add(update);
            }
        });
        Assert.AreSame(failure, actual);
        Assert.IsTrue(prompt.Disposed && broken.Disposed);
        Assert.IsEmpty(updates);
        Assert.IsEmpty(conversation.Messages);
        await ToolStreamingTests.Collect(conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "q"), Options()));
        Assert.AreEqual("done", conversation.Messages[^1].Text);
        Assert.IsTrue(recovery.Disposed);
    }

    [TestMethod]
    [DataRow("generic-json")]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public async Task DisposalAfterCallPublication_ReleasesTerminalWriter(string profile)
    {
        ScriptedBackend first = GenericFunctionTests.Backend(ToolStreamingTests.Call(profile));
        ScriptedBackend next = GenericFunctionTests.Backend(ToolStreamingTests.Answer(profile));
        Queue<ScriptedBackend> backends = new([first, next]);
        using LLamaChatClient client = new(ToolStreamingTests.Model(profile), 4096, _ => backends.Dequeue());
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options()).GetAsyncEnumerator())
        {
            Assert.IsTrue(await stream.MoveNextAsync());
            Assert.HasCount(1, stream.Current.Contents.OfType<FunctionCallContent>().ToList());
            Assert.IsTrue(first.Disposed);
        }

        await ToolStreamingTests.Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options())).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsTrue(next.Disposed);
    }

    private static ChatOptions Options() => new() { Tools = [GenericFunctionTests.Function()] };
}