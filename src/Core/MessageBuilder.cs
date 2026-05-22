using System.Drawing;
using System.Runtime.Versioning;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Converters;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI
{
    /// <summary>
    /// Chat message builder helper.
    /// </summary>
    public static class MessageBuilder
    {
        private static readonly WebContentRetriever WebClient = new WebContentRetriever();

        /// <summary>
        /// Creates system prompt message.
        /// </summary>
        /// <param name="prompt">System prompt.</param>
        /// <returns>Chat message with system prompt.</returns>
        public static ChatMessage CreateSystemPrompt(string prompt)
        {
            return new ChatMessage
            {
                Role = ChatRole.System,
                CreatedAt = DateTimeOffset.UtcNow,
                Contents = [new TextContent(prompt)]
            };
        }

        /// <summary>
        /// Creates chat user message and, optionally, adds additional content.
        /// Content Uri may point to either a web resource or a local file.
        /// </summary>
        /// <param name="prompt">User prompt.</param>
        /// <param name="content">Additional content to be added to the message.</param>
        /// <returns>Chat message instance.</returns>
        public static ChatMessage CreateUserMessage(string prompt, List<Uri>? content = null)
        {
            return CreateUserMessageAsync(prompt, content).Result;
        }

        /// <summary>
        /// Creates chat user message and, optionally, adds additional content.
        /// Content Uri may point to either a web resource or a local file.
        /// </summary>
        /// <param name="prompt">User prompt.</param>
        /// <param name="content">Additional content to be added to the message.</param>
        /// <param name="cancellation">Cancellation token.</param>
        /// <returns>Task representing async operation.</returns>
        public static async Task<ChatMessage> CreateUserMessageAsync(string prompt, List<Uri>? content = null, CancellationToken cancellation = default)
        {
            if (string.IsNullOrEmpty(prompt))
            {
                throw new ArgumentException("Parameter cannot be null or empty.", nameof(prompt));
            }

            ChatMessage message = new ChatMessage
            {
                CreatedAt = DateTimeOffset.UtcNow
            };

            message.Contents.Add(new TextContent(prompt));
            await ProcessMessageContentAsync(message, content, cancellation).ConfigureAwait(false);
            return message;
        }

        /// <summary>
        /// Creates URI with absolute filesystem path.
        /// </summary>
        /// <param name="filename">Name of the file.</param>
        /// <returns>Uri instance.</returns>
        public static Uri CreateFileUri(string filename)
        {
            string fullPath = Path.GetFullPath(filename);
            if (Uri.TryCreate(fullPath, UriKind.Absolute, out Uri? uri) && uri.IsFile)
            {
                return uri;
            }

            // Fallback forces file scheme
            return new UriBuilder
            {
                Scheme = Uri.UriSchemeFile,
                Path = fullPath
            }.Uri;
        }

        /// <summary>
        /// Processes references request content and adding it to the message.
        /// </summary>
        /// <param name="message">Message being built.</param>
        /// <param name="content">Local files or web references.</param>
        /// <param name="cancellation">Cancellation token.</param>
        /// <returns>Task representing async operation.</returns>
        private static async Task ProcessMessageContentAsync(ChatMessage message, List<Uri>? content, CancellationToken cancellation)
        {
            if (content is null || content.Count == 0)
            {
                return;
            }

            foreach (Uri uri in content)
            {
                if (!uri.IsAbsoluteUri)
                {
                    throw new ArgumentException("URI must be absolute.", nameof(content));
                }

                if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                {
                    await ProcessWebContentAsync(message, uri, cancellation).ConfigureAwait(false);
                }
                else if (uri.IsFile)
                {
                    await ProcessLocalContentAsync(message, uri, cancellation).ConfigureAwait(false);
                }
                else
                {
                    throw new ArgumentException($"Unsupported URI scheme: {uri.Scheme}.", nameof(content));
                }
            }
        }

        /// <summary>
        /// Processes web content.
        /// </summary>
        /// <param name="message">Message being built.</param>
        /// <param name="uri">URI pointing to web resource.</param>
        /// <param name="cancellation">Cancellation token.</param>
        /// <returns>Task representing async operation.</returns>
        private static async Task ProcessWebContentAsync(ChatMessage message, Uri uri, CancellationToken cancellation)
        {
            string fileName = Path.GetFileName(Path.TrimEndingDirectorySeparator(uri.AbsolutePath));

            (string Data, MimeType MimeType) resource = await WebClient.GetRemoteResourceAsDataUriAsync(uri, cancellation).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(resource.Data))
            {
                DataContent dataContent = new DataContent(resource.Data)
                {
                    Name = fileName,
                    Annotations = new List<AIAnnotation>
                    {
                        new CitationAnnotation { Url = uri }
                    }
                };

                message.Contents.Add(dataContent);
            }
        }

        /// <summary>
        /// Processes local files.
        /// </summary>
        /// <param name="message">Message being built.</param>
        /// <param name="uri">File URI.</param>
        /// <param name="cancellation">Cancellation token.</param>
        /// <returns>Task representing async operation.</returns>
        private static async Task ProcessLocalContentAsync(ChatMessage message, Uri uri, CancellationToken cancellation)
        {
            string filePath = Uri.UnescapeDataString(uri.LocalPath);
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("File not found.", filePath);
            }


            MimeType? mimeType = MimeType.FromFile(filePath);
            if (mimeType is null)
            {
                throw new InvalidOperationException("Unsupported file type.");
            }

            // Convert Word documents to text
            if (mimeType.Equals(MimeType.ApplicationOfficeDocument))
            {
                string text = DocxToTextConverter.Convert(filePath);
                string dataUri = DataUri.EncodeContent(text, MimeType.TextPlain);
                DataContent content = CreateDataContent(dataUri, filePath);
                message.Contents.Add(content);
            }
            else if (mimeType.Equals(MimeType.ApplicationOfficeSheet))
            {
                // Convert Excel workbook into individual CSV pages
                List<Sheet> sheets = XlsxToCsvConverter.Convert(filePath);
                foreach (Sheet sheet in sheets)
                {
                    // TODO: At the moment we can only handle tables convertible to CSV.
                    //       If sheet contains an image we will have no content and skip it.
                    if (string.IsNullOrEmpty(sheet.Content))
                    {
                        continue;
                    }

                    string sheetName = $"{sheet.Name}.csv";
                    string dataUri = DataUri.EncodeContent(sheet.Content, MimeType.TextCsv);
                    DataContent content = CreateDataContent(dataUri, sheetName);
                    message.Contents.Add(content);
                }
            }
            else if (mimeType.TypeFlags.HasFlag(TypeFlags.Image))
            {
                if (mimeType.Equals(MimeType.ImagePng) || mimeType.Equals(MimeType.ImageJpeg) || mimeType.Equals(MimeType.ImageWebp))
                {
                    DataContent content = await EncodeFileContentAsync(filePath, mimeType).ConfigureAwait(false);
                    message.Contents.Add(content);
                    return;
                }

                // Convert to JPEG, if input image format is different
                if (OperatingSystem.IsWindows())
                {
                    message.Contents.Add(EncodeImageAsJpeg(filePath));
                }
                else
                {
                    throw new NotSupportedException("Only JPEG and PNG images supported.");
                }
            }
            else
            {
                DataContent content = await EncodeFileContentAsync(filePath, mimeType).ConfigureAwait(false);
                message.Contents.Add(content);
            }
        }

        /// <summary>
        /// Encodes local file content.
        /// </summary>
        /// <param name="filePath">File path.</param>
        /// <param name="mimeType">Content type.</param>
        /// <returns>Task representing async operation.</returns>
        private static async Task<DataContent> EncodeFileContentAsync(string filePath, MimeType mimeType)
        {
            string dataUri = await DataUri.EncodeFileAsync(filePath, mimeType).ConfigureAwait(false);
            return CreateDataContent(dataUri, filePath);
        }

        /// <summary>
        /// Encoded image in JPEG format.
        /// </summary>
        /// <param name="filePath">Image file to encode.</param>
        /// <returns>Data content.</returns>
        [SupportedOSPlatform("windows")]
        private static DataContent EncodeImageAsJpeg(string filePath)
        {
            using Image image = Image.FromFile(filePath, true);
            string dataUri = DataUri.EncodeImage(image);
            return CreateDataContent(dataUri, filePath);
        }

        /// <summary>
        /// Creates data content.
        /// </summary>
        /// <param name="dataUri">Data URI.</param>
        /// <param name="filePath">File name.</param>
        /// <returns>Data content.</returns>
        private static DataContent CreateDataContent(string dataUri, string filePath)
        {
            string fileName = Path.GetFileName(filePath);

            return new DataContent(dataUri)
            {
                Name = fileName,
                Annotations = new List<AIAnnotation>()
            };
        }
    }
}
