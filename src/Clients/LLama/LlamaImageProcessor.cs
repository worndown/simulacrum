using SkiaSharp;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>Decodes the first image frame to owned packed RGB, bounding dimensions before allocation.</summary>
internal sealed class LlamaImageProcessor(int maxPixels) : ILlamaImageProcessor
{
    public ILlamaImage Decode(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SKData encoded = SKData.CreateCopy(data.Span);
        using SKCodec codec = SKCodec.Create(encoded) ?? throw new InvalidDataException("The image format is unsupported or the image is corrupt.");
        SKImageInfo info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > maxPixels)
            throw new InvalidDataException($"Image dimensions {info.Width} x {info.Height} exceed the configured MaxImagePixels limit of {maxPixels}.");
        cancellationToken.ThrowIfCancellationRequested();
        using SKBitmap bitmap = new(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        SKCodecResult result = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
            throw new InvalidDataException($"Image decoding failed ({result}).");
        return FromBitmap(bitmap, maxPixels, cancellationToken);
    }

    internal static ILlamaImage FromBitmap(SKBitmap source, int maxPixels, CancellationToken cancellationToken)
    {
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > maxPixels)
            throw new InvalidDataException($"Image dimensions exceed MaxImagePixels ({maxPixels}).");
        cancellationToken.ThrowIfCancellationRequested();
        using SKBitmap? normalized = source.ColorType == SKColorType.Rgba8888 ? null
            : source.Copy(SKColorType.Rgba8888) ?? throw new InvalidDataException("Cannot normalize rendered image pixels.");
        SKBitmap bitmap = normalized ?? source;
        // Premultiplied RGB already includes alpha; composite it directly onto white.
        bool premultiplied = bitmap.AlphaType == SKAlphaType.Premul;
        SKImageInfo info = bitmap.Info;
        byte[] rgb = new byte[checked(info.Width * info.Height * 3)];
        ReadOnlySpan<byte> rgba = bitmap.GetPixelSpan();
        for (int y = 0; y < info.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < info.Width; x++)
            {
                int offset = y * bitmap.RowBytes + x * 4;
                int target = (y * info.Width + x) * 3;
                // Composite transparent pixels onto white, avoiding hidden RGB in transparent input.
                int alpha = rgba[offset + 3];
                for (int channel = 0; channel < 3; channel++)
                    rgb[target + channel] = premultiplied
                        ? (byte)Math.Min(255, rgba[offset + channel] + 255 - alpha)
                        : (byte)((rgba[offset + channel] * alpha + 255 * (255 - alpha) + 127) / 255);
            }
        }
        return new RgbImage(info.Width, info.Height, rgb);
    }

    private sealed class RgbImage(int width, int height, byte[] pixels) : ILlamaImage
    {
        private byte[]? pixels = pixels;
        public int Width => width;
        public int Height => height;
        public ReadOnlyMemory<byte> RgbPixels => this.pixels ?? throw new ObjectDisposedException(nameof(RgbImage));
        public void Dispose() => this.pixels = null;
    }
}
