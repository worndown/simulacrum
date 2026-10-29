using SkiaSharp;

namespace Simulacrum.AI.Providers;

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
        cancellationToken.ThrowIfCancellationRequested();
        byte[] rgb = new byte[checked(info.Width * info.Height * 3)];
        ReadOnlySpan<byte> rgba = bitmap.GetPixelSpan();
        for (int y = 0; y < info.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < info.Width; x++)
            {
                int source = y * bitmap.RowBytes + x * 4;
                int target = (y * info.Width + x) * 3;
                // Composite transparent pixels onto white, avoiding hidden RGB in transparent input.
                int alpha = rgba[source + 3];
                for (int channel = 0; channel < 3; channel++)
                    rgb[target + channel] = (byte)((rgba[source + channel] * alpha + 255 * (255 - alpha) + 127) / 255);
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
