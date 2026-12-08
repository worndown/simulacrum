using LLama.Exceptions;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class PdfLifetimeTests
{
    [TestMethod]
    public async Task ClientDisposal_WaitsForRenderingBeforeReleasingModelPair()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource disposalStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        List<string> events = [];
        ScriptedPdfDocument document = new()
        {
            PageCount = 1,
            OnRender = (_, _) =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
                return new ScriptedImage { OnDispose = () => events.Add("page") };
            },
            OnDispose = () => events.Add("document")
        };
        ScriptedMediaBackend media = new() { Chunks = new ScriptedMediaChunks { OnDispose = () => events.Add("chunks") } };
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document }, media);
        using LLamaChatClient client = new(PdfTestSupport.Model(true), 4096, _ => backend,
            new LLamaModelResources(new ScriptedProjector { OnDispose = () => events.Add("weights") },
                new ScriptedProjector { OnDispose = () => events.Add("projector") }));
        Task generation = client.GetResponseAsync([ImageTestSupport.Message(PdfTestSupport.Pdf())]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task disposal = Task.Run(() =>
        {
            disposalStarted.TrySetResult();
            client.Dispose();
        });
        try
        {
            await disposalStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(disposal.IsCompleted);
            Assert.HasCount(0, events);
        }
        finally
        {
            release.Set();
        }

        await Task.WhenAll(generation, disposal);
        CollectionAssert.AreEqual(new[] { "document", "chunks", "page", "projector", "weights" }, events);
        Assert.IsTrue(backend.Disposed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QueuedPdfs_SnapshotBytesAndPagesBeforeAcquiringGate(bool streaming)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        ScriptedBackend first = new()
        {
            OnDecode = () =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        ScriptedPdfDocument document = new() { PageCount = 3 };
        ScriptedPdfProcessor pdfs = new()
        {
            OnOpen = (data, _) =>
            {
                Assert.AreEqual((byte)42, data.Span[0]);
                return document;
            }
        };
        ScriptedBackend second = PdfTestSupport.Backend(pdfs);
        Queue<ScriptedBackend> queue = new([first, second]);
        using LLamaChatClient client = new(PdfTestSupport.Model(), 4096, _ => queue.Dequeue());
        Task active = client.GetResponseAsync([new ChatMessage(ChatRole.User, "active")]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        byte[] bytes = [42];
        int[] pages = [1, 3];
        DataContent attachment = PdfTestSupport.Pdf(pages, bytes);
        ChatMessage message = ImageTestSupport.Message(attachment);
        Task<ChatResponse> queued = TextAttachmentTests.Respond(client, streaming, [message]);
        try
        {
            Assert.AreEqual(0, pdfs.Calls);
            bytes[0] = 0;
            pages[0] = 2;
            attachment.Name = "changed";
            message.Contents.Clear();
        }
        finally
        {
            release.Set();
        }

        await active;
        await queued;
        CollectionAssert.AreEqual(new[] { 1, 3 }, document.ExtractedPages);
        StringAssert.Contains(second.TokenizedPrompt!, "report.pdf");
        Assert.AreEqual(1, document.DisposeCalls);
    }

    [TestMethod]
    [DataRow(false, "open")]
    [DataRow(true, "open")]
    [DataRow(false, "extract")]
    [DataRow(true, "extract")]
    [DataRow(false, "render")]
    [DataRow(true, "render")]
    [DataRow(false, "embedding")]
    [DataRow(true, "embedding")]
    [DataRow(false, "tokenize")]
    [DataRow(true, "tokenize")]
    [DataRow(false, "evaluate")]
    [DataRow(true, "evaluate")]
    public async Task Failure_ReleasesPdfResourcesAndKeepsClientUsable(bool streaming, string stage)
    {
        List<ScriptedImage> pages = [];
        List<string> lifetime = [];
        void Fail() => throw new InvalidDataException(stage);
        ScriptedPdfDocument document = new()
        {
            OnExtract = (page, _) => page == 2 && stage == "extract" ? throw new InvalidDataException(stage) : $"page {page}",
            OnRender = (page, _) =>
            {
                if (page == 2 && stage == "render")
                {
                    Fail();
                }

                ScriptedImage image = new() { OnDispose = () => lifetime.Add("page") };
                pages.Add(image);
                return image;
            },
            OnDispose = () => lifetime.Add("document")
        };
        ScriptedPdfProcessor processor = new() { OnOpen = (_, _) => stage == "open" ? throw new InvalidDataException(stage) : document };
        ScriptedMediaBackend media = new()
        {
            OnEmbedding = stage == "embedding" ? Fail : null,
            OnTokenize = stage == "tokenize" ? Fail : null,
            Chunks = new ScriptedMediaChunks { OnEvaluate = stage == "evaluate" ? _ => Fail() : null, OnDispose = () => lifetime.Add("chunks") }
        };
        ScriptedBackend backend = PdfTestSupport.Backend(processor, media);
        Queue<ScriptedBackend> queue = new([backend, new ScriptedBackend()]);
        using LLamaChatClient client = new(PdfTestSupport.Model(true), 4096, _ => queue.Dequeue());
        SimulacrumChatException error = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(PdfTestSupport.Pdf())]));
        StringAssert.Contains(error.Message, stage);
        Assert.AreEqual(stage == "open" ? 0 : 1, document.DisposeCalls);
        Assert.IsTrue(pages.All(page => page.DisposeCalls == 1));
        Assert.IsTrue(backend.Disposed);
        Assert.AreEqual(0, backend.Samples);
        if (stage != "evaluate")
        {
            Assert.HasCount(0, backend.Evaluations);
        }

        if (stage is "tokenize" or "evaluate")
        {
            Assert.HasCount(2, media.Lifetime);
        }

        if (stage == "evaluate")
        {
            Assert.IsTrue(media.Chunks.Disposed);
            Assert.IsLessThan(lifetime.IndexOf("page"), lifetime.IndexOf("chunks"));
        }

        Assert.AreEqual("Hello", (await TextAttachmentTests.Respond(client, streaming, [new ChatMessage(ChatRole.User, "next")])).Text);
    }

    [TestMethod]
    [DataRow(false, "open")]
    [DataRow(true, "open")]
    [DataRow(false, "extract")]
    [DataRow(true, "extract")]
    [DataRow(false, "render")]
    [DataRow(true, "render")]
    [DataRow(false, "embedding")]
    [DataRow(true, "embedding")]
    [DataRow(false, "evaluate")]
    [DataRow(true, "evaluate")]
    public async Task CancellationAfterAcquisition_DisposesEveryResource(bool streaming, string stage)
    {
        using CancellationTokenSource cancellation = new();
        List<ScriptedImage> images = [];
        ScriptedPdfDocument document = new()
        {
            OnExtract = (_, _) =>
            {
                if (stage == "extract")
                {
                    cancellation.Cancel();
                }

                return "text";
            },
            OnRender = (_, _) =>
            {
                ScriptedImage image = new();
                images.Add(image);
                if (stage == "render")
                {
                    cancellation.Cancel();
                }

                return image;
            }
        };
        ScriptedMediaBackend media = new()
        {
            OnEmbedding = stage == "embedding" ? cancellation.Cancel : null,
            Chunks = new ScriptedMediaChunks { OnEvaluate = stage == "evaluate" ? _ => cancellation.Cancel() : null }
        };
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor
        {
            OnOpen = (_, _) =>
            {
                if (stage == "open")
                {
                    cancellation.Cancel();
                }

                return document;
            }
        }, media);
        using LLamaChatClient client = new(PdfTestSupport.Model(true), 4096, _ => backend);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            ChatMessage[] messages = [ImageTestSupport.Message(PdfTestSupport.Pdf())];
            if (!streaming)
            {
                await client.GetResponseAsync(messages, cancellationToken: cancellation.Token);
            }
            else
            {
                await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(messages, cancellationToken: cancellation.Token))
                {
                }
            }
        });
        Assert.AreEqual(1, document.DisposeCalls);
        Assert.IsTrue(images.All(image => image.DisposeCalls == 1));
        Assert.IsTrue(backend.Disposed);
        Assert.AreEqual(0, backend.Samples);
        if (stage == "evaluate")
        {
            Assert.IsTrue(media.Chunks.Disposed);
        }
    }

    [TestMethod]
    [DataRow(false, "document")]
    [DataRow(true, "document")]
    [DataRow(false, "page")]
    [DataRow(true, "page")]
    [DataRow(false, "chunks")]
    [DataRow(true, "chunks")]
    public async Task CleanupFailure_StillReleasesOtherPagesAndContext(bool streaming, string stage)
    {
        InvalidOperationException expected = new(stage + " cleanup");
        List<ScriptedImage> pages = [];
        ScriptedPdfDocument document = new()
        {
            OnDispose = stage == "document" ? () => throw expected : null,
            OnRender = (_, _) =>
            {
                ScriptedImage image = new() { OnDispose = stage == "page" ? () => throw expected : null };
                pages.Add(image);
                return image;
            }
        };
        ScriptedMediaBackend media = new() { Chunks = new ScriptedMediaChunks { OnDispose = stage == "chunks" ? () => throw expected : null } };
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document }, media);
        using LLamaChatClient client = new(PdfTestSupport.Model(true), 4096, _ => backend);
        if (stage == "document")
        {
            SimulacrumChatException error = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() =>
                TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(PdfTestSupport.Pdf())]));
            Assert.AreSame(expected, error.InnerException);
            StringAssert.Contains(error.Message, expected.Message);
        }
        else
        {
            InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(PdfTestSupport.Pdf())]));
            Assert.AreSame(expected, actual);
        }

        Assert.AreEqual(1, document.DisposeCalls);
        Assert.HasCount(2, pages);
        Assert.IsTrue(pages.All(image => image.DisposeCalls == 1));
        Assert.IsTrue(backend.Disposed);
        if (stage != "document")
        {
            Assert.IsTrue(media.Chunks.Disposed);
            Assert.HasCount(2, media.Lifetime);
        }
    }

    [TestMethod]
    public async Task EarlyStreamDisposal_ReleasesPagesAfterEmbeddings()
    {
        List<ScriptedImage> pages = [];
        ScriptedPdfDocument document = new()
        {
            OnRender = (_, _) =>
            {
                ScriptedImage image = new();
                pages.Add(image);
                return image;
            }
        };
        ScriptedMediaBackend media = new();
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document }, media);
        using LLamaChatClient client = new(PdfTestSupport.Model(true), 4096, _ => backend);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([ImageTestSupport.Message(PdfTestSupport.Pdf())]).GetAsyncEnumerator();
        Assert.IsTrue(await stream.MoveNextAsync());
        await stream.DisposeAsync();
        Assert.AreEqual(1, document.DisposeCalls);
        Assert.IsTrue(pages.All(page => page.DisposeCalls == 1));
        Assert.IsTrue(media.Chunks.Disposed && backend.Disposed);
        Assert.HasCount(2, media.Lifetime);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PdfTokenOverflow_FailsBeforeNativeEvaluation(bool streaming)
    {
        ScriptedImage page = new();
        ScriptedPdfDocument document = new() { PageCount = 1, OnRender = (_, _) => page };
        ScriptedMediaBackend media = new() { Chunks = new ScriptedMediaChunks { TokenCount = 103 } };
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document }, media, contextSize: 102);
        using LLamaChatClient client = new(PdfTestSupport.Model(true), 102, _ => backend);
        await Assert.ThrowsExactlyAsync<ContextOverflowException>(() => TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(PdfTestSupport.Pdf())]));
        Assert.HasCount(0, media.Chunks.Evaluations);
        Assert.AreEqual(0, backend.Samples);
        Assert.AreEqual(1, page.DisposeCalls);
        Assert.AreEqual(1, document.DisposeCalls);
        Assert.IsTrue(backend.Disposed && media.Chunks.Disposed);
    }
}