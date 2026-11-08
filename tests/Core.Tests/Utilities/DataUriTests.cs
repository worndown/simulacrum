using System.Drawing;
using System.Runtime.Versioning;
using System.Text;
using Simulacrum.AI.Utilities;
using Color = System.Drawing.Color;

namespace Simulacrum.AI.Tests.Utilities
{
    /// <summary>
    /// Unit tests for the DataUri class.
    /// </summary>
    [TestClass]
    public sealed class DataUriTests
    {
        #region Parse Tests

        [TestMethod]
        public void Parse_ValidBase64DataUri_Success()
        {
            // Arrange
            string uri = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual("image/png", result.MediaType);
            Assert.IsTrue(result.IsBase64Encoded);
            Assert.AreEqual(0, result.Parameters.Length);
        }

        [TestMethod]
        public void Parse_ValidTextDataUri_Success()
        {
            // Arrange
            string uri = "data:text/plain,Hello%20World";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual("text/plain", result.MediaType);
            Assert.IsFalse(result.IsBase64Encoded);
            Assert.AreEqual(0, result.Parameters.Length);
        }

        [TestMethod]
        public void Parse_WithParameters_Success()
        {
            // Arrange
            string uri = "data:text/plain;charset=utf-8;foo=bar,Hello";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual("text/plain", result.MediaType);
            Assert.IsFalse(result.IsBase64Encoded);
            Assert.AreEqual(2, result.Parameters.Length);
            Assert.AreEqual("charset=utf-8", result.Parameters[0]);
            Assert.AreEqual("foo=bar", result.Parameters[1]);
        }

        [TestMethod]
        public void Parse_WithParametersAndBase64_Success()
        {
            // Arrange
            string uri = "data:image/jpeg;name=test;base64,/9j/4AAQSkZJRg==";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual("image/jpeg", result.MediaType);
            Assert.IsTrue(result.IsBase64Encoded);
            Assert.AreEqual(1, result.Parameters.Length);
            Assert.AreEqual("name=test", result.Parameters[0]);
        }

        [TestMethod]
        public void Parse_MinimalDataUri_Success()
        {
            // Arrange
            string uri = "data:,";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(string.Empty, result.MediaType);
            Assert.IsFalse(result.IsBase64Encoded);
            Assert.AreEqual(0, result.Parameters.Length);
        }

        [TestMethod]
        public void Parse_NoMediaType_Success()
        {
            // Arrange
            string uri = "data:;base64,SGVsbG8=";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(string.Empty, result.MediaType);
            Assert.IsTrue(result.IsBase64Encoded);
        }

        [TestMethod]
        public void Parse_NullUri_ThrowsArgumentException()
        {
            // Act
            Assert.Throws<ArgumentException>(() => DataUri.Parse(null!));
        }

        [TestMethod]
        public void Parse_EmptyUri_ThrowsArgumentException()
        {
            // Act
            Assert.Throws<ArgumentException>(() => DataUri.Parse(string.Empty));
        }

        [TestMethod]
        public void Parse_InvalidScheme_ThrowsFormatException()
        {
            // Act
            Assert.Throws<FormatException>(() => DataUri.Parse("http://example.com"));
        }

        [TestMethod]
        public void Parse_NoComma_ThrowsFormatException()
        {
            // Act
            Assert.Throws<FormatException>(() => DataUri.Parse("data:text/plain"));
        }

        [TestMethod]
        public void Parse_MediaTypeNotFirst_ThrowsFormatException()
        {
            // Arrange
            string uri = "data:charset=utf-8;text/plain,Hello";

            // Act
            Assert.Throws<FormatException>(() => DataUri.Parse(uri));
        }

        [TestMethod]
        public void Parse_Base64NotLast_ThrowsFormatException()
        {
            // Arrange
            string uri = "data:text/plain;base64;charset=utf-8,SGVsbG8=";

            // Act
            Assert.Throws<FormatException>(() => DataUri.Parse(uri));
        }

        [TestMethod]
        public void Parse_CaseInsensitiveScheme_Success()
        {
            // Arrange
            string uri = "DATA:text/plain,Hello";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual("text/plain", result.MediaType);
        }

