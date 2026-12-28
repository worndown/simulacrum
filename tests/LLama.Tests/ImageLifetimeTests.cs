using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ImageLifetimeTests
{
    [TestMethod]
    public async Task EarlyStreamDisposal_ReleasesImagesChunksAndContext()
    {
        ScriptedImage image = new();
        ScriptedMediaBackend media = new();
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            PromptFormatter = ImageTestSupport.Format, Tokens = [new ScriptedToken("first"), new ScriptedToken("second"), new ScriptedToken("third")],
            PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media,
                new ScriptedImageProcessor { OnDecode = (_, _) => image }, request, token)
        };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ => backend);
        IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([ImageTestSupport.Message(ImageTestSupport.Image())]).GetAsyncEnumerator();
        Assert.IsTrue(await stream.MoveNextAsync());
        await stream.DisposeAsync();
        Assert.AreEqual(1, image.DisposeCalls);
        Assert.IsTrue(media.Chunks.Disposed && backend.Disposed);
        CollectionAssert.AreEqual(new[] { "embedding-1" }, media.Lifetime);
    }

    [TestMethod]
    [DataRow(false, "chunks")]
    [DataRow(true, "chunks")]
    [DataRow(false, "image")]
    [DataRow(true, "image")]
    public async Task CleanupFailure_StillReleasesEveryResource(bool streaming, string stage)
    {
        InvalidOperationException failure = new("cleanup");
        ScriptedImage image = new() { OnDispose = stage == "image" ? () => throw failure : null };
        ScriptedMediaBackend media = new() { Chunks = new ScriptedMediaChunks { OnDispose = stage == "chunks" ? () => throw failure : null } };
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            PromptFormatter = ImageTestSupport.Format,
            PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media,
                new ScriptedImageProcessor { OnDecode = (_, _) => image }, request, token)
        };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ => backend);
        InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => TextAttachmentTests.Respond(client, streaming,
            [ImageTestSupport.Message(ImageTestSupport.Image())]));
        Assert.AreSame(failure, exception);
        Assert.IsTrue(media.Chunks.Disposed && backend.Disposed);
        Assert.AreEqual(1, image.DisposeCalls);
        CollectionAssert.AreEqual(new[] { "embedding-1" }, media.Lifetime);
    }

    [TestMethod]
    public void ProjectorDisposalFailure_StillReleasesTextWeights()
    {
        ScriptedProjector weights = new();
        ScriptedProjector projector = new() { OnDispose = () => throw new InvalidOperationException("dispose") };
        Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaModelResources(weights, projector).Dispose());
        Assert.AreEqual(1, projector.DisposeCalls);
        Assert.AreEqual(1, weights.DisposeCalls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QueuedImages_AreSnapshottedAndProjectorAccessIsSerialized(bool streaming)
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
        ScriptedMediaBackend media = new();
        ScriptedBackend? second = null;
        second = new ScriptedBackend
        {
            PromptFormatter = ImageTestSupport.Format,
            PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(second!, media,
                new ScriptedImageProcessor { OnDecode = (data, _) => new ScriptedImage { RgbPixels = new byte[] { data.Span[0], 0, 0 } } }, request, token)
        };
        int created = 0;
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ =>
        {
            if (++created == 1)
            {
                return first;
            }

            Assert.IsTrue(first.Disposed);
            return second;
        });
        Task<ChatResponse> active = client.GetResponseAsync([new ChatMessage(ChatRole.User, "text")]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        byte[] bytes = [42];
        DataContent image = new(bytes, "image/png") { Name = "original.png" };
        ChatMessage message = ImageTestSupport.Message(image);
        Task<ChatResponse> queued = TextAttachmentTests.Respond(client, streaming, [message]);
        try
        {
            Assert.AreEqual(1, created);
            bytes[0] = 99;
            image.Name = "changed.png";
            message.Contents.Clear();
        }
        finally
        {
            release.Set();
        }

        await active;
        Assert.AreEqual("Hello", (await queued).Text);
        Assert.AreEqual((byte)42, media.Pixels.Single()[0]);
        StringAssert.Contains(media.Prompt!, "original.png");
    }

    [TestMethod]
    public async Task ReturnedImageStream_SnapshotsBeforeEnumeration()
    {
        ScriptedMediaBackend media = new();
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            PromptFormatter = ImageTestSupport.Format,
            PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media,
                new ScriptedImageProcessor { OnDecode = (data, _) => new ScriptedImage { RgbPixels = new byte[] { data.Span[0], 0, 0 } } }, request, token)
        };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ => backend);
        byte[] bytes = [42];
        DataContent image = new(bytes, "image/png") { Name = "original.png" };
        ChatMessage message = ImageTestSupport.Message(image);
        IAsyncEnumerable<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([message]);
        bytes[0] = 99;
        image.Name = "changed.png";
        message.Contents.Clear();
        await foreach (ChatResponseUpdate _ in stream)
        {
        }

        Assert.AreEqual((byte)42, media.Pixels.Single()[0]);
        StringAssert.Contains(media.Prompt!, "original.png");
    }

    [TestMethod]
    public void PartialImageFailure_DisposesInReverseAcquisitionOrder()
    {
        List<string> events = [];
        ScriptedMediaBackend media = new();
        int calls = 0;
        ScriptedImageProcessor processor = new()
        {
            OnDecode = (_, _) => ++calls == 2
                ? throw new InvalidDataException("second image")
                : new ScriptedImage
                {
                    OnDispose = () =>
                    {
                        CollectionAssert.AreEqual(new[] { "embedding-1" }, media.Lifetime);
                        events.Add("image-1");
                    }
                }
        };
        ScriptedBackend backend = new() { PromptFormatter = ImageTestSupport.Format };
        LLamaRequest request = LLamaRequest.Create(ImageTestSupport.Model(), [ImageTestSupport.Message(ImageTestSupport.Image(), ImageTestSupport.Image())]);
        Assert.ThrowsExactly<SimulacrumChatException>(() => LLamaImagePreparedPrompt.Create(backend, media, processor, request, default));
        CollectionAssert.AreEqual(new[] { "image-1" }, events);
    }

    [TestMethod]
    [DataRow("missing-bos")]
    [DataRow("dimensions")]
    [DataRow("rgb")]
    [DataRow("template")]
    [DataRow("marker")]
    [DataRow("duplicate")]
    public void InvalidPreparation_FailsAndCleansOwnedImages(string problem)
    {
        ScriptedImage image = new() { Width = problem == "dimensions" ? 10_000_000 : 1, RgbPixels = problem == "rgb" ? new byte[1] : new byte[3] };
        ScriptedMediaBackend media = new() { ShouldAddBos = problem == "missing-bos", Bos = null };
        ScriptedBackend backend = new()
        {
            PromptFormatter = history => problem switch
            {
                "template" => new LLamaPrompt("template dropped image", ""),
                "marker" => new LLamaPrompt(ImageTestSupport.Format(history).Text + media.Marker, ""),
                "duplicate" => new LLamaPrompt(ImageTestSupport.Format(history).Text + ImageTestSupport.Format(history).Text, ""),
                _ => ImageTestSupport.Format(history)
            }
        };
        LLamaRequest request = LLamaRequest.Create(ImageTestSupport.Model(), [ImageTestSupport.Message(ImageTestSupport.Image())]);
        Assert.ThrowsExactly<SimulacrumChatException>(() => LLamaImagePreparedPrompt.Create(backend, media, new ScriptedImageProcessor { OnDecode = (_, _) => image }, request, default));
        Assert.AreEqual(problem is "template" or "marker" or "duplicate" ? 0 : 1, image.DisposeCalls);
    }

    [TestMethod]
    public async Task ClientDisposal_WaitsForMediaEvaluationAndReleasesPairInOrder()
    {
        List<string> events = [];
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        ScriptedMediaBackend media = new()
        {
            Chunks = new ScriptedMediaChunks
            {
                OnEvaluate = _ =>
                {
                    entered.TrySetResult();
                    Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
                },
                OnDispose = () => events.Add("chunks")
            }
        };
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            PromptFormatter = ImageTestSupport.Format,
            PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media,
                new ScriptedImageProcessor { OnDecode = (_, _) => new ScriptedImage { OnDispose = () => events.Add("image") } }, request, token),
            OnDispose = () => events.Add("context")
        };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ => backend,
            new LLamaModelResources(new ScriptedProjector { OnDispose = () => events.Add("weights") },
                new ScriptedProjector { OnDispose = () => events.Add("projector") }));
        Task generation = client.GetResponseAsync([ImageTestSupport.Message(ImageTestSupport.Image())]);
        Thread disposalThread = new(() =>
        {
            try
            {
                client.Dispose();
                disposed.TrySetResult();
            }
            catch (Exception error)
            {
                disposed.TrySetException(error);
            }
        }) { IsBackground = true };
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            disposalThread.Start();

            // Observe Dispose blocked on the active request before releasing evaluation.
            Assert.IsTrue(SpinWait.SpinUntil(() =>
                    disposalThread.ThreadState.HasFlag(ThreadState.WaitSleepJoin) || disposed.Task.IsCompleted,
                TimeSpan.FromSeconds(10)));
            Assert.IsFalse(disposed.Task.IsCompleted, "Dispose returned while media evaluation was blocked.");
            Assert.HasCount(0, events);
        }
        finally
        {
            release.Set();
        }

        await Task.WhenAll(generation, disposed.Task).WaitAsync(TimeSpan.FromSeconds(10));
        CollectionAssert.AreEqual(new[] { "chunks", "image", "context", "projector", "weights" }, events);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Projector_IsVerifiedWithoutMutatingCapabilitySnapshots(bool audio)
    {
        ModelInfo original = LlamaTestSupport.Model();
        ScriptedProjector projector = new() { SupportsAudio = audio };
        ModelInfo effective = LLamaModelCapabilities.VerifyImages(original, projector);
        Assert.IsFalse(LLamaModelCapabilities.GetReport(original).Image.IsSupported);
        LLamaCapabilityReport report = LLamaModelCapabilities.GetReport(effective);
        Assert.IsTrue(report.Image.IsSupported);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Image.Verification);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Audio.Verification);
        Assert.IsFalse(report.Audio.IsSupported || report.Functions.IsSupported);
        Assert.IsTrue(report.Pdf.IsSupported);
        Assert.AreEqual(audio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported, report.Audio.ModelSupport);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Pdf, effective.InputModality);
        Assert.AreEqual(Modalities.Text | Modalities.Pdf, LLamaModelCapabilities.VerifyImages(effective, null).InputModality);
    }

    [TestMethod]
    [DataRow("none")]
    [DataRow("disabled")]
    [DataRow("missing")]
    [DataRow("required")]
    [DataRow("unsupported")]
    [DataRow("load-failure")]
    [DataRow("success")]
    public void ProjectorLoadConfigurationAndFailures_AreActionable(string scenario)
    {
        using GgufTestFiles files = new();
        string path = files.Projector();
        LLamaModelOptions options = new()
        {
            ProjectorPath = scenario is "none" or "required" ? null : scenario == "missing" ? path + ".missing" : path,
            EnableVision = scenario == "disabled" ? false : scenario == "required" ? true : null
        };
        ModelInfo baseModel = LlamaTestSupport.Model();
        ModelInfo model = new ModelInfo(baseModel.Id)
        {
            Publisher = baseModel.Publisher,
            Name = baseModel.Name,
            MaxOutputTokens = baseModel.MaxOutputTokens,
            ContextLength = baseModel.ContextLength!.Value,
            InputModality = baseModel.InputModality,
            OutputModality = baseModel.OutputModality,
            Properties = new Dictionary<string, object> { ["llama.options"] = options },
            Capabilities = new ModelCapabilities { Chat = true, Functions = baseModel.Capabilities.Functions },
            Reasoning = ReasoningCapabilities.None
        };
        ScriptedProjector projector = new() { SupportsVision = scenario != "unsupported" };
        InvalidDataException loadFailure = new("incompatible");
        int loads = 0;

        ILLamaProjector? Load() => LLamaProjector.Load(model, _ =>
        {
            loads++;
            if (scenario == "load-failure")
            {
                throw loadFailure;
            }

            return projector;
        });

        if (scenario is "none" or "disabled")
        {
            Assert.IsNull(Load());
        }
        else if (scenario == "success")
        {
            using ILLamaProjector? loaded = Load();
            Assert.AreSame(projector, loaded);
            Assert.AreEqual(0, projector.DisposeCalls);
        }
        else
        {
            Exception exception = scenario switch
            {
                "required" => Assert.ThrowsExactly<ArgumentException>(() => Load()),
                "missing" => Assert.ThrowsExactly<FileNotFoundException>(() => Load()),
                "unsupported" => Assert.ThrowsExactly<NotSupportedException>(() => Load()),
                _ => Assert.ThrowsExactly<InvalidOperationException>(() => Load())
            };
            if (scenario == "load-failure") Assert.AreSame(loadFailure, exception.InnerException);
            StringAssert.Contains(exception.Message, scenario == "required" ? "projectorPath" : "matching model/projector pair");
        }

        Assert.AreEqual(scenario is "unsupported" or "load-failure" or "success" ? 1 : 0, loads);
        Assert.AreEqual(scenario is "unsupported" or "success" ? 1 : 0, projector.DisposeCalls);
    }
}
