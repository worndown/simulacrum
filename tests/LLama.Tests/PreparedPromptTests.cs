using LLama.Exceptions;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class PreparedPromptTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UsageContextBudgetAndPositions_AreIndependent(bool streaming)
    {
        List<string> lifetime = [];
        List<ScriptedImage> images = [];

        ScriptedImage NewImage(string name)
        {
            ScriptedImage image = new() { OnDispose = () => lifetime.Add(name) };
            images.Add(image);
            return image;
        }

        ScriptedImageProcessor imageProcessor = new() { OnDecode = (_, _) => NewImage("image") };
        ScriptedPdfDocument document = new()
        {
            OnRender = (page, _) => NewImage($"page-{page}"),
            OnDispose = () => lifetime.Add("document")
        };
        ScriptedPdfProcessor pdfProcessor = new() { OnOpen = (_, _) => document };
        ScriptedPreparedPrompt prompt = new()
        {
            InputTokenCount = 70, ContextTokenCount = 100, NextPosition = 5,
            OnEvaluate = _ => lifetime.Add("evaluate"),
            OnDispose = () => lifetime.Add("prompt")
        };
        ScriptedBackend backend = new()
        {
            ContextSize = 102, Tokens = [new ScriptedToken("a"), new ScriptedToken("b")],
            PromptFactory = (_, token) =>
            {
                prompt.PrepareMedia([new ScriptedMediaInput(new byte[] { 1 }), new ScriptedMediaInput(new byte[] { 2 }), new ScriptedMediaInput(new byte[] { 3 }, true)],
                    imageProcessor, pdfProcessor, token);
                return prompt;
            },
            OnPerformance = () =>
            {
                Assert.IsFalse(prompt.Disposed);
                lifetime.Add("performance");
            },
            OnDispose = () =>
            {
                Assert.IsTrue(prompt.Disposed);
                lifetime.Add("backend");
            }
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 102, _ => backend);
        ChatResponse response = await LlamaTestSupport.GetResponseAsync(client, streaming);
        Assert.AreEqual("ab", response.Text);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual(70L, response.Usage!.InputTokenCount);
        Assert.AreEqual(2L, response.Usage.OutputTokenCount);
        Assert.AreEqual(72L, response.Usage.TotalTokenCount);
        Assert.AreEqual(4, prompt.ImageCount);
        Assert.AreEqual(2, prompt.PdfPageCount);
        Assert.AreEqual(1, prompt.Evaluations);
        Assert.HasCount(1, backend.Evaluations);
        Assert.AreEqual(5, backend.Evaluations[0].Position);
        Assert.IsTrue(backend.Evaluations[0].LogitsLast);
        CollectionAssert.AreEqual(new[] { 1, 2 }, document.ExtractedPages);
        CollectionAssert.AreEqual(new[] { (1, 144, 2048), (2, 144, 2048) }, document.RenderedPages);
        CollectionAssert.AreEqual(new[] { "Page 1", "Page 2" }, prompt.ExtractedText);
        CollectionAssert.AreEqual(new[] { "evaluate", "performance", "page-2", "page-1", "document", "image", "image", "prompt", "backend" }, lifetime);
        Assert.IsTrue(images.All(image => image.DisposeCalls == 1));
        Assert.AreEqual(1, document.DisposeCalls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MediaContextOverflow_DisposesPromptBeforeEvaluation(bool streaming)
    {
        ScriptedPreparedPrompt prompt = new() { InputTokenCount = 1, ContextTokenCount = 103, NextPosition = 0 };
        ScriptedBackend backend = new() { PromptFactory = (_, _) => prompt };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 102, _ => backend);
        await Assert.ThrowsExactlyAsync<ContextOverflowException>(() => LlamaTestSupport.GetResponseAsync(client, streaming));
        Assert.AreEqual(0, prompt.Evaluations);
        Assert.AreEqual(0, backend.Samples);
        Assert.IsFalse(backend.TimingsReset || backend.PerformanceRead);
        Assert.IsTrue(prompt.Disposed && backend.Disposed);
    }

    [TestMethod]
    [DataRow(false, "prepare")]
    [DataRow(true, "prepare")]
    [DataRow(false, "format")]
    [DataRow(true, "format")]
    [DataRow(false, "tokenize")]
    [DataRow(true, "tokenize")]
    [DataRow(false, "evaluate")]
    [DataRow(true, "evaluate")]
    [DataRow(false, "read")]
    [DataRow(true, "read")]
    [DataRow(false, "reset")]
    [DataRow(true, "reset")]
    [DataRow(false, "prompt-dispose")]
    [DataRow(true, "prompt-dispose")]
    public async Task PreparationAndResourceFailures_ReleaseBackendAndGate(bool streaming, string stage)
    {
        InvalidOperationException expected = new($"Failure at {stage}");
        Action fail = () => throw expected;
        ScriptedPreparedPrompt prompt = new()
        {
            OnEvaluate = stage == "evaluate" ? _ => fail() : null,
            OnDispose = stage == "prompt-dispose" ? fail : null
        };
        bool customPrompt = stage is "evaluate" or "read" or "reset" or "prompt-dispose";
        ScriptedBackend failure = new()
        {
            OnPrepare = stage == "prepare" ? fail : null,
            OnFormat = stage == "format" ? fail : null,
            OnTokenize = stage == "tokenize" ? fail : null,
            OnRead = stage == "read" ? fail : null,
            OnResetTimings = stage == "reset" ? fail : null,
            PromptFactory = customPrompt ? (_, _) => prompt : null
        };
        ScriptedBackend success = new();
        Queue<ScriptedBackend> backends = new([failure, success]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        List<ChatResponseUpdate> updates = [];
        InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
        {
            if (streaming)
            {
                await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]))
                {
                    updates.Add(update);
                }
            }
            else
            {
                await LlamaTestSupport.GetResponseAsync(client, false);
            }
        });
        Assert.AreSame(expected, actual);
        Assert.IsFalse(updates.Any(update => update.FinishReason is not null || update.Contents.OfType<UsageContent>().Any()));
        Assert.IsTrue(failure.Disposed);
        Assert.AreEqual(customPrompt, prompt.Disposed);
        Assert.AreEqual("Hello", (await LlamaTestSupport.GetResponseAsync(client, streaming)).Text);
        Assert.IsTrue(success.Disposed);
    }

    [TestMethod]
    [DataRow(false, "format")]
    [DataRow(true, "format")]
    [DataRow(false, "tokenize")]
    [DataRow(true, "tokenize")]
    [DataRow(false, "prepared")]
    [DataRow(true, "prepared")]
    [DataRow(false, "evaluate")]
    [DataRow(true, "evaluate")]
    public async Task PreparationCancellation_NeverPublishesSuccess(bool streaming, string stage)
    {
        using CancellationTokenSource cancellation = new();
        ScriptedPreparedPrompt prompt = new() { OnEvaluate = stage == "evaluate" ? _ => cancellation.Cancel() : null };
        bool customPrompt = stage is "prepared" or "evaluate";
        ScriptedBackend backend = new()
        {
            OnFormat = stage == "format" ? cancellation.Cancel : null,
            OnTokenize = stage == "tokenize" ? cancellation.Cancel : null,
            PromptFactory = customPrompt
                ? (_, _) =>
                {
                    if (stage == "prepared")
                    {
                        cancellation.Cancel();
                    }

                    return prompt;
                }
                : null
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await Assert.ThrowsAsync<OperationCanceledException>(() => LlamaTestSupport.GetResponseAsync(client, streaming, cancellation.Token));
        Assert.AreEqual(0, backend.Samples);
        Assert.IsFalse(backend.PerformanceRead);
        Assert.IsTrue(backend.Disposed);
        Assert.AreEqual(customPrompt, prompt.Disposed);
        Assert.AreEqual(stage == "evaluate" ? 1 : 0, prompt.Evaluations);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Cancellation_WaitsForPromptEvaluationBeforeDisposal(bool streaming)
    {
        using CancellationTokenSource cancellation = new();
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedPreparedPrompt prompt = new()
        {
            OnEvaluate = _ =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        ScriptedBackend first = new() { PromptFactory = (_, _) => prompt };
        ScriptedBackend second = new();
        Queue<ScriptedBackend> backends = new([first, second]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        Task<ChatResponse> response = LlamaTestSupport.GetResponseAsync(client, streaming, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            Assert.IsFalse(prompt.Disposed || first.Disposed);
        }
        finally
        {
            release.Set();
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => response);
        Assert.IsTrue(prompt.Disposed && first.Disposed);
        Assert.AreEqual("Hello", (await LlamaTestSupport.GetResponseAsync(client, streaming)).Text);
    }

    [TestMethod]
    public void Backend_ScriptsToolProtocolWithoutExecutingIt()
    {
        const string envelope = "{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"get_weather\",\"arguments\":{\"city\":\"Seattle\"}}]}";
        ScriptedPreparedPrompt prompt = new();
        using ScriptedBackend backend = new()
        {
            PromptFactory = (_, _) => prompt,
            Tokens = [new ScriptedToken(envelope[..30]), new ScriptedToken(envelope[30..]), new ScriptedToken("", true)]
        };
        List<string> deltas = [];
        LlamaGenerationResult result = LlamaGeneration.Run(backend, LlamaTestSupport.Request(), 4096, null, [], default,
            (text, _) => deltas.Add(text));
        Assert.AreEqual(envelope, result.RawText);
        Assert.AreEqual(envelope, string.Concat(deltas));
        Assert.AreEqual(ChatFinishReason.Stop, result.FinishReason);
        Assert.AreEqual(3, result.OutputTokens);
        Assert.IsTrue(prompt.Disposed);
    }
}