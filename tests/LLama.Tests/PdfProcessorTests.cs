using Simulacrum.AI.Clients.LLama;
using UglyToad.PdfPig.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class PdfProcessorTests
{
    [TestMethod]
    public void SearchableScannedChartRotatedAndBlankPages_ExtractExpectedText()
    {
        using ILlamaPdfDocument pdf = new LlamaPdfProcessor(16_000_000).Open(PdfTestSupport.Fixture(), default);
        Assert.AreEqual(5, pdf.PageCount);
        string searchable = pdf.ExtractText(1, default);
        StringAssert.Contains(searchable, "Seattle");
        StringAssert.Contains(searchable, "Tuesday");
        Assert.IsTrue(string.IsNullOrWhiteSpace(pdf.ExtractText(2, default)), "Scanned fixture must have no text layer.");
        string chart = pdf.ExtractText(3, default);
        foreach (string label in new[] { "Apples", "Bananas", "Cherries" })
        {
            StringAssert.Contains(chart, label);
        }

        Assert.IsFalse(chart.Contains("tallest") || chart.Contains("150"), "Chart answer must require rendered bar heights.");
        Assert.IsTrue(string.IsNullOrWhiteSpace(pdf.ExtractText(4, default)));
        Assert.IsTrue(string.IsNullOrWhiteSpace(pdf.ExtractText(5, default)));
        pdf.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = pdf.PageCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => pdf.RenderPage(1, 144, 2048, default));
    }

    [TestMethod]
    public void Renderer_PreservesColorsRotationAndBlankBackground()
    {
        using ILlamaPdfDocument pdf = new LlamaPdfProcessor(16_000_000).Open(PdfTestSupport.Fixture(), default);
        using ILlamaImage chart = pdf.RenderPage(3, 144, 2048, default);
        Assert.AreEqual(720, chart.Width);
        Assert.AreEqual(576, chart.Height);
        AssertColor(chart, 170, 380, 0);
        AssertColor(chart, 350, 200, 2);
        AssertColor(chart, 530, 300, 1);
        AssertWhite(chart, 350, 140);
        using ILlamaImage scan = pdf.RenderPage(2, 144, 2048, default);
        Assert.IsTrue(scan.RgbPixels.ToArray().Any(value => value < 100));
        using ILlamaImage rotated = pdf.RenderPage(4, 72, 2048, default);
        Assert.AreEqual(144, rotated.Width);
        Assert.AreEqual(288, rotated.Height);
        AssertColor(rotated, 72, 50, 0);
        AssertColor(rotated, 72, 230, 2);
        using ILlamaImage blank = pdf.RenderPage(5, 144, 2048, default);
        Assert.IsTrue(blank.RgbPixels.ToArray().All(value => value == 255));
    }

    [TestMethod]
    public void Rendering_CapsLongestEdgeAtConfiguredDpiBeforeAllocation()
    {
        using ILlamaPdfDocument pdf = new LlamaPdfProcessor(16_000_000).Open(PdfTestSupport.Fixture(), default);
        using ILlamaImage small = pdf.RenderPage(2, 144, 100, default);
        Assert.AreEqual(100, small.Width);
        Assert.AreEqual(80, small.Height);
        Assert.AreEqual(24_000, small.RgbPixels.Length);
        Assert.IsTrue(small.RgbPixels.ToArray().Any(value => value < 100), "Scanned code must survive rasterization.");
        using ILlamaPdfDocument limited = new LlamaPdfProcessor(100).Open(PdfTestSupport.Fixture(), default);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => limited.RenderPage(1, 144, 2048, default)).Message, "MaxImagePixels");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pdf.RenderPage(0, 144, 2048, default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pdf.ExtractText(6, default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pdf.RenderPage(1, 0, 2048, default));
    }

    [TestMethod]
    [DataRow("pdf-encrypted.pdf")]
    [DataRow("pdf-encrypted-empty.pdf")]
    public void EncryptedPdfs_RequireDecryption(string name)
    {
        StringAssert.Contains(Assert.ThrowsExactly<NotSupportedException>(() => new LlamaPdfProcessor(100).Open(PdfTestSupport.Fixture(name), default)).Message, "decrypted PDF");
    }

    [TestMethod]
    public void InvalidPdfs_FailAndCancellationIsObserved()
    {
        LlamaPdfProcessor processor = new(16_000_000);
        PdfDocumentFormatException missingHeader = Assert.ThrowsExactly<PdfDocumentFormatException>(() =>
            processor.Open(new byte[] { 1, 2, 3 }, default));
        StringAssert.Contains(missingHeader.Message, "version header");
        byte[] valid = PdfTestSupport.Fixture();
        PdfDocumentFormatException truncated = Assert.ThrowsExactly<PdfDocumentFormatException>(() =>
            processor.Open(valid.AsMemory(0, 100), default));
        StringAssert.Contains(truncated.Message, "xref");
        using ILlamaPdfDocument pdf = processor.Open(valid, default);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => processor.Open(valid, cancellation.Token));
        Assert.ThrowsExactly<OperationCanceledException>(() => pdf.ExtractText(1, cancellation.Token));
        Assert.ThrowsExactly<OperationCanceledException>(() => pdf.RenderPage(1, 144, 2048, cancellation.Token));
    }

    private static void AssertColor(ILlamaImage image, int x, int y, int channel)
    {
        ReadOnlySpan<byte> pixel = image.RgbPixels.Span.Slice((y * image.Width + x) * 3, 3);
        Assert.IsTrue(pixel[channel] > 150 && pixel[channel] > pixel[(channel + 1) % 3] * 2 && pixel[channel] > pixel[(channel + 2) % 3] * 2,
            $"Expected channel {channel} at ({x},{y}), got RGB {pixel[0]}/{pixel[1]}/{pixel[2]}.");
    }

    private static void AssertWhite(ILlamaImage image, int x, int y)
        => CollectionAssert.AreEqual(new byte[] { 255, 255, 255 }, image.RgbPixels.Slice((y * image.Width + x) * 3, 3).ToArray());
}