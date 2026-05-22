using System.Drawing;
using System.Net;
using System.Net.Http.Headers;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Utilities
{
    /// <summary>
    /// Download web content.
    /// </summary>
    internal class WebContentRetriever
    {
        private readonly HttpClient httpClient = CreateHttpClient();

        /// <summary>
        /// Gets remote resource as data uri.
        /// </summary>
        /// <param name="uri">Remote resource identifier.</param>
        /// <param name="cancellation">Cancellation token.</param>
        /// <returns>Data uri string and its MIME type.</returns>
        public async Task<(string DataUri, MimeType MimeType)> GetRemoteResourceAsDataUriAsync(Uri uri, CancellationToken cancellation)
        {
            if (!uri.IsAbsoluteUri)
            {
                throw new ArgumentException("The URI must be absolute.", nameof(uri));
            }

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
            using HttpResponseMessage response = await this.httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellation).ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            string? responseContentType = response.Content.Headers.ContentType?.MediaType;
            if (responseContentType is null)
            {
                // Nothing we can do here.
                return (string.Empty, MimeType.Empty);
            }

            MimeType? mimeType = MimeType.Parse(responseContentType);
            if (mimeType is null)
            {
                throw new NotSupportedException($"Content type '{responseContentType}' is not locally registered.");
            }

            // TODO: Add check and only include web content supported by OpenAI, Anthropic, Google and DeepSeek. Otherwise, throw.
            if (mimeType.TypeFlags.HasFlag(TypeFlags.Image))
            {
                byte[] data = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
                if (mimeType.Equals(MimeType.ImagePng) || mimeType.Equals(MimeType.ImageJpeg) || mimeType.Equals(MimeType.ImageWebp))
                {
                    return (DataUri.EncodeData(data, mimeType), mimeType);
                }

                if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                {
                    // Convert to JPEG
                    using (Image image = Image.FromStream(new MemoryStream(data), true))
                    {
                        return (DataUri.EncodeImage(image), MimeType.ImageJpeg);
                    }
                }

                throw new NotSupportedException("Only JPEG and PNG images supported.");
            }

            if (mimeType.TypeFlags.HasFlag(TypeFlags.Binary))
            {
                byte[] data = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
                return (DataUri.EncodeData(data, mimeType), mimeType);
            }

            string content = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            return (DataUri.EncodeContent(content, mimeType), mimeType);
        }

        /// <summary>
        /// Asynchronously downloads the text content of the web page specified by <paramref name="uri"/>.
        /// </summary>
        /// <param name="uri">Absolute URI of the target page.</param>
        /// <returns>The full response body as a string.</returns>
        public async Task<string> GetWebPageContentAsync(Uri uri)
        {
            if (!uri.IsAbsoluteUri)
            {
                throw new ArgumentException("The URI must be absolute.", nameof(uri));
            }

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);

            using HttpResponseMessage response = await this.httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Attempts to determine the content type of remote resource.
        /// </summary>
        /// <param name="uri">Remote resource identifier.</param>
        /// <returns>Content type or null.</returns>
        public async Task<MimeType?> GetRemoteResourceContentTypeAsync(Uri uri)
        {
            // Try HEAD first
            string? contentType = await this.ProbeContentTypeAsync(new HttpRequestMessage(HttpMethod.Head, uri)).ConfigureAwait(false)
                                  ?? await this.ProbeContentTypeAsync(new HttpRequestMessage(HttpMethod.Get, uri)).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(contentType))
            {
                MimeType? mimeType = MimeType.Parse(contentType);
                if (mimeType is null)
                {
                    throw new NotSupportedException($"Unsupported MIME type: {contentType}.");
                }

                return mimeType;
            }

            // Infer from file extension if header probing failed
            string ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
            MimeType? inferredType = MimeType.FromExtension(ext);
            return inferredType ?? MimeType.TextHtml;
        }

        /// <summary>
        /// Sends requests and tries to read content type from response headers.
        /// </summary>
        /// <param name="request">Request to send.</param>
        /// <returns>Content type or null if request failed or response didn't contain content type.</returns>
        private async Task<string?> ProbeContentTypeAsync(HttpRequestMessage request)
        {
            try
            {
                using HttpResponseMessage resp = await this.httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentType is not null)
                {
                    return resp.Content.Headers.ContentType.MediaType;
                }
            }
            catch { /* swallow and let caller try a different strategy */ }
            return null;
        }

        /// <summary>
        /// Creates HTTP client instance.
        /// </summary>
        /// <returns>HTTP client instance.</returns>
        private static HttpClient CreateHttpClient()
        {
            HttpClientHandler handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };

            HttpClient client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:144.0) Gecko/20100101 Firefox/144.0");
            client.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            client.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("deflate"));
            return client;
        }
    }
}