        [TestMethod]
        public void Parse_CaseInsensitiveBase64_Success()
        {
            // Arrange
            string uri = "data:text/plain;BASE64,SGVsbG8=";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.IsNotNull(result);
            Assert.IsTrue(result.IsBase64Encoded);
        }

        #endregion

        #region TryParse Tests

        [TestMethod]
        public void TryParse_ValidUri_ReturnsTrue()
        {
            // Arrange
            string uri = "data:text/plain;base64,SGVsbG8=";

            // Act
            bool success = DataUri.TryParse(uri, out DataUri? result);

            // Assert
            Assert.IsTrue(success);
            Assert.IsNotNull(result);
            Assert.AreEqual("text/plain", result.MediaType);
            Assert.IsTrue(result.IsBase64Encoded);
        }

        [TestMethod]
        public void TryParse_InvalidUri_ReturnsFalse()
        {
            // Arrange
            string uri = "http://example.com";

            // Act
            bool success = DataUri.TryParse(uri, out DataUri? result);

            // Assert
            Assert.IsFalse(success);
            Assert.IsNull(result);
        }

        [TestMethod]
        public void TryParse_NullUri_ReturnsFalse()
        {
            // Act
            bool success = DataUri.TryParse(null!, out DataUri? result);

            // Assert
            Assert.IsFalse(success);
            Assert.IsNull(result);
        }

        [TestMethod]
        public void TryParse_EmptyUri_ReturnsFalse()
        {
            // Act
            bool success = DataUri.TryParse(string.Empty, out DataUri? result);

            // Assert
            Assert.IsFalse(success);
            Assert.IsNull(result);
        }

        #endregion

        #region GetBinaryData Tests

        [TestMethod]
        public void GetBinaryData_Base64Encoded_ReturnsDecodedData()
        {
            // Arrange
            byte[] expectedData = "Hello World"u8.ToArray();
            string base64 = Convert.ToBase64String(expectedData);
            string uri = $"data:text/plain;base64,{base64}";
            DataUri dataUri = DataUri.Parse(uri);

            // Act
            byte[] result = dataUri.GetBinaryData();

            // Assert
            CollectionAssert.AreEqual(expectedData, result);
        }

        [TestMethod]
        public void GetBinaryData_EmptyData_ReturnsEmptyArray()
        {
            // Arrange
            string uri = "data:text/plain;base64,";
            DataUri dataUri = DataUri.Parse(uri);

            // Act
            byte[] result = dataUri.GetBinaryData();

            // Assert
            Assert.AreEqual(0, result.Length);
        }

        [TestMethod]
        public void GetBinaryData_NotBase64Encoded_ThrowsInvalidOperationException()
        {
            // Arrange
            string uri = "data:text/plain,Hello";
            DataUri dataUri = DataUri.Parse(uri);

            // Act
            Assert.Throws<InvalidOperationException>(dataUri.GetBinaryData);
        }

        #endregion

        #region EncodeImage Tests

        [TestMethod]
        [SupportedOSPlatform("windows")]
        public void EncodeImage_ValidImage_ReturnsDataUri()
        {
            // Arrange
            using Bitmap image = new Bitmap(1, 1);
            image.SetPixel(0, 0, Color.Red);

            // Act
            string result = DataUri.EncodeImage(image);

            // Assert
            Assert.IsTrue(result.StartsWith("data:image/jpeg;base64,"));
            Assert.IsTrue(result.Length > 30);

            // Verify it can be parsed back
            DataUri parsed = DataUri.Parse(result);
            Assert.AreEqual("image/jpeg", parsed.MediaType);
            Assert.IsTrue(parsed.IsBase64Encoded);
            using MemoryStream encodedImage = new(parsed.GetBinaryData());
            using Bitmap decoded = new(encodedImage);
            Assert.AreEqual(image.Width, decoded.Width);
            Assert.AreEqual(image.Height, decoded.Height);
            Color pixel = decoded.GetPixel(0, 0);
            Assert.IsTrue(pixel.R > 220 && pixel.G < 40 && pixel.B < 40,
                $"Expected a red JPEG pixel, got {pixel}.");
        }

        #endregion

        #region EncodeContent Tests

