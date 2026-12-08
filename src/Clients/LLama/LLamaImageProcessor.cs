using SkiaSharp;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Decodes the first image frame to owned packed RGB, bounding dimensions before allocation.
/// </summary>
internal sealed class LLamaImageProcessor(int maxPixels) : ILLamaImageProcessor
{
    /// <summary>
    /// Decodes an encoded image's first frame into owned RGB pixels within the configured pixel limit.
    /// </summary>
    public ILLamaImage Decode(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SKData encoded = SKData.CreateCopy(data.Span);
        using SKCodec codec = SKCodec.Create(encoded) ?? throw new InvalidDataException("The image format is unsupported or the image is corrupt.");
        SKImageInfo info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > maxPixels)
        {
            throw new InvalidDataException($"Image dimensions {info.Width} x {info.Height} exceed the configured MaxImagePixels limit of {maxPixels}.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using SKBitmap bitmap = new(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        SKCodecResult result = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
        {
            throw new InvalidDataException($"Image decoding failed ({result}).");
        }

        return FromBitmap(bitmap, maxPixels, cancellationToken);
    }

    /// <summary>
    /// Copies bitmap pixels into packed RGB, compositing transparency onto white and enforcing the pixel limit.
    /// </summary>
    internal static ILLamaImage FromBitmap(SKBitmap source, int maxPixels, CancellationToken cancellationToken)
    {
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > maxPixels)
        {
            throw new InvalidDataException($"Image dimensions exceed MaxImagePixels ({maxPixels}).");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using SKBitmap? normalized = source.ColorType == SKColorType.Rgba8888
            ? null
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
                {
                    rgb[target + channel] = premultiplied
                        ? (byte)Math.Min(255, rgba[offset + channel] + 255 - alpha)
                        : (byte)((rgba[offset + channel] * alpha + 255 * (255 - alpha) + 127) / 255);
                }
            }
        }

        return new RgbImage(info.Width, info.Height, rgb);
    }

    /// <summary>
    /// Owns packed RGB pixels and the dimensions of a decoded image.
    /// </summary>
    private sealed class RgbImage(int width, int height, byte[] pixels) : ILLamaImage
    {
        private byte[]? pixels = pixels;

        /// <summary>
        /// Gets the image width in pixels.
        /// </summary>
        public int Width => width;

        /// <summary>
        /// Gets the image height in pixels.
        /// </summary>
        public int Height => height;

        /// <summary>
        /// Gets the packed RGB pixels, throwing if the image has been disposed.
        /// </summary>
        public ReadOnlyMemory<byte> RgbPixels => this.pixels ?? throw new ObjectDisposedException(nameof(RgbImage));

        /// <summary>
        /// Releases the image's reference to its owned pixel buffer.
        /// </summary>
        public void Dispose() => this.pixels = null;
    }
}