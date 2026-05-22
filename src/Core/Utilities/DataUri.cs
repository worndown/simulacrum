using System.Diagnostics.Contracts;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Runtime.Versioning;
using System.Text;

namespace Simulacrum.AI.Utilities
{
    /// <summary>
    /// Limited data URI parser.
    /// </summary>
    internal sealed class DataUri
    {
        private const int MinDataUriLength = 6;
        private readonly string uri;
        private readonly int dataContentStart;

        /// <summary>
        /// Valid data URI scheme.
        /// </summary>
        public const string Scheme = "data:";

        /// <summary>
        /// Prevents default instance of the DataUri class from being created.
        /// </summary>
        /// <param name="uri">The original data uri.</param>
        /// <param name="mediaType">Media type.</param>
        /// <param name="parameters">Extension parameters.</param>
        /// <param name="base64">Whether content is base64 encoded.</param>
        /// <param name="dataStart">Index in the original uri at which content starts.</param>
        private DataUri(string uri, string mediaType, List<string> parameters, bool base64, int dataStart)
        {
            this.uri = uri;
            this.MediaType = mediaType;
            this.Parameters = parameters.ToArray();
            this.IsBase64Encoded = base64;
            this.dataContentStart = dataStart;
        }

        /// <summary>
        /// Gets value indicating we have base64 encoded binary data.
        /// </summary>
        public bool IsBase64Encoded { get; }

        /// <summary>
        /// Gets media type or empty string.
        /// </summary>
        public string MediaType { get; }

        /// <summary>
        /// Gets parameters or empty array.
        /// </summary>
        public string[] Parameters { get; }

        /// <summary>
        /// Gets binary data.
        /// </summary>
        /// <returns>Byte array.</returns>
        public byte[] GetBinaryData()
        {
            if (!this.IsBase64Encoded)
            {
                throw new InvalidOperationException("No binary data present.");
            }

            if (this.uri.Length - this.dataContentStart == 0)
            {
                return [];
            }

            return Convert.FromBase64String(this.uri.Substring(this.dataContentStart));
        }

        /// <summary>
        /// Tries to parse data uri string.
        /// </summary>
        /// <param name="uri">Data uri string to parse.</param>
        /// <param name="dataUri">Output DataUri object.</param>
        /// <returns>true is operation was successful; false otherwise.</returns>
        public static bool TryParse(string uri, out DataUri? dataUri)
        {
            try
            {
                dataUri = Parse(uri);
                return true;
            }
            catch (ArgumentException)
            {
            }
            catch (FormatException)
            {
            }

            dataUri = null;
            return false;
        }

        /// <summary>
        /// Parses data uri string.
        /// </summary>
        /// <param name="uri">Data uri to parse.</param>
        /// <returns>DataUri instance.</returns>
        /// <exception cref="ArgumentException">Null or empty argument.</exception>
        /// <exception cref="FormatException">Invalid data uri.</exception>
        public static DataUri Parse(string uri)
        {
            if (string.IsNullOrEmpty(uri) || uri.Length < MinDataUriLength)
            {
                throw new ArgumentException("URI cannot be null or empty.");
            }

            // Shortest possible data uri is "data:,".
            int commaPos = uri.IndexOf(',');
            if (commaPos < 5 || !uri.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException("Invalid data URI scheme.");
            }

            string mediaType = string.Empty;
            bool isBase64 = false;
            string[] extensions = uri.Substring(5, commaPos - 5).Split([';'], StringSplitOptions.RemoveEmptyEntries);
            List<string> parameters = new List<string>();

            for (int i = 0; i < extensions.Length; ++i)
            {
                string ехт = extensions[i];
                if (ехт.Contains('/'))
                {
                    // Media type must be the first extension
                    if (i > 0)
                    {
                        throw new FormatException("Invalid data URI: unknown format.");
                    }

                    mediaType = ехт;
                    continue;
                }

                if (string.Equals(ехт, "base64", StringComparison.OrdinalIgnoreCase))
                {
                    // Base64 must be the last extension
                    if (extensions.Length - i > 1)
                    {
                        throw new FormatException("Invalid data URI: unexpected base64 extension.");
                    }

                    isBase64 = true;
                    continue;
                }

                parameters.Add(ехт);
            }

            return new DataUri(uri, mediaType, parameters, isBase64, commaPos + 1);
        }

        /// <summary>
        /// Encodes image as JPEG in data URI format.
        /// </summary>
        /// <param name="image">The image.</param>
        /// <returns>Data URI string.</returns>
        [SupportedOSPlatform("windows")]
        public static string EncodeImage(Image image)
        {
            byte[] imageBytes;
            ImageCodecInfo? encoder = GetImageEncoder(MimeType.ImageJpeg);
            if (encoder is null)
            {
                throw new ApplicationException($"No image encoder for MIME type '{MimeType.ImageJpeg.Name}' was found.");
            }

            EncoderParameters encoderParameters = new EncoderParameters(1);
            encoderParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 100L);