        [TestMethod]
        public void EncodeContent_PlainText_ReturnsEncodedUri()
        {
            // Arrange
            string text = "Hello World";
            MimeType mimeType = MimeType.TextPlain;

            // Act
            string result = DataUri.EncodeContent(text, mimeType);

            // Assert
            Assert.AreEqual("data:text/plain,Hello+World", result);
        }

        [TestMethod]
        public void EncodeContent_SpecialCharacters_UrlEncoded()
        {
            // Arrange
            string text = "Hello World & Special!";
            MimeType mimeType = MimeType.TextPlain;

            // Act
            string result = DataUri.EncodeContent(text, mimeType);

            // Assert
            Assert.AreEqual("data:text/plain,Hello+World+%26+Special!", result);
            Assert.AreEqual(text, System.Net.WebUtility.UrlDecode(result[(result.IndexOf(',') + 1)..]));
        }

        [TestMethod]
        public void EncodeContent_JsonContent_ReturnsEncodedUri()
        {
            // Arrange
            string json = "{\"key\":\"value\"}";
            MimeType mimeType = MimeType.ApplicationJson;

            // Act
            string result = DataUri.EncodeContent(json, mimeType);

            // Assert
            Assert.AreEqual("data:application/json,%7B%22key%22%3A%22value%22%7D", result);
            Assert.AreEqual(json, System.Net.WebUtility.UrlDecode(result[(result.IndexOf(',') + 1)..]));
        }

        #endregion

        #region EncodeData Tests

        [TestMethod]
        public void EncodeData_BinaryData_ReturnsBase64Uri()
        {
            // Arrange
            byte[] data = Encoding.UTF8.GetBytes("Hello World");
            MimeType mimeType = MimeType.ImagePng;

            // Act
            string result = DataUri.EncodeData(data, mimeType);

            // Assert
            Assert.IsTrue(result.StartsWith("data:image/png;base64,"));

            // Verify it can be parsed and decoded back
            DataUri parsed = DataUri.Parse(result);
            byte[] decoded = parsed.GetBinaryData();
            CollectionAssert.AreEqual(data, decoded);
        }

        [TestMethod]
        public void EncodeData_EmptyData_ReturnsValidUri()
        {
            // Arrange
            byte[] data = Array.Empty<byte>();
            MimeType mimeType = MimeType.ApplicationPdf;

            // Act
            string result = DataUri.EncodeData(data, mimeType);

            // Assert
            Assert.IsTrue(result.StartsWith("data:application/pdf;base64,"));
            Assert.AreEqual("data:application/pdf;base64,", result);
        }

        #endregion

        #region EncodeFile Tests

        [TestMethod]
        public async Task EncodeFileAsync_TextFile_ReturnsEncodedUri()
        {
            // Arrange
            string tempFile = Path.GetTempFileName();
            string newFile = Path.ChangeExtension(tempFile, ".txt");
            File.Move(tempFile, newFile);
            try
            {
                await File.WriteAllTextAsync(newFile, "Test Content");

                // Act
                string result = await DataUri.EncodeFileAsync(newFile);

                // Assert
                Assert.AreEqual("data:text/plain,Test+Content", result);
            }
            finally
            {
                if (File.Exists(newFile))
                    File.Delete(newFile);
            }
        }

        [TestMethod]
        public async Task EncodeFileAsync_UnsupportedFile_ThrowsArgumentException()
        {
            // Arrange
            string tempFile = Path.GetTempFileName();
            string newFile = Path.ChangeExtension(tempFile, ".ggpr");
            File.Move(tempFile, newFile);
            try
            {
                await File.WriteAllTextAsync(newFile, "Test Content");

                // Act
                await Assert.ThrowsAsync<ArgumentException>(async () => await DataUri.EncodeFileAsync(newFile));
            }
            finally
            {
                if (File.Exists(newFile))
                    File.Delete(newFile);
            }
        }

        [TestMethod]
        public async Task EncodeFileAsync_BinaryFile_ReturnsBase64Uri()
        {
            // Arrange
            string tempFile = Path.GetTempFileName();
            string newFile = Path.ChangeExtension(tempFile, ".png");
            File.Move(tempFile, newFile);
            try
            {
                byte[] testData = [0x89, 0x50, 0x4E, 0x47]; // PNG header
                await File.WriteAllBytesAsync(newFile, testData);

                // Act
                string result = await DataUri.EncodeFileAsync(newFile);

                // Assert
                Assert.IsTrue(result.StartsWith("data:image/png;base64,"));
                CollectionAssert.AreEqual(testData, DataUri.Parse(result).GetBinaryData());
            }
            finally
            {
                if (File.Exists(newFile))
                    File.Delete(newFile);
            }
        }

