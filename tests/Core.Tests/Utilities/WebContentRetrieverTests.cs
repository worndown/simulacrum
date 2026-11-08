using System.Net;
using System.Runtime.Versioning;
using System.Text;
using Moq;
using Moq.Protected;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests.Utilities
{
    /// <summary>
    /// Unit tests for the WebContentRetriever class.
    /// </summary>
    [TestClass]
    public sealed class WebContentRetrieverTests
    {
        private static readonly byte[] SamplePngBytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY/jPwPAfAAUAAf+mXJtdAAAAAElFTkSuQmCC");

        private static readonly byte[] SampleJpegBytes = Convert.FromBase64String(
            "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAABAAEDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD896KKK/1TPhz/2Q==");

        private static readonly byte[] SampleBmpBytes = Convert.FromBase64String(
            "Qk06AAAAAAAAADYAAAAoAAAAAQAAAAEAAAABACAAAAAAAAAAAADEDgAAxA4AAAAAAAAAAAAAAIAA/w==");

        private static readonly byte[] SampleGifBytes = Convert.FromBase64String(
            "R0lGODlhAQABAPcAAAAAAAAAMwAAZgAAmQAAzAAA/wArAAArMwArZgArmQArzAAr/wBVAABVMwBVZgBVmQBVzABV/wCAAACAMwCAZgCAmQCAzACA/wCqAACqMwCqZgCqmQCqzACq/wDVAADVMwDVZgDVmQDVzADV/wD/AAD/MwD/ZgD/mQD/zAD//zMAADMAMzMAZjMAmTMAzDMA/zMrADMrMzMrZjMrmTMrzDMr/zNVADNVMzNVZjNVmTNVzDNV/zOAADOAMzOAZjOAmTOAzDOA/zOqADOqMzOqZjOqmTOqzDOq/zPVADPVMzPVZjPVmTPVzDPV/zP/ADP/MzP/ZjP/mTP/zDP//2YAAGYAM2YAZmYAmWYAzGYA/2YrAGYrM2YrZmYrmWYrzGYr/2ZVAGZVM2ZVZmZVmWZVzGZV/2aAAGaAM2aAZmaAmWaAzGaA/2aqAGaqM2aqZmaqmWaqzGaq/2bVAGbVM2bVZmbVmWbVzGbV/2b/AGb/M2b/Zmb/mWb/zGb//5kAAJkAM5kAZpkAmZkAzJkA/5krAJkrM5krZpkrmZkrzJkr/5lVAJlVM5lVZplVmZlVzJlV/5mAAJmAM5mAZpmAmZmAzJmA/5mqAJmqM5mqZpmqmZmqzJmq/5nVAJnVM5nVZpnVmZnVzJnV/5n/AJn/M5n/Zpn/mZn/zJn//8wAAMwAM8wAZswAmcwAzMwA/8wrAMwrM8wrZswrmcwrzMwr/8xVAMxVM8xVZsxVmcxVzMxV/8yAAMyAM8yAZsyAmcyAzMyA/8yqAMyqM8yqZsyqmcyqzMyq/8zVAMzVM8zVZszVmczVzMzV/8z/AMz/M8z/Zsz/mcz/zMz///8AAP8AM/8AZv8Amf8AzP8A//8rAP8rM/8rZv8rmf8rzP8r//9VAP9VM/9VZv9Vmf9VzP9V//+AAP+AM/+AZv+Amf+AzP+A//+qAP+qM/+qZv+qmf+qzP+q///VAP/VM//VZv/Vmf/VzP/V////AP//M///Zv//mf//zP///wAAAAAAAAAAAAAAACH5BAEAAPwALAAAAAABAAEAAAgEAO0FBAA7");

        #region GetRemoteResourceAsDataUriAsync Tests

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_TextHtmlContent_ReturnsEncodedDataUri()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "text/html",
                "<html><body>Test</body></html>",
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/page.html");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:text/html,"));
            Assert.AreEqual(MimeType.TextHtml, result.MimeType);
            Assert.AreEqual("<html><body>Test</body></html>", System.Net.WebUtility.UrlDecode(result.DataUri[(result.DataUri.IndexOf(',') + 1)..]));
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_TextPlainContent_ReturnsEncodedDataUri()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "text/plain",
                "Plain text content",
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/file.txt");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:text/plain,"));
            Assert.AreEqual(MimeType.TextPlain, result.MimeType);
            Assert.AreEqual("Plain text content", System.Net.WebUtility.UrlDecode(result.DataUri[(result.DataUri.IndexOf(',') + 1)..]));
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_JsonContent_ReturnsEncodedDataUri()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "application/json",
                "{\"key\":\"value\"}",
                HttpStatusCode.OK);

            var uri = new Uri("http://api.example.com/data.json");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:application/json,"));
            Assert.AreEqual(MimeType.ApplicationJson, result.MimeType);
            Assert.AreEqual("{\"key\":\"value\"}", System.Net.WebUtility.UrlDecode(result.DataUri[(result.DataUri.IndexOf(',') + 1)..]));
        }

        [TestMethod]
        [SupportedOSPlatform("windows")]
        public async Task GetRemoteResourceAsDataUriAsync_PngImage_ReturnsBase64DataUri()
        {
            // Arrange
            byte[] pngData = (byte[])SamplePngBytes.Clone();
            var retriever = CreateRetrieverWithMockResponse(
                "image/png",
                pngData,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/image.png");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:image/png;base64,"));
            Assert.AreEqual(MimeType.ImagePng, result.MimeType);
            CollectionAssert.AreEqual(pngData, DataUri.Parse(result.DataUri).GetBinaryData());
        }

        [TestMethod]
        [SupportedOSPlatform("windows")]
        public async Task GetRemoteResourceAsDataUriAsync_JpegImage_ReturnsBase64DataUri()
        {
            // Arrange
            byte[] jpegData = (byte[])SampleJpegBytes.Clone();
            var retriever = CreateRetrieverWithMockResponse(
                "image/jpeg",
                jpegData,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/image.jpg");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:image/jpeg;base64,"));
            Assert.AreEqual(MimeType.ImageJpeg, result.MimeType);
            CollectionAssert.AreEqual(jpegData, DataUri.Parse(result.DataUri).GetBinaryData());
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_WebpImage_PassesThroughAsWebp()
        {
            // Arrange
            byte[] webpData = [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50]; // RIFF....WEBP header
            var retriever = CreateRetrieverWithMockResponse(
                "image/webp",
                webpData,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/image.webp");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:image/webp;base64,"));
            Assert.AreEqual(MimeType.ImageWebp, result.MimeType);
            CollectionAssert.AreEqual(webpData, DataUri.Parse(result.DataUri).GetBinaryData());
        }

        [TestMethod]
        [SupportedOSPlatform("windows")]
        public async Task GetRemoteResourceAsDataUriAsync_BmpImage_ConvertsToJpeg()
        {
            // Arrange
            byte[] bmpData = (byte[])SampleBmpBytes.Clone();
            var retriever = CreateRetrieverWithMockResponse(
                "image/bmp",
                bmpData,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/image.bmp");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:image/jpeg;base64,"));
            Assert.AreEqual(MimeType.ImageJpeg, result.MimeType);
            AssertConvertedImage(bmpData, result.DataUri);
        }

        [TestMethod]
        [SupportedOSPlatform("windows")]
        public async Task GetRemoteResourceAsDataUriAsync_GifImage_ConvertsToJpeg()
        {
            // Arrange
            byte[] gifData = (byte[])SampleGifBytes.Clone();
            var retriever = CreateRetrieverWithMockResponse(
                "image/gif",
                gifData,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/image.gif");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:image/jpeg;base64,"));
            Assert.AreEqual(MimeType.ImageJpeg, result.MimeType);
            AssertConvertedImage(gifData, result.DataUri);
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_BinaryContent_ReturnsBase64DataUri()
        {
            // Arrange
            byte[] pdfData = Encoding.UTF8.GetBytes("%PDF-1.4 sample");
            var retriever = CreateRetrieverWithMockResponse(
                "application/pdf",
                pdfData,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/document.pdf");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.IsTrue(result.DataUri.StartsWith("data:application/pdf;base64,"));
            Assert.AreEqual(MimeType.ApplicationPdf, result.MimeType);
            CollectionAssert.AreEqual(pdfData, DataUri.Parse(result.DataUri).GetBinaryData());
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_NoContentType_ReturnsEmptyResult()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                null, // No content type
                "Some content",
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/unknown");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.AreEqual(string.Empty, result.DataUri);
            Assert.AreEqual(MimeType.Empty, result.MimeType);
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_UnknownContentType_ThrowsNotSupportedException()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "application/x-custom-unknown",
                "Content",
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/file");

            // Act
            await Assert.ThrowsAsync<NotSupportedException>(
                async () => await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None));
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_RelativeUri_ThrowsArgumentException()
        {
            // Arrange
            var retriever = new WebContentRetriever();
            var uri = new Uri("/relative/path", UriKind.Relative);

            // Act
            await Assert.ThrowsAsync<ArgumentException>(
                async () => await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None));
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_NotFound_ThrowsHttpRequestException()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "text/html",
                "Not Found",
                HttpStatusCode.NotFound);

            var uri = new Uri("http://example.com/notfound");

            // Act
            await Assert.ThrowsAsync<HttpRequestException>(
                async () => await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None));
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_ServerError_ThrowsHttpRequestException()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "text/html",
                "Internal Server Error",
                HttpStatusCode.InternalServerError);

            var uri = new Uri("http://example.com/error");

            // Act
            await Assert.ThrowsAsync<HttpRequestException>(
                async () => await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None));
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_WithCancellation_PropagatesCancellation()
        {
            // Arrange
            var cts = new CancellationTokenSource();
            cts.Cancel(); // Cancel immediately

            var retriever = CreateRetrieverWithMockResponse(
                "text/plain",
                "Content",
                HttpStatusCode.OK,
                simulateDelay: true);

            var uri = new Uri("http://example.com/file.txt");

            // Act & Assert
            await Assert.ThrowsAsync<TaskCanceledException>(async () =>
            {
                await retriever.GetRemoteResourceAsDataUriAsync(uri, cts.Token);
            });
        }

        [TestMethod]
        public async Task GetRemoteResourceAsDataUriAsync_CharsetInContentType_ParsesCorrectly()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "text/html", // MediaTypeHeaderValue doesn't accept charset in constructor
                "<html><body>Test</body></html>",
                HttpStatusCode.OK,
                addCharset: true); // Add charset separately

            var uri = new Uri("http://example.com/page.html");

            // Act
            var result = await retriever.GetRemoteResourceAsDataUriAsync(uri, CancellationToken.None);

            // Assert
            Assert.IsNotNull(result.DataUri);
            Assert.AreEqual(MimeType.TextHtml, result.MimeType);
        }

        #endregion

        #region GetWebPageContentAsync Tests

        [TestMethod]
        public async Task GetWebPageContentAsync_ValidUri_ReturnsContent()
        {
            // Arrange
            string expectedContent = "<html><body>Test Content</body></html>";
            var retriever = CreateRetrieverWithMockResponse(
                "text/html",
                expectedContent,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/page.html");

            // Act
            var result = await retriever.GetWebPageContentAsync(uri);

            // Assert
            Assert.AreEqual(expectedContent, result);
        }

        [TestMethod]
        public async Task GetWebPageContentAsync_LargeContent_ReturnsFullContent()
        {
            // Arrange
            string largeContent = new string('x', 100000);
            var retriever = CreateRetrieverWithMockResponse(
                "text/html",
                largeContent,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/large.html");

            // Act
            var result = await retriever.GetWebPageContentAsync(uri);

            // Assert
            Assert.AreEqual(largeContent, result);
            Assert.AreEqual(100000, result.Length);
        }

        [TestMethod]
        public async Task GetWebPageContentAsync_RelativeUri_ThrowsArgumentException()
        {
            // Arrange
            var retriever = new WebContentRetriever();
            var uri = new Uri("/relative/path", UriKind.Relative);

            // Act
            await Assert.ThrowsAsync<ArgumentException>(
                async () => await retriever.GetWebPageContentAsync(uri));
        }

        [TestMethod]
        public async Task GetWebPageContentAsync_NotFound_ThrowsHttpRequestException()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "text/html",
                "Not Found",
                HttpStatusCode.NotFound);

            var uri = new Uri("http://example.com/notfound");

            // Act
            await Assert.ThrowsAsync<HttpRequestException>(
                async () => await retriever.GetWebPageContentAsync(uri));
        }

        [TestMethod]
        public async Task GetWebPageContentAsync_EmptyContent_ReturnsEmptyString()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponse(
                "text/html",
                string.Empty,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/empty.html");

            // Act
            var result = await retriever.GetWebPageContentAsync(uri);

            // Assert
            Assert.AreEqual(string.Empty, result);
        }

        #endregion

        #region GetRemoteResourceContentTypeAsync Tests

        [TestMethod]
        [DataRow("text/html")]
        [DataRow("text/html; charset=utf-8")]
        public async Task GetRemoteResourceContentTypeAsync_ValidHtmlResource_ReturnsMimeType(string contentType)
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponseForHeadAndGet(
                contentType,
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/page.html");

            // Act
            var result = await retriever.GetRemoteResourceContentTypeAsync(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextHtml, result);
        }

        [TestMethod]
        public async Task GetRemoteResourceContentTypeAsync_ValidImageResource_ReturnsMimeType()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponseForHeadAndGet(
                "image/png",
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/image.png");

            // Act
            var result = await retriever.GetRemoteResourceContentTypeAsync(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.ImagePng, result);
        }

        [TestMethod]
        public async Task GetRemoteResourceContentTypeAsync_HeadRequestFails_FallsBackToGet()
        {
            // Arrange
            List<HttpMethod> requests = [];
            var retriever = CreateRetrieverWithHeadFailingButGetSucceeding("text/plain", requests);

            var uri = new Uri("http://example.com/file.txt");

            // Act
            var result = await retriever.GetRemoteResourceContentTypeAsync(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextPlain, result);
            CollectionAssert.AreEqual(new[] { HttpMethod.Head, HttpMethod.Get }, requests);
        }

        [TestMethod]
        public async Task GetRemoteResourceContentTypeAsync_NoContentTypeHeader_InfersFromExtension()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponseForHeadAndGet(
                null, // No content type header
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/file.txt");

            // Act
            var result = await retriever.GetRemoteResourceContentTypeAsync(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextPlain, result);
        }

        [TestMethod]
        public async Task GetRemoteResourceContentTypeAsync_UnknownExtension_ReturnsTextHtml()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponseForHeadAndGet(
                null, // No content type header
                HttpStatusCode.OK);

            // Use a URI with an unknown extension that doesn't map to anything
            var uri = new Uri("http://example.com/file.xyz123");

            // Act
            var result = await retriever.GetRemoteResourceContentTypeAsync(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextHtml, result);
        }

        [TestMethod]
        public async Task GetRemoteResourceContentTypeAsync_UnsupportedMimeType_ThrowsNotSupportedException()
        {
            // Arrange
            var retriever = CreateRetrieverWithMockResponseForHeadAndGet(
                "application/x-unknown-type",
                HttpStatusCode.OK);

            var uri = new Uri("http://example.com/file.unknown");

            // Act
            await Assert.ThrowsAsync<NotSupportedException>(
                async () => await retriever.GetRemoteResourceContentTypeAsync(uri));
        }

        #endregion

        #region Helper Methods

        [SupportedOSPlatform("windows")]
        private static void AssertConvertedImage(byte[] original, string dataUri)
        {
            using MemoryStream sourceBytes = new(original);
            using MemoryStream convertedBytes = new(DataUri.Parse(dataUri).GetBinaryData());
            using System.Drawing.Bitmap expected = new(sourceBytes);
            using System.Drawing.Bitmap actual = new(convertedBytes);
            Assert.AreEqual(expected.Width, actual.Width);
            Assert.AreEqual(expected.Height, actual.Height);
            for (int y = 0; y < expected.Height; y++)
            {
                for (int x = 0; x < expected.Width; x++)
                {
                    System.Drawing.Color before = expected.GetPixel(x, y);
                    System.Drawing.Color after = actual.GetPixel(x, y);
                    Assert.IsTrue(Math.Abs(before.R - after.R) <= 20 &&
                        Math.Abs(before.G - after.G) <= 20 && Math.Abs(before.B - after.B) <= 20,
                        $"Converted pixel ({x}, {y}) changed from {before} to {after}.");
                }
            }
        }

        /// <summary>
        /// Creates a WebContentRetriever with a mocked HttpClient that returns the specified response.
        /// </summary>
        private static WebContentRetriever CreateRetrieverWithMockResponse(
            string? contentType,
            string content,
            HttpStatusCode statusCode,
            bool simulateDelay = false,
            bool addCharset = false)
        {
            var messageHandler = new Mock<HttpMessageHandler>();
            var response = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content)
            };

            if (!string.IsNullOrEmpty(contentType))
            {
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                if (addCharset)
                {
                    response.Content.Headers.ContentType.CharSet = "utf-8";
                }
            }
            else
            {
                response.Content.Headers.ContentType = null;
            }

            messageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .Returns((HttpRequestMessage _, CancellationToken ct) =>
                {
                    if (simulateDelay)
                    {
                        return Task.Delay(100, ct).ContinueWith(_ => response, ct);
                    }

                    return Task.FromResult(response);
                });

            var httpClient = new HttpClient(messageHandler.Object);
            return CreateRetrieverWithHttpClient(httpClient);
        }

        /// <summary>
        /// Creates a WebContentRetriever with a mocked HttpClient that returns binary content.
        /// </summary>
        private static WebContentRetriever CreateRetrieverWithMockResponse(
            string? contentType,
            byte[] content,
            HttpStatusCode statusCode)
        {
            var messageHandler = new Mock<HttpMessageHandler>();
            var response = new HttpResponseMessage(statusCode)
            {
                Content = new ByteArrayContent(content)
            };

            if (!string.IsNullOrEmpty(contentType))
            {
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            }

            messageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(response);

            var httpClient = new HttpClient(messageHandler.Object);
            return CreateRetrieverWithHttpClient(httpClient);
        }

        /// <summary>
        /// Creates a WebContentRetriever with a mocked HttpClient that responds to HEAD and GET requests.
        /// </summary>
        private static WebContentRetriever CreateRetrieverWithMockResponseForHeadAndGet(
            string? contentType,
            HttpStatusCode statusCode)
        {
            var messageHandler = new Mock<HttpMessageHandler>();

            messageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync((HttpRequestMessage request, CancellationToken token) =>
                {
                    var response = new HttpResponseMessage(statusCode)
                    {
                        // Use ByteArrayContent to avoid automatic content type
                        Content = new ByteArrayContent(Array.Empty<byte>())
                    };

                    if (!string.IsNullOrEmpty(contentType))
                    {
                        response.Content.Headers.ContentType =
                            System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);
                    }
                    else
                    {
                        // Explicitly set to null to simulate no content type
                        response.Content.Headers.ContentType = null;
                    }

                    return response;
                });

            var httpClient = new HttpClient(messageHandler.Object);
            return CreateRetrieverWithHttpClient(httpClient);
        }

        /// <summary>
        /// Creates a WebContentRetriever where HEAD fails but GET succeeds.
        /// </summary>
        private static WebContentRetriever CreateRetrieverWithHeadFailingButGetSucceeding(string contentType, List<HttpMethod> requests)
        {
            var messageHandler = new Mock<HttpMessageHandler>();

            messageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req => req.Method == HttpMethod.Head),
                    ItExpr.IsAny<CancellationToken>())
                .Returns((HttpRequestMessage request, CancellationToken _) =>
                {
                    requests.Add(request.Method);
                    return Task.FromException<HttpResponseMessage>(new HttpRequestException("HEAD not supported"));
                });

            messageHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req => req.Method == HttpMethod.Get),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
                {
                    requests.Add(request.Method);
                    var response = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("")
                    };
                    response.Content.Headers.ContentType =
                        new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                    return response;
                });

            var httpClient = new HttpClient(messageHandler.Object);
            return CreateRetrieverWithHttpClient(httpClient);
        }

        /// <summary>
        /// Creates a WebContentRetriever instance using reflection to inject the HttpClient.
        /// </summary>
        private static WebContentRetriever CreateRetrieverWithHttpClient(HttpClient httpClient)
        {
            var retriever = new WebContentRetriever();
            var field = typeof(WebContentRetriever).GetField("httpClient",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            field?.SetValue(retriever, httpClient);
            return retriever;
        }

        #endregion
    }
}