            using (Stream stream = new MemoryStream())
            {
                image.Save(stream, encoder, encoderParameters);
                imageBytes = new byte[stream.Length];
                stream.Position = 0;
                stream.ReadExactly(imageBytes, 0, (int)stream.Length);
            }

            StringBuilder sb = new StringBuilder("data:");
            sb.Append(MimeType.ImageJpeg);
            sb.Append(";base64,");
            sb.Append(Convert.ToBase64String(imageBytes));
            return sb.ToString();
        }

        /// <summary>
        /// Encodes input file in data URI format.
        /// </summary>
        /// <param name="filename">The file name.</param>
        /// <returns>Data URI string.</returns>
        public static string EncodeFile(string filename)
        {
            return EncodeFileAsync(filename).Result;
        }

        /// <summary>
        /// Encodes input file in data URI format.
        /// </summary>
        /// <param name="filename">The file name.</param>
        /// <returns>Data URI string.</returns>
        public static Task<string> EncodeFileAsync(string filename)
        {
            ArgumentException.ThrowIfNullOrEmpty(filename);

            string extension = Path.GetExtension(filename);
            MimeType? mimeType = MimeType.FromExtension(extension);
            if (mimeType is null)
            {
                throw new ArgumentException($"Unsupported file type: {extension}.");
            }

            return mimeType.TypeFlags.HasFlag(TypeFlags.Binary)
                ? EncodeBinaryFileAsync(filename, mimeType)
                : EncodeTextFileAsync(filename, mimeType);
        }

        /// <summary>
        /// Encodes input file in data URI format.
        /// </summary>
        /// <param name="filename">The file name.</param>
        /// <param name="mimeType">MIME type.</param>
        /// <returns>Data URI string.</returns>
        public static Task<string> EncodeFileAsync(string filename, MimeType mimeType)
        {
            ArgumentException.ThrowIfNullOrEmpty(filename);

            return mimeType.TypeFlags.HasFlag(TypeFlags.Binary)
                ? EncodeBinaryFileAsync(filename, mimeType)
                : EncodeTextFileAsync(filename, mimeType);
        }

        /// <summary>
        /// Encodes text content as data uri.
        /// </summary>
        /// <param name="text">The text content to encode.</param>
        /// <param name="mimeType">MIME type.</param>
        /// <returns>Content in data uri format.</returns>
        public static string EncodeContent(string text, MimeType mimeType)
        {
            ArgumentException.ThrowIfNullOrEmpty(text);
            Contract.Assert(mimeType.TypeFlags.HasFlag(TypeFlags.Text), "Text type expected.");

            StringBuilder sb = new StringBuilder("data:");
            sb.Append(mimeType.Name);
            sb.Append(',');
            sb.Append(WebUtility.UrlEncode(text));
            return sb.ToString();
        }

        /// <summary>
        /// Encoded binary content as data uri.
        /// </summary>
        /// <param name="data">The content to encode.</param>
        /// <param name="mimeType">MIME type.</param>
        /// <returns>Content in data uri format.</returns>
        public static string EncodeData(byte[] data, MimeType mimeType)
        {
            Contract.Assert(mimeType.TypeFlags.HasFlag(TypeFlags.Binary), "Binary type expected.");

            StringBuilder sb = new StringBuilder("data:");
            sb.Append(mimeType.Name);
            sb.Append(";base64,");
            sb.Append(Convert.ToBase64String(data));
            return sb.ToString();
        }

        /// <summary>
        /// Encodes binary file.
        /// </summary>
        /// <param name="filename">The file name.</param>
        /// <param name="mimeType">The file type.</param>
        /// <returns>Data URI.</returns>
        private static async Task<string> EncodeBinaryFileAsync(string filename, MimeType mimeType)
        {
            byte[] bytes = await File.ReadAllBytesAsync(filename).ConfigureAwait(false);
            StringBuilder sb = new StringBuilder("data:");
            sb.Append(mimeType.Name);
            sb.Append(";base64,");
            sb.Append(Convert.ToBase64String(bytes));
            return sb.ToString();
        }

        /// <summary>
        /// Encodes text file.
        /// </summary>
        /// <param name="filename">The file name.</param>
        /// <param name="mimeType">The file type.</param>
        /// <returns>Data URI.</returns>
        private static async Task<string> EncodeTextFileAsync(string filename, MimeType mimeType)
        {
            string text = await File.ReadAllTextAsync(filename).ConfigureAwait(false);
            StringBuilder sb = new StringBuilder("data:");
            sb.Append(mimeType.Name);
            sb.Append(',');
            sb.Append(WebUtility.UrlEncode(text));
            return sb.ToString();
        }

        /// <summary>
        /// Gets image encoder for the specified MIME type.
        /// </summary>
        /// <param name="mimeType">Target MIME type.</param>
        /// <returns>Image encoder or null if no encoder for specified MIME type was found.</returns>
        [SupportedOSPlatform("windows")]
        private static ImageCodecInfo? GetImageEncoder(MimeType mimeType)
        {
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
            {
                if (string.Equals(codec.MimeType, mimeType.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return codec;
                }
            }

            return null;
        }
    }
}