        [TestMethod]
        public async Task EncodeFileAsync_WithExplicitMimeType_UsesProvidedType()
        {
            // Arrange
            string tempFile = Path.GetTempFileName();
            try
            {
                await File.WriteAllTextAsync(tempFile, "Test");

                // Act - Force treating as binary even though it's a temp file
                string result = await DataUri.EncodeFileAsync(tempFile, MimeType.ApplicationPdf);

                // Assert
                Assert.IsTrue(result.StartsWith("data:application/pdf;base64,"));
                CollectionAssert.AreEqual("Test"u8.ToArray(), DataUri.Parse(result).GetBinaryData());
            }
            finally
            {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
        }

        [TestMethod]
        public void EncodeFile_SynchronousVersion_ReturnsEncodedUri()
        {
            // Arrange
            string tempFile = Path.GetTempFileName();
            string newFile = Path.ChangeExtension(tempFile, ".txt");
            File.Move(tempFile, newFile);
            try
            {
                File.WriteAllText(newFile, "Sync Test");

                // Act
                string result = DataUri.EncodeFile(newFile);

                // Assert
                Assert.AreEqual("data:text/plain,Sync+Test", result);
            }
            finally
            {
                if (File.Exists(newFile))
                    File.Delete(newFile);
            }
        }

        #endregion

        #region Edge Cases and Integration Tests

        [TestMethod]
        public void RoundTrip_TextContent_PreservesData()
        {
            // Arrange
            string originalText = "café 東京 😀 + % & ?";
            MimeType mimeType = MimeType.TextPlain;

            // Act
            string encoded = DataUri.EncodeContent(originalText, mimeType);
            DataUri parsed = DataUri.Parse(encoded);

            // Assert
            Assert.AreEqual(mimeType.Name, parsed.MediaType);
            Assert.IsFalse(parsed.IsBase64Encoded);
            Assert.AreEqual(originalText,
                System.Net.WebUtility.UrlDecode(encoded[(encoded.IndexOf(',') + 1)..]));
        }

        [TestMethod]
        public void RoundTrip_BinaryContent_PreservesData()
        {
            // Arrange
            byte[] originalData = [1, 2, 3, 4, 5, 255, 254, 253];
            MimeType mimeType = MimeType.ApplicationPdf;

            // Act
            string encoded = DataUri.EncodeData(originalData, mimeType);
            DataUri parsed = DataUri.Parse(encoded);
            byte[] decoded = parsed.GetBinaryData();

            // Assert
            Assert.AreEqual(mimeType.Name, parsed.MediaType);
            Assert.IsTrue(parsed.IsBase64Encoded);
            CollectionAssert.AreEqual(originalData, decoded);
        }

        [TestMethod]
        public void Parse_LargeBase64Data_Success()
        {
            // Arrange
            byte[] largeData = new byte[10000];
            Random.Shared.NextBytes(largeData);
            string base64 = Convert.ToBase64String(largeData);
            string uri = $"data:application/octet-stream;base64,{base64}";

            // Act
            DataUri parsed = DataUri.Parse(uri);
            byte[] decoded = parsed.GetBinaryData();

            // Assert
            Assert.AreEqual("application/octet-stream", parsed.MediaType);
            Assert.IsTrue(parsed.IsBase64Encoded);
            CollectionAssert.AreEqual(largeData, decoded);
        }

        [TestMethod]
        public void Parse_MultipleParameters_AllPreserved()
        {
            // Arrange
            string uri = "data:text/html;charset=utf-8;lang=en;version=5,<html></html>";

            // Act
            DataUri result = DataUri.Parse(uri);

            // Assert
            Assert.AreEqual(3, result.Parameters.Length);
            Assert.AreEqual("charset=utf-8", result.Parameters[0]);
            Assert.AreEqual("lang=en", result.Parameters[1]);
            Assert.AreEqual("version=5", result.Parameters[2]);
        }

        #endregion
    }
}
