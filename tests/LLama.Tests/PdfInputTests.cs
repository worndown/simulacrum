using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class PdfInputTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task ExtractedNuls_DoNotTruncatePdfTextOrImages(bool streaming, bool vision)
    {
        ScriptedPdfDocument document = new()
        {
            PageCount = 3,
            OnExtract = (page, _) => $"Page {page}: \0cumula\0ve ﬁancée 東京 😀\0\0after",
            OnRender = (page, _) => new ScriptedImage { RgbPixels = new byte[] { (byte)page, 0, 0 } }
        };
        ScriptedMediaBackend media = new();
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            // Native chat formatting reads each message as a null-terminated string.
            PromptFormatter = history => new LLamaPrompt(string.Join("\n", history.Messages.Select(message => message.Content.Split('\0')[0])), "assistant"),
            PromptFactory = (request, token) => LLamaPdfPreparedPrompt.Create(request,
                new ScriptedPdfProcessor { OnOpen = (_, _) => document },
                (expanded, cancellation) => expanded.HasImages
                    ? LLamaImagePreparedPrompt.Create(backend!, media, new ScriptedImageProcessor(), expanded, cancellation)
                    : LLamaTextPreparedPrompt.Create(backend!, expanded, cancellation), token)
        };
        using LLamaChatClient client = new(PdfTestSupport.Model(vision), 4096, _ => backend);
        ChatMessage[] history =
        [
            ImageTestSupport.Message(new TextContent("before PDF"), PdfTestSupport.Pdf(new[] { 1, 3 }), new TextContent("after PDF")),
            new(ChatRole.Assistant, "reply"), new(ChatRole.User, "question")
        ];

        ChatResponse response = await TextAttachmentTests.Respond(client, streaming, history);

        string prompt = vision ? media.Prompt! : backend.TokenizedPrompt!;
        Assert.AreEqual("Hello", response.Text);
        Assert.DoesNotContain("\0", prompt);
        foreach (int page in new[] { 1, 3 })
        {
            StringAssert.Contains(prompt, $"Page {page}: \uFFFDcumula\uFFFDve ﬁancée 東京 😀\uFFFD\uFFFDafter");
        }

        StringAssert.Contains(prompt, "before PDF");
        StringAssert.Contains(prompt, "after PDF");
        StringAssert.Contains(prompt, "question");
        Assert.DoesNotContain("[PDF page 2]", prompt);
        CollectionAssert.AreEqual(new[] { 1, 3 }, document.ExtractedPages);
        if (vision)
        {
            Assert.HasCount(3, prompt.Split(media.Marker, StringSplitOptions.None));
            int firstImage = prompt.IndexOf(media.Marker, StringComparison.Ordinal);
            int lastImage = prompt.LastIndexOf(media.Marker, StringComparison.Ordinal);
            Assert.IsTrue(prompt.IndexOf("[PDF page 1]", StringComparison.Ordinal) < firstImage &&
                          firstImage < prompt.IndexOf("[End PDF page 1]", StringComparison.Ordinal));
            Assert.IsTrue(prompt.IndexOf("[PDF page 3]", StringComparison.Ordinal) < lastImage &&
                          lastImage < prompt.IndexOf("[End PDF page 3]", StringComparison.Ordinal));
            CollectionAssert.AreEqual(new byte[] { 1, 3 }, media.Pixels.Select(pixels => pixels[0]).ToArray());
        }
        else
        {
            Assert.HasCount(0, document.RenderedPages);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task SelectedPages_PreservePositionUsageAndDecoding(bool streaming, bool vision)
    {
        ScriptedPdfDocument document = new() { PageCount = 4, OnRender = (page, _) => new ScriptedImage { RgbPixels = new byte[] { (byte)page, 0, 0 } } };
        ScriptedMediaBackend media = new();
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document }, media);
        using LLamaChatClient client = new(PdfTestSupport.Model(vision), 4096, _ => backend);
        ChatMessage[] messages =
        [
            new(ChatRole.System, "system"), new(ChatRole.Assistant,
                [new TextContent("before"), PdfTestSupport.Pdf(new[] { 1, 3 }, name: "file\nname.pdf"), new TextContent("after")]) { RawRepresentation = "raw cannot hide PDF" },
            new(ChatRole.User, "question")
        ];
        ChatResponse response = await TextAttachmentTests.Respond(client, streaming, messages, new ChatOptions { Instructions = "instructions" });
        string actual = backend.FormattedHistory!.Messages[1].Content;
        string page1 = "\n[PDF page 1]\nPage 1\n";
        string page3 = "\n[PDF page 3]\nPage 3\n";
        StringAssert.Contains(actual, "[Attachment: \"file\\nname.pdf\" (application/pdf)]");
        Assert.DoesNotContain("raw cannot hide PDF", actual);
        Assert.DoesNotContain("[PDF page 2]", actual);
        Assert.IsLessThan(actual.IndexOf(page1, StringComparison.Ordinal), actual.IndexOf("before", StringComparison.Ordinal));
        Assert.IsLessThan(actual.IndexOf(page3, StringComparison.Ordinal), actual.IndexOf(page1, StringComparison.Ordinal));
        Assert.IsLessThan(actual.IndexOf("after", StringComparison.Ordinal), actual.IndexOf(page3, StringComparison.Ordinal));
        CollectionAssert.AreEqual(new[] { 1, 3 }, document.ExtractedPages);
        Assert.AreEqual(1, document.DisposeCalls);
        Assert.AreEqual("Hello", response.Text);
        Assert.AreEqual(100L, response.Usage!.InputTokenCount);
        Assert.AreEqual(2L, response.Usage.OutputTokenCount); // Includes the sampled EOG token, matching existing generation semantics.
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        if (vision)
        {
            CollectionAssert.AreEqual(new[] { (1, 144, 2048), (3, 144, 2048) }, document.RenderedPages);
            CollectionAssert.AreEqual(new byte[] { 1, 3 }, media.Pixels.Select(p => p[0]).ToArray());
            Assert.AreEqual(15, backend.Evaluations.Single().Position);
        }
        else
        {
            Assert.HasCount(0, document.RenderedPages);
            string expected = "before\n\n[Attachment: \"file\\nname.pdf\" (application/pdf)]\n" + page1 + "[End PDF page 1]\n" + page3 + "[End PDF page 3]\n[End attachment: \"file\\nname.pdf\"]\n\nafter";
            Assert.AreEqual(expected, actual);
            ScriptedBackend equivalent = new() { PromptFormatter = ImageTestSupport.Format };
            using LLamaChatClient textClient = new(PdfTestSupport.Model(), 4096, _ => equivalent);
            ChatResponse textResponse = await TextAttachmentTests.Respond(textClient, streaming,
                [new ChatMessage(ChatRole.System, "system"), new ChatMessage(ChatRole.Assistant, expected), new ChatMessage(ChatRole.User, "question")], new ChatOptions { Instructions = "instructions" });
            Assert.AreEqual(equivalent.TokenizedPrompt, backend.TokenizedPrompt);
            Assert.AreEqual(textResponse.Text, response.Text);
            Assert.AreEqual(textResponse.Usage!.InputTokenCount, response.Usage.InputTokenCount);
            Assert.AreEqual(textResponse.Usage!.OutputTokenCount, response.Usage.OutputTokenCount);
            CollectionAssert.AreEqual(equivalent.Evaluations.Select(e => e.Position).ToArray(), backend.Evaluations.Select(e => e.Position).ToArray());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DefaultSelection_IncludesAllPagesAndCombinesImages(bool streaming)
    {
        ScriptedPdfDocument document = new() { PageCount = 2 };
        ScriptedMediaBackend media = new();
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document }, media,
            new ScriptedImageProcessor { OnDecode = (data, _) => new ScriptedImage { RgbPixels = new byte[] { data.Span[0], 0, 0 } } });
        using LLamaChatClient client = new(PdfTestSupport.Model(true), 4096, _ => backend);
        ChatMessage[] history =
        [
            ImageTestSupport.Message(ImageTestSupport.Image(10, "first.png")), new(ChatRole.Assistant, "reply"),
            ImageTestSupport.Message(new TextContent("before PDF"), PdfTestSupport.Pdf(), new TextContent("after PDF"), ImageTestSupport.Image(20, "last.png"))
        ];
        await TextAttachmentTests.Respond(client, streaming, history);
        CollectionAssert.AreEqual(new[] { 1, 2 }, document.ExtractedPages);
        Assert.HasCount(2, document.RenderedPages);
        CollectionAssert.AreEqual(new byte[] { 10, 255, 255, 20 }, media.Pixels.Select(p => p[0]).ToArray());
        Assert.HasCount(4, media.Lifetime);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TextOnly_AcceptsSearchablePagesAndRejectsPagesWithoutText(bool streaming)
    {
        ScriptedBackend success = PdfTestSupport.Backend(new LLamaPdfProcessor(16_000_000));
        ScriptedBackend failure = PdfTestSupport.Backend(new LLamaPdfProcessor(16_000_000));
        Queue<ScriptedBackend> queue = new([success, failure]);
        using LLamaChatClient client = new(PdfTestSupport.Model(), 4096, _ => queue.Dequeue());
        await TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(PdfTestSupport.Pdf(new[] { 1 }, PdfTestSupport.Fixture()))]);
        StringAssert.Contains(success.TokenizedPrompt!, "Seattle");
        SimulacrumChatException exception = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => TextAttachmentTests.Respond(client, streaming,
            [ImageTestSupport.Message(PdfTestSupport.Pdf(new[] { 1, 2, 4, 5 }, PdfTestSupport.Fixture()))]));
        StringAssert.Contains(exception.Message, "2, 4, 5");
        StringAssert.Contains(exception.Message, "require vision");
        Assert.HasCount(0, failure.Evaluations);
        Assert.AreEqual(0, failure.Samples);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExplicitTextOnly_SkipsRenderingOnVisionClient(bool streaming)
    {
        ScriptedPdfDocument document = new() { OnRender = (_, _) => throw new AssertFailedException("TextOnly must not render.") };
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document });
        using LLamaChatClient client = new(PdfTestSupport.Model(true, new LLamaInputOptions { PdfMode = PdfMode.TextOnly }), 4096, _ => backend);
        await TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(PdfTestSupport.Pdf())]);
        Assert.HasCount(0, document.RenderedPages);
        Assert.IsNotNull(backend.TokenizedPrompt);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExplicitImageMode_RequiresVerifiedVisionBeforeBackendCreation(bool streaming)
    {
        using LLamaChatClient client = new(PdfTestSupport.Model(false, new LLamaInputOptions { PdfMode = PdfMode.TextAndImages }), 4096,
            _ => throw new AssertFailedException("Invalid PDF mode must fail before backend creation."));
        NotSupportedException exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => TextAttachmentTests.Respond(client, streaming, [ImageTestSupport.Message(PdfTestSupport.Pdf())]));
        StringAssert.Contains(exception.Message, "verified vision projector");
        Assert.IsFalse(((LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!).Pdf.IsSupported);
    }

    [TestMethod]
    [DataRow("empty")]
    [DataRow("zero")]
    [DataRow("negative")]
    [DataRow("duplicate")]
    [DataRow("unordered")]
    [DataRow("string")]
    [DataRow("too many")]
    [DataRow("json fraction")]
    [DataRow("json string")]
    public void InvalidPageSelections_FailDuringSnapshot(string kind)
    {
        object pages = kind switch
        {
            "empty" => Array.Empty<int>(), "zero" => new[] { 0 }, "negative" => new[] { -1 }, "duplicate" => new[] { 1, 1 },
            "unordered" => new[] { 2, 1 }, "string" => "1,2", "too many" => new[] { 1, 2, 3 },
            _ => JsonDocument.Parse(kind == "json string" ? "[\"1\"]" : "[1.5]").RootElement.Clone()
        };
        Assert.ThrowsExactly<ArgumentException>(() => LLamaRequest.Create(PdfTestSupport.Model(false, new LLamaInputOptions { MaxPdfPages = 2 }), [ImageTestSupport.Message(PdfTestSupport.Pdf(pages))]));
    }

    [TestMethod]
    public void PdfBytesNamesAndPageSelection_AreSnapshottedOnce()
    {
        byte[] bytes = [42];
        int[] pages = [1, 3];
        int enumerations = 0;

        IEnumerable<int> Selection()
        {
            if (++enumerations > 1)
            {
                throw new AssertFailedException("Selection enumerated twice.");
            }

            foreach (int page in pages)
            {
                yield return page;
            }
        }

        DataContent pdf = PdfTestSupport.Pdf(Selection(), bytes);
        LLamaRequest request = LLamaRequest.Create(PdfTestSupport.Model(), [ImageTestSupport.Message(pdf)]);
        bytes[0] = 0;
        pages[0] = 2;
        pdf.Name = "changed";
        pdf.AdditionalProperties!["llama.pdf.pages"] = new[] { 4 };
        LLamaPdfPart snapshot = (LLamaPdfPart)request.Messages[0].Parts[0];
        Assert.AreEqual((byte)42, snapshot.Data.Span[0]);
        Assert.AreEqual("report.pdf", snapshot.Name);
        CollectionAssert.AreEqual(new[] { 1, 3 }, snapshot.Pages!.ToArray());
        Assert.AreEqual(1, enumerations);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<int>)snapshot.Pages!)[0] = 2);
        JsonElement json = JsonDocument.Parse("[1,3]").RootElement.Clone();
        LLamaPdfPart fromJson = (LLamaPdfPart)LLamaRequest.Create(PdfTestSupport.Model(), [ImageTestSupport.Message(PdfTestSupport.Pdf(json))]).Messages[0].Parts[0];
        CollectionAssert.AreEqual(snapshot.Pages!.ToArray(), fromJson.Pages!.ToArray());
    }

    [TestMethod]
    [DataRow(false, "pages")]
    [DataRow(true, "pages")]
    [DataRow(false, "cumulative pages")]
    [DataRow(true, "cumulative pages")]
    [DataRow(false, "images")]
    [DataRow(true, "images")]
    [DataRow(false, "range")]
    [DataRow(true, "range")]
    public async Task LimitsAndPageRange_FailBeforeInference(bool streaming, string kind)
    {
        ScriptedPdfDocument document = new() { PageCount = 2 };
        ScriptedBackend backend = PdfTestSupport.Backend(new ScriptedPdfProcessor { OnOpen = (_, _) => document }, new ScriptedMediaBackend());
        LLamaInputOptions input = new() { MaxPdfPages = kind == "pages" ? 1 : 2, MaxImages = kind == "images" ? 2 : 32 };
        using LLamaChatClient client = new(PdfTestSupport.Model(true, input), 4096, _ => backend);
        ChatMessage[] messages = kind switch
        {
            "cumulative pages" => [ImageTestSupport.Message(PdfTestSupport.Pdf()), new ChatMessage(ChatRole.Assistant, "reply"), ImageTestSupport.Message(PdfTestSupport.Pdf(new[] { 1 }))],
            "images" => [ImageTestSupport.Message(ImageTestSupport.Image(), PdfTestSupport.Pdf())],
            "range" => [ImageTestSupport.Message(PdfTestSupport.Pdf(new[] { 3 }))],
            _ => [ImageTestSupport.Message(PdfTestSupport.Pdf())]
        };
        SimulacrumChatException exception = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => TextAttachmentTests.Respond(client, streaming, messages));
        StringAssert.Contains(exception.Message, kind switch { "images" => "MaxImages", "range" => "does not exist", _ => "MaxPdfPages" });
        Assert.HasCount(0, backend.Evaluations);
        Assert.AreEqual(0, backend.Samples);
        if (kind != "cumulative pages")
        {
            Assert.HasCount(0, document.RenderedPages);
        }
    }

    [TestMethod]
    public void PdfAndOtherAttachments_ShareTotalByteLimit()
    {
        SimulacrumChatException exception = Assert.ThrowsExactly<SimulacrumChatException>(() => LLamaRequest.Create(
            PdfTestSupport.Model(true, new LLamaInputOptions { MaxAttachmentBytes = 1 }), [ImageTestSupport.Message(ImageTestSupport.Image(), PdfTestSupport.Pdf())]));
        StringAssert.Contains(exception.Message, "MaxAttachmentBytes");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CapabilityEvidence_DistinguishesTextOnlyFromTextAndImages(bool vision)
    {
        ModelInfo model = PdfTestSupport.Model(vision);
        LLamaCapabilityReport report = LLamaModelCapabilities.GetReport(model);
        Assert.IsTrue(report.Pdf.IsSupported);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Pdf.Verification);
        Assert.AreEqual(LLamaEvidenceSource.Provider, report.Pdf.Evidence.Single().Source);
        StringAssert.Contains(report.Pdf.Evidence.Single().Description, vision ? "TextAndImages" : "TextOnly");
        Assert.IsTrue((model.InputModality ?? Modalities.Undefined).HasFlag(Modalities.Pdf));
    }
}