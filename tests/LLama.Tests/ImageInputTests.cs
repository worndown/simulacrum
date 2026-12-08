using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using SkiaSharp;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ImageInputTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MixedAndHistoricalImages_PreserveOrderNamesUsageAndPositions(bool streaming)
    {
        ScriptedMediaBackend media = new();
        ScriptedImageProcessor processor = new() { OnDecode = (data, _) => new ScriptedImage { RgbPixels = new byte[] { data.Span[0], 0, 0 } } };
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            PromptFormatter = ImageTestSupport.Format,
            ContextSize = 102, Tokens = [new ScriptedToken("a"), new ScriptedToken("b")],
            PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media, processor, request, token)
        };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 102, _ => backend);
        ChatMessage assistant = new(ChatRole.Assistant, [new TextContent("typed answer"), ImageTestSupport.Image(2, "historical.png")]) { RawRepresentation = "raw must not hide image" };
        ChatMessage[] messages =
        [
            ImageTestSupport.Message(new TextContent("first"), ImageTestSupport.Image(1, "first.png")), assistant,
            ImageTestSupport.Message(new TextContent("before"), ImageTestSupport.Image(3, "last\nimage.png"), new TextContent("after"))
        ];
        ChatResponse response = await TextAttachmentTests.Respond(client, streaming, messages);
        Assert.AreEqual("ab", response.Text);
        Assert.AreEqual(100L, response.Usage!.InputTokenCount);
        Assert.AreEqual(2L, response.Usage.OutputTokenCount);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual(15, backend.Evaluations.Single().Position);
        CollectionAssert.AreEqual(new[] { (0, 0, false), (1, 10, false), (2, 12, true) }, media.Chunks.Evaluations);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, media.Pixels.Select(p => p[0]).ToArray());
        StringAssert.Contains(media.Prompt!, "first.png");
        StringAssert.Contains(media.Prompt!, "historical.png");
        StringAssert.Contains(media.Prompt!, "last\\nimage.png");
        StringAssert.Contains(media.Prompt!, "typed answer");
        Assert.DoesNotContain("raw must not hide image", media.Prompt!);
        Assert.IsLessThan(media.Prompt.IndexOf("after", StringComparison.Ordinal), media.Prompt.LastIndexOf(media.Marker, StringComparison.Ordinal));
        Assert.IsTrue(media.Chunks.Disposed && backend.Disposed);
    }

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, true, true)]
    public async Task RequiredBos_IsAddedOnlyWhenAbsentWithoutEos(bool streaming, bool required, bool present)
    {
        ScriptedMediaBackend media = new() { ShouldAddBos = required, Chunks = new ScriptedMediaChunks { FirstToken = present ? (LLamaToken)1 : (LLamaToken)2 } };
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend { PromptFormatter = ImageTestSupport.Format, Tokens = [new ScriptedToken("a"), new ScriptedToken("b")], PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media, new ScriptedImageProcessor(), request, token) };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ => backend);
        ChatResponse response = await TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(ImageTestSupport.Image())], new ChatOptions { MaxOutputTokens = 2 });
        bool inserted = required && !present;
        Assert.AreEqual(inserted ? 101L : 100L, response.Usage!.InputTokenCount);
        Assert.AreEqual(inserted ? 1 : 0, media.Chunks.Evaluations[0].Position);
        Assert.HasCount(inserted ? 2 : 1, backend.Evaluations);
        if (inserted)
        {
            CollectionAssert.AreEqual(new[] { 1 }, backend.Evaluations[0].Tokens);
            Assert.IsFalse(backend.Evaluations[0].LogitsLast);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ImageTokenOverflow_FailsBeforeEvaluation(bool streaming)
    {
        ScriptedMediaBackend media = new() { Chunks = new ScriptedMediaChunks { TokenCount = 103, PositionIncrements = [1] } };
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend { PromptFormatter = ImageTestSupport.Format, PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media, new ScriptedImageProcessor(), request, token) };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 102, _ => backend);
        await Assert.ThrowsExactlyAsync<ContextOverflowException>(() => TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(ImageTestSupport.Image())]));
        Assert.HasCount(0, media.Chunks.Evaluations);
        Assert.HasCount(0, backend.Evaluations);
        Assert.AreEqual(0, backend.Samples);
        Assert.IsTrue(media.Chunks.Disposed && backend.Disposed);
    }

    [TestMethod]
    [DataRow(false, "decode")]
    [DataRow(true, "decode")]
    [DataRow(false, "embedding")]
    [DataRow(true, "embedding")]
    [DataRow(false, "tokenize")]
    [DataRow(true, "tokenize")]
    [DataRow(false, "evaluate")]
    [DataRow(true, "evaluate")]
    public async Task Failure_ReleasesPartialResourcesAndAllowsRetry(bool streaming, string stage)
    {
        List<string> lifetime = [];
        void Fail() => throw new InvalidOperationException(stage);
        ScriptedMediaBackend media = new()
        {
            OnEmbedding = stage == "embedding" ? Fail : null,
            OnTokenize = stage == "tokenize" ? Fail : null,
            Chunks = new ScriptedMediaChunks { OnEvaluate = stage == "evaluate" ? _ => Fail() : null, OnDispose = () => lifetime.Add("chunks") }
        };
        ScriptedImageProcessor processor = new() { OnDecode = (_, _) => stage == "decode" ? throw new InvalidDataException("corrupt") : new ScriptedImage { OnDispose = () => lifetime.Add("image") } };
        ScriptedBackend? failure = null;
        failure = new ScriptedBackend { PromptFormatter = ImageTestSupport.Format, PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(failure!, media, processor, request, token), OnDispose = () => lifetime.Add("backend") };
        ScriptedBackend success = new();
        Queue<ScriptedBackend> queue = new([failure, success]);
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ => queue.Dequeue());
        SimulacrumChatException exception = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(ImageTestSupport.Image())]));
        Assert.AreEqual(Provider.LLama, exception.Provider);
        StringAssert.Contains(exception.Message, stage == "evaluate" ? "MTMD" : "image.png");
        Assert.AreEqual("backend", lifetime[^1]);
        if (stage != "decode")
        {
            Assert.AreEqual("image", lifetime[^2]);
        }

        if (stage is "tokenize" or "evaluate")
        {
            CollectionAssert.AreEqual(new[] { "embedding-1" }, media.Lifetime);
        }

        if (stage == "evaluate")
        {
            Assert.AreEqual("chunks", lifetime[0]);
        }

        Assert.AreEqual("Hello", (await TextAttachmentTests.Respond(client, streaming, [new ChatMessage(ChatRole.User, "next")])).Text);
    }

    [TestMethod]
    [DataRow(false, "decode")]
    [DataRow(true, "decode")]
    [DataRow(false, "embedding")]
    [DataRow(true, "embedding")]
    [DataRow(false, "tokenize")]
    [DataRow(true, "tokenize")]
    [DataRow(false, "evaluate")]
    [DataRow(true, "evaluate")]
    public async Task Cancellation_ReleasesResourcesBetweenNativeChunks(bool streaming, string stage)
    {
        using CancellationTokenSource cancellation = new();
        ScriptedImage image = new();
        ScriptedImageProcessor processor = new()
        {
            OnDecode = (_, _) =>
            {
                if (stage == "decode")
                {
                    cancellation.Cancel();
                }

                return image;
            }
        };
        ScriptedMediaBackend media = new()
        {
            OnEmbedding = stage == "embedding" ? cancellation.Cancel : null,
            OnTokenize = stage == "tokenize" ? cancellation.Cancel : null,
            Chunks = new ScriptedMediaChunks { OnEvaluate = stage == "evaluate" ? _ => cancellation.Cancel() : null }
        };
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend { PromptFormatter = ImageTestSupport.Format, PromptFactory = (request, token) => LLamaImagePreparedPrompt.Create(backend!, media, processor, request, token) };
        using LLamaChatClient client = new(ImageTestSupport.Model(), 4096, _ => backend);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            ChatMessage[] messages = [ImageTestSupport.Message(ImageTestSupport.Image())];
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
        Assert.AreEqual(1, image.DisposeCalls);
        Assert.IsTrue(backend.Disposed);
        Assert.HasCount(stage == "evaluate" ? 1 : 0, media.Chunks.Evaluations);
        Assert.AreEqual(0, backend.Samples);
        if (stage is "tokenize" or "evaluate")
        {
            Assert.IsTrue(media.Chunks.Disposed);
        }
    }

    [TestMethod]
    [DataRow(false, "images")]
    [DataRow(true, "images")]
    [DataRow(false, "bytes")]
    [DataRow(true, "bytes")]
    [DataRow(false, "vision")]
    [DataRow(true, "vision")]
    public async Task RequestLimitsAndMissingProjector_FailBeforeBackendCreation(bool streaming, string limit)
    {
        IModelInfo model = limit == "vision" ? LlamaTestSupport.Model() : ImageTestSupport.Model(new LLamaInputOptions { MaxImages = 1, MaxAttachmentBytes = limit == "bytes" ? 1 : 10 });
        using LLamaChatClient client = new(model, 4096, _ => throw new AssertFailedException("Backend must not be created."));
        ChatMessage[] messages = [ImageTestSupport.Message(ImageTestSupport.Image()), new(ChatRole.Assistant, "answer"), ImageTestSupport.Message(ImageTestSupport.Image())];
        if (limit == "vision")
        {
            await Assert.ThrowsExactlyAsync<NotSupportedException>(() => TextAttachmentTests.Respond(client, streaming, messages));
        }
        else
        {
            await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => TextAttachmentTests.Respond(client, streaming, messages));
        }
    }

    [TestMethod]
    [DataRow(SKEncodedImageFormat.Png)]
    [DataRow(SKEncodedImageFormat.Jpeg)]
    [DataRow(SKEncodedImageFormat.Webp)]
    public void SupportedFormats_NormalizeToOwnedRgb(SKEncodedImageFormat format)
    {
        using SKBitmap bitmap = new(16, 16);
        bitmap.Erase(new SKColor(240, 20, 10));
        using SKImage skImage = SKImage.FromBitmap(bitmap);
        using SKData data = skImage.Encode(format, 100);
        ILLamaImage image = new LLamaImageProcessor(256).Decode(data.ToArray(), default);
        Assert.AreEqual(16, image.Width);
        Assert.AreEqual(16, image.Height);
        Assert.AreEqual(16 * 16 * 3, image.RgbPixels.Length);
        Assert.IsGreaterThan((byte)220, image.RgbPixels.Span[0]);
        Assert.IsLessThan((byte)40, image.RgbPixels.Span[1]);
        image.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = image.RgbPixels);
    }

    [TestMethod]
    public void TransparentPixels_AreCompositedOntoWhite()
    {
        using SKBitmap bitmap = new(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(SKColors.Transparent);
        using SKImage source = SKImage.FromBitmap(bitmap);
        using SKData data = source.Encode(SKEncodedImageFormat.Png, 100);
        using ILLamaImage image = new LLamaImageProcessor(1).Decode(data.ToArray(), default);
        CollectionAssert.AreEqual(new byte[] { 255, 255, 255 }, image.RgbPixels.ToArray());
    }

    [TestMethod]
    public void InvalidTruncatedAndOversizedImages_FailClearly()
    {
        LLamaImageProcessor processor = new(1);
        Assert.ThrowsExactly<InvalidDataException>(() => processor.Decode(new byte[] { 1, 2, 3 }, default));
        byte[] fixture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "red-square.png"));
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => processor.Decode(fixture, default)).Message, "MaxImagePixels");
        Assert.ThrowsExactly<InvalidDataException>(() => new LLamaImageProcessor(16_000_000).Decode(fixture.AsMemory(0, fixture.Length / 2), default));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => processor.Decode(fixture, cancellation.Token));
    }
}