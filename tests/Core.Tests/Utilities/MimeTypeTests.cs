
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests.Utilities
{
    [TestClass]
    public class MimeTypeTests
    {
        #region Constructor Tests

        [TestMethod]
        public void Constructor_ValidParameters_CreatesInstance()
        {
            // Arrange & Act
            var mimeType = new MimeType("text/plain", ".txt", TypeFlags.Text);

            // Assert
            Assert.AreEqual("text/plain", mimeType.Name);
            Assert.AreEqual(".txt", mimeType.FileExtension);
            Assert.AreEqual(TypeFlags.Text, mimeType.TypeFlags);
            Assert.IsFalse(mimeType.IsEmpty);
        }

        [TestMethod]
        public void Constructor_EmptyTypeName_ThrowsArgumentException()
        {
            // Arrange & Act & Assert
            Assert.Throws<ArgumentException>(() => new MimeType(string.Empty, ".txt", TypeFlags.Text));
        }

        [TestMethod]
        public void Constructor_NullTypeName_ThrowsArgumentException()
        {
            // Arrange & Act & Assert
            Assert.Throws<ArgumentException>(() => new MimeType(null!, ".txt", TypeFlags.Text));
        }

        [TestMethod]
        public void Constructor_EmptyFileExtension_ThrowsArgumentException()
        {
            // Arrange & Act & Assert
            Assert.Throws<ArgumentException>(() => new MimeType("text/plain", string.Empty, TypeFlags.Text));
        }

        [TestMethod]
        public void Constructor_NullFileExtension_ThrowsArgumentException()
        {
            // Arrange & Act & Assert
            Assert.Throws<ArgumentException>(() => new MimeType("text/plain", null!, TypeFlags.Text));
        }

        #endregion

        #region Empty Tests

        [TestMethod]
        public void Empty_HasEmptyProperties()
        {
            // Arrange & Act
            var empty = MimeType.Empty;

            // Assert
            Assert.AreEqual(string.Empty, empty.Name);
            Assert.AreEqual(string.Empty, empty.FileExtension);
            Assert.AreEqual(TypeFlags.None, empty.TypeFlags);
            Assert.IsTrue(empty.IsEmpty);
        }

        #endregion

        #region Equality Tests

        [TestMethod]
        public void Equals_SameInstance_ReturnsTrue()
        {
            // Arrange
            var mimeType = MimeType.TextPlain;

            // Act & Assert
            Assert.IsTrue(mimeType.Equals(mimeType));
        }

        [TestMethod]
        public void Equals_SameTypeName_ReturnsTrue()
        {
            // Arrange
            var mimeType1 = new MimeType("text/plain", ".txt", TypeFlags.Text);
            var mimeType2 = new MimeType("text/plain", ".txt", TypeFlags.Text);

            // Act & Assert
            Assert.IsTrue(mimeType1.Equals(mimeType2));
        }

        [TestMethod]
        public void Equals_CaseInsensitiveTypeName_ReturnsTrue()
        {
            // Arrange
            var mimeType1 = new MimeType("text/plain", ".txt", TypeFlags.Text);
            var mimeType2 = new MimeType("TEXT/PLAIN", ".txt", TypeFlags.Text);

            // Act & Assert
            Assert.IsTrue(mimeType1.Equals(mimeType2));
        }

        [TestMethod]
        public void Equals_DifferentTypeName_ReturnsFalse()
        {
            // Arrange
            var mimeType1 = MimeType.TextPlain;
            var mimeType2 = MimeType.TextHtml;

            // Act & Assert
            Assert.IsFalse(mimeType1.Equals(mimeType2));
        }

        [TestMethod]
        public void Equals_Null_ReturnsFalse()
        {
            // Arrange
            var mimeType = MimeType.TextPlain;

            // Act & Assert
            Assert.IsFalse(mimeType.Equals(null));
        }

        [TestMethod]
        public void EqualsObject_SameMimeType_ReturnsTrue()
        {
            // Arrange
            object mimeType1 = new MimeType("text/plain", ".txt", TypeFlags.Text);
            object mimeType2 = new MimeType("text/plain", ".txt", TypeFlags.Text);

            // Act & Assert
            Assert.IsTrue(mimeType1.Equals(mimeType2));
        }

        [TestMethod]
        public void EqualsObject_NonMimeTypeObject_ReturnsFalse()
        {
            // Arrange
            var mimeType = MimeType.TextPlain;
            object otherObject = "text/plain";

            // Act & Assert
            Assert.IsFalse(mimeType.Equals(otherObject));
        }

        #endregion

        #region GetHashCode Tests

        [TestMethod]
        public void GetHashCode_SameTypeName_ReturnsSameHashCode()
        {
            // Arrange
            var mimeType1 = new MimeType("text/plain", ".txt", TypeFlags.Text);
            var mimeType2 = new MimeType("text/plain", ".txt", TypeFlags.Text);

            // Act & Assert
            Assert.AreEqual(mimeType1.GetHashCode(), mimeType2.GetHashCode());
        }

        [TestMethod]
        public void GetHashCode_CaseInsensitive_ReturnsSameHashCode()
        {
            // Arrange
            var mimeType1 = new MimeType("text/plain", ".txt", TypeFlags.Text);
            var mimeType2 = new MimeType("TEXT/PLAIN", ".txt", TypeFlags.Text);

            // Act & Assert
            Assert.AreEqual(mimeType1.GetHashCode(), mimeType2.GetHashCode());
        }

        #endregion

        #region CompareTo Tests

        [TestMethod]
        public void CompareTo_SameTypeName_ReturnsZero()
        {
            // Arrange
            var mimeType1 = new MimeType("text/plain", ".txt", TypeFlags.Text);
            var mimeType2 = new MimeType("text/plain", ".txt", TypeFlags.Text);

            // Act
            var result = mimeType1.CompareTo(mimeType2);

            // Assert
            Assert.AreEqual(0, result);
        }

        [TestMethod]
        public void CompareTo_LesserTypeName_ReturnsNegative()
        {
            // Arrange
            var mimeType1 = MimeType.ApplicationJson; // "application/json"
            var mimeType2 = MimeType.TextPlain; // "text/plain"

            // Act
            var result = mimeType1.CompareTo(mimeType2);

            // Assert
            Assert.IsTrue(result < 0);
        }

        [TestMethod]
        public void CompareTo_GreaterTypeName_ReturnsPositive()
        {
            // Arrange
            var mimeType1 = MimeType.TextPlain; // "text/plain"
            var mimeType2 = MimeType.ApplicationJson; // "application/json"

            // Act
            var result = mimeType1.CompareTo(mimeType2);

            // Assert
            Assert.IsTrue(result > 0);
        }

        [TestMethod]
        public void CompareTo_Null_ReturnsPositive()
        {
            // Arrange
            var mimeType = MimeType.TextPlain;

            // Act
            var result = mimeType.CompareTo(null);

            // Assert
            Assert.AreEqual(1, result);
        }

        [TestMethod]
        public void CompareTo_CaseInsensitive_ReturnsZero()
        {
            // Arrange
            var mimeType1 = new MimeType("text/plain", ".txt", TypeFlags.Text);
            var mimeType2 = new MimeType("TEXT/PLAIN", ".txt", TypeFlags.Text);

            // Act
            var result = mimeType1.CompareTo(mimeType2);

            // Assert
            Assert.AreEqual(0, result);
        }

        #endregion

        #region ToString Tests

        [TestMethod]
        public void ToString_ReturnsTypeName()
        {
            // Arrange
            var mimeType = new MimeType("text/plain", ".txt", TypeFlags.Text);

            // Act
            var result = mimeType.ToString();

            // Assert
            Assert.AreEqual("text/plain", result);
        }

        #endregion

        #region FromExtension Tests

        [TestMethod]
        public void FromExtension_KnownExtension_ReturnsMimeType()
        {
            // Act
            var result = MimeType.FromExtension(".txt");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextPlain, result);
        }

        [TestMethod]
        public void FromExtension_CaseInsensitive_ReturnsMimeType()
        {
            // Act
            var result = MimeType.FromExtension(".TXT");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextPlain, result);
        }

        [TestMethod]
        public void FromExtension_UnknownExtension_ReturnsNull()
        {
            // Act
            var result = MimeType.FromExtension(".unknown");

            // Assert
            Assert.IsNull(result);
        }

        [TestMethod]
        public void FromExtension_AlternateExtension_ReturnsMimeType()
        {
            // Act - .htm should map to TextHtml
            var result = MimeType.FromExtension(".htm");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextHtml, result);
        }

        [TestMethod]
        public void FromExtension_JpegVariant_ReturnsMimeType()
        {
            // Act - .jpeg should map to ImageJpeg
            var result = MimeType.FromExtension(".jpeg");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.ImageJpeg, result);
        }

        #endregion

        #region FromFile Tests

        [TestMethod]
        public void FromFile_KnownExtension_ReturnsMimeType()
        {
            // Act
            var result = MimeType.FromFile("document.txt");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextPlain, result);
        }

        [TestMethod]
        public void FromFile_WithPath_ReturnsMimeType()
        {
            // Act
            var result = MimeType.FromFile(@"C:\path\to\document.json");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.ApplicationJson, result);
        }

        [TestMethod]
        public void FromFile_UnknownExtension_ReturnsNull()
        {
            // Act
            var result = MimeType.FromFile("file.unknown");

            // Assert
            Assert.IsNull(result);
        }

        [TestMethod]
        public void FromFile_NoExtension_ReturnsNull()
        {
            // Act
            var result = MimeType.FromFile("filenamewithoutextension");

            // Assert
            Assert.IsNull(result);
        }

        #endregion

        #region Parse Tests

        [TestMethod]
        public void Parse_KnownContentType_ReturnsMimeType()
        {
            // Act
            var result = MimeType.Parse("text/plain");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextPlain, result);
        }

        [TestMethod]
        public void Parse_CaseInsensitive_ReturnsMimeType()
        {
            // Act
            var result = MimeType.Parse("TEXT/PLAIN");

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(MimeType.TextPlain, result);
        }

        [TestMethod]
        public void Parse_UnknownContentType_ReturnsNull()
        {
            // Act
            var result = MimeType.Parse("unknown/type");

            // Assert
            Assert.IsNull(result);
        }

        [TestMethod]
        public void Parse_Null_ReturnsNull()
        {
            // Act
            var result = MimeType.Parse(null);

            // Assert
            Assert.IsNull(result);
        }

        #endregion

        #region Static MimeType Tests

        [TestMethod]
        public void StaticMimeTypes_HaveCorrectProperties()
        {
            // Assert Application types
            Assert.AreEqual("application/zip", MimeType.ApplicationZip.Name);
            Assert.AreEqual(".zip", MimeType.ApplicationZip.FileExtension);
            Assert.AreEqual(TypeFlags.Binary, MimeType.ApplicationZip.TypeFlags);

            Assert.AreEqual("application/json", MimeType.ApplicationJson.Name);
            Assert.AreEqual(".json", MimeType.ApplicationJson.FileExtension);
            Assert.AreEqual(TypeFlags.Text, MimeType.ApplicationJson.TypeFlags);

            // Assert Text types
            Assert.AreEqual("text/plain", MimeType.TextPlain.Name);
            Assert.AreEqual(".txt", MimeType.TextPlain.FileExtension);
            Assert.AreEqual(TypeFlags.Text, MimeType.TextPlain.TypeFlags);

            Assert.AreEqual("text/html", MimeType.TextHtml.Name);
            Assert.AreEqual(".html", MimeType.TextHtml.FileExtension);
            Assert.AreEqual(TypeFlags.Text, MimeType.TextHtml.TypeFlags);

            // Assert Image types
            Assert.AreEqual("image/png", MimeType.ImagePng.Name);
            Assert.AreEqual(".png", MimeType.ImagePng.FileExtension);
            Assert.AreEqual(TypeFlags.Binary | TypeFlags.Image, MimeType.ImagePng.TypeFlags);

            Assert.AreEqual("image/jpeg", MimeType.ImageJpeg.Name);
            Assert.AreEqual(".jpg", MimeType.ImageJpeg.FileExtension);
            Assert.AreEqual(TypeFlags.Binary | TypeFlags.Image, MimeType.ImageJpeg.TypeFlags);

            // Assert Video types
            Assert.AreEqual("video/mp4", MimeType.VideoMp4.Name);
            Assert.AreEqual(".mp4", MimeType.VideoMp4.FileExtension);
            Assert.AreEqual(TypeFlags.Binary | TypeFlags.Video, MimeType.VideoMp4.TypeFlags);

            // Assert Audio types
            Assert.AreEqual("audio/mpeg", MimeType.AudioMpeg.Name);
            Assert.AreEqual(".mp3", MimeType.AudioMpeg.FileExtension);
            Assert.AreEqual(TypeFlags.Binary | TypeFlags.Audio, MimeType.AudioMpeg.TypeFlags);

            // Assert Office types
            Assert.AreEqual("application/msword", MimeType.ApplicationMsWord.Name);
            Assert.AreEqual(".doc", MimeType.ApplicationMsWord.FileExtension);
            Assert.AreEqual(TypeFlags.Binary | TypeFlags.Office, MimeType.ApplicationMsWord.TypeFlags);

            Assert.AreEqual("application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                MimeType.ApplicationOfficeDocument.Name);
            Assert.AreEqual(".docx", MimeType.ApplicationOfficeDocument.FileExtension);
            Assert.AreEqual(TypeFlags.Binary | TypeFlags.Office, MimeType.ApplicationOfficeDocument.TypeFlags);
        }

        #endregion

        #region TypeFlags Tests

        [TestMethod]
        public void TypeFlags_CombinedFlags_WorkCorrectly()
        {
            // Arrange
            var mimeType = MimeType.ImagePng;

            // Assert
            Assert.IsTrue(mimeType.TypeFlags.HasFlag(TypeFlags.Binary));
            Assert.IsTrue(mimeType.TypeFlags.HasFlag(TypeFlags.Image));
            Assert.IsFalse(mimeType.TypeFlags.HasFlag(TypeFlags.Text));
            Assert.IsFalse(mimeType.TypeFlags.HasFlag(TypeFlags.Video));
        }

        [TestMethod]
        public void TypeFlags_OfficeDocuments_HaveCorrectFlags()
        {
            // Assert
            Assert.IsTrue(MimeType.ApplicationMsWord.TypeFlags.HasFlag(TypeFlags.Binary));
            Assert.IsTrue(MimeType.ApplicationMsWord.TypeFlags.HasFlag(TypeFlags.Office));

            Assert.IsTrue(MimeType.ApplicationOfficeDocument.TypeFlags.HasFlag(TypeFlags.Binary));
            Assert.IsTrue(MimeType.ApplicationOfficeDocument.TypeFlags.HasFlag(TypeFlags.Office));
        }

        #endregion

        #region Integration Tests

        [TestMethod]
        public void Integration_RoundTrip_FromExtensionAndParse()
        {
            // Arrange
            var extension = ".json";

            // Act
            var fromExtension = MimeType.FromExtension(extension);
            var fromParse = MimeType.Parse("application/json");

            // Assert
            Assert.IsNotNull(fromExtension);
            Assert.IsNotNull(fromParse);
            Assert.AreEqual(fromExtension, fromParse);
        }

        [TestMethod]
        public void Integration_MultipleExtensionsToSameType()
        {
            // Act
            var html1 = MimeType.FromExtension(".html");
            var html2 = MimeType.FromExtension(".htm");

            // Assert
            Assert.IsNotNull(html1);
            Assert.IsNotNull(html2);
            Assert.AreEqual(html1, html2);
            Assert.AreEqual(MimeType.TextHtml, html1);
            Assert.AreEqual(MimeType.TextHtml, html2);
        }

        #endregion
    }
}