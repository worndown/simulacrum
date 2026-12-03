using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class InputProcessingBoundaryTests
{
    [TestMethod]
    [DataRow(false, "image", false)]
    [DataRow(true, "image", false)]
    [DataRow(false, "open", false)]
    [DataRow(true, "open", false)]
    [DataRow(false, "extract", false)]
    [DataRow(true, "extract", false)]
    [DataRow(false, "render", false)]
    [DataRow(true, "render", false)]
    [DataRow(false, "image", true)]
    [DataRow(true, "image", true)]
    [DataRow(false, "open", true)]
    [DataRow(true, "open", true)]
    [DataRow(false, "extract", true)]
    [DataRow(true, "extract", true)]
    [DataRow(false, "render", true)]
    [DataRow(true, "render", true)]
    public async Task MediaErrorsAndCancellation_ReleasePartialResources(
        bool streaming, string stage, bool cancel)
    {
        using CancellationTokenSource cancellation = new();
        InvalidDataException expected = new($"Invalid media at {stage}");

        void Interrupt(CancellationToken token)
        {
            Assert.IsTrue(token.CanBeCanceled);
            if (cancel)
            {
                cancellation.Cancel();
                Assert.IsTrue(token.IsCancellationRequested);
            }
            else
            {
                throw expected;
            }
        }

        List<ScriptedImage> acquiredImages = [];

        ScriptedImage NewImage()
        {
            ScriptedImage image = new();
            acquiredImages.Add(image);
            return image;
        }

        int decoded = 0;
        ScriptedImageProcessor imageProcessor = new()
        {
            OnDecode = (data, token) =>
            {
                Assert.IsTrue(data.Span.SequenceEqual(new byte[] { 1 }));
                if (++decoded == 2 && stage == "image")
                {
                    Interrupt(token);
                }

                return NewImage();
            }
        };
        ScriptedPdfDocument document = new()
        {
            OnExtract = (page, token) =>
            {
                if (page == 2 && stage == "extract")
                {
                    Interrupt(token);
                }

                return $"Page {page}";
            },
            OnRender = (page, token) =>
            {
                if (page == 2 && stage == "render")
                {
                    Interrupt(token);
                }

                return NewImage();
            }
        };
        ScriptedPdfProcessor pdfProcessor = new()
        {
            OnOpen = (data, token) =>
            {
                Assert.IsTrue(data.Span.SequenceEqual(new byte[] { 2 }));
                if (stage == "open")
                {
                    Interrupt(token);
                }

                return document;
            }
        };
        ScriptedMediaInput[] inputs = stage == "image"
            ? [new ScriptedMediaInput(new byte[] { 1 }), new ScriptedMediaInput(new byte[] { 1 })]
            : [new ScriptedMediaInput(new byte[] { 1 }), new ScriptedMediaInput(new byte[] { 2 }, true)];
        ScriptedPreparedPrompt prompt = new();
        ScriptedBackend failure = new()
        {
            PromptFactory = (_, token) =>
            {
                prompt.PrepareMedia(inputs, imageProcessor, pdfProcessor, token);
                return prompt;
            }
        };
        ScriptedBackend success = new();
        Queue<ScriptedBackend> backends = new([failure, success]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        if (cancel)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => LlamaTestSupport.GetResponseAsync(client, streaming, cancellation.Token));
        }
        else
        {
            Assert.AreSame(expected, await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                LlamaTestSupport.GetResponseAsync(client, streaming, cancellation.Token)));
        }

        Assert.IsTrue(prompt.Disposed && failure.Disposed);
        Assert.AreEqual(0, prompt.Evaluations);
        Assert.AreEqual(0, failure.Samples);
        Assert.IsFalse(failure.PerformanceRead);
        Assert.IsNotEmpty(acquiredImages);
        Assert.IsTrue(acquiredImages.All(image => image.DisposeCalls == 1));
        Assert.AreEqual(stage == "image" || (stage == "open" && !cancel) ? 0 : 1, document.DisposeCalls);
        if (stage == "image")
        {
            Assert.AreEqual(0, pdfProcessor.Calls);
        }

        Assert.AreEqual("Hello", (await LlamaTestSupport.GetResponseAsync(client, streaming)).Text);
        Assert.IsTrue(success.Disposed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MediaDisposalFailure_StillReleasesResourcesAndBackend(bool streaming)
    {
        InvalidOperationException expected = new("Image resource disposal failure");
        ScriptedImage image = new() { OnDispose = () => throw expected };
        List<ScriptedImage> pages = [];
        ScriptedPdfDocument document = new()
        {
            OnRender = (_, _) =>
            {
                ScriptedImage page = new();
                pages.Add(page);
                return page;
            }
        };
        ScriptedPreparedPrompt prompt = new();
        ScriptedBackend failure = new()
        {
            PromptFactory = (_, token) =>
            {
                // Acquire the failing image last so cleanup must continue after its error.
                prompt.PrepareMedia([new ScriptedMediaInput(new byte[] { 2 }, true), new ScriptedMediaInput(new byte[] { 1 })],
                    new ScriptedImageProcessor { OnDecode = (_, _) => image },
                    new ScriptedPdfProcessor { OnOpen = (_, _) => document }, token);
                return prompt;
            }
        };
        Queue<ScriptedBackend> backends = new([failure, new ScriptedBackend()]);
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backends.Dequeue());
        Assert.AreSame(expected, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            LlamaTestSupport.GetResponseAsync(client, streaming)));
        Assert.AreEqual(1, image.DisposeCalls);
        Assert.AreEqual(1, document.DisposeCalls);
        Assert.HasCount(2, pages);
        Assert.IsTrue(pages.All(page => page.DisposeCalls == 1));
        Assert.IsTrue(prompt.Disposed && failure.Disposed);
        Assert.AreEqual("Hello", (await LlamaTestSupport.GetResponseAsync(client, streaming)).Text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreCancelledRequest_NeverCallsMediaProcessors(bool streaming)
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        ScriptedImageProcessor images = new();
        ScriptedPdfProcessor pdfs = new();
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            created++;
            return new ScriptedBackend
            {
                PromptFactory = (_, token) =>
                {
                    ScriptedPreparedPrompt prompt = new();
                    prompt.PrepareMedia([new ScriptedMediaInput(new byte[] { 1 }), new ScriptedMediaInput(new byte[] { 2 }, true)], images, pdfs, token);
                    return prompt;
                }
            };
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => LlamaTestSupport.GetResponseAsync(client, streaming, cancellation.Token));
        Assert.AreEqual(0, created);
        Assert.AreEqual(0, images.Calls);
        Assert.AreEqual(0, pdfs.Calls);
    }
}