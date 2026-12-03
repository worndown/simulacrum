namespace Simulacrum.AI.Utilities
{
    /// <summary>
    /// Media (MIME) type.
    /// </summary>
    public class MimeType : IEquatable<MimeType>, IComparable<MimeType>
    {
        /// <summary>
        /// Prevent default instance of the MimeType class from being created.
        /// </summary>
        private MimeType()
        {
            this.Name = string.Empty;
            this.FileExtension = string.Empty;
            this.TypeFlags = TypeFlags.None;
        }

        /// <summary>
        /// Initializes a new instance of the MimeType class.
        /// </summary>
        /// <param name="typeName">Media type name.</param>
        /// <param name="fileExtension">File extension.</param>
        /// <param name="typeFlags">Type flags.</param>
        public MimeType(string typeName, string fileExtension, TypeFlags typeFlags)
        {
            if (string.IsNullOrEmpty(typeName))
            {
                throw new ArgumentException("MIME type cannot be empty.", nameof(typeName));
            }

            if (string.IsNullOrEmpty(fileExtension))
            {
                throw new ArgumentException("File extension cannot be empty.", nameof(fileExtension));
            }

            this.Name = typeName;
            this.FileExtension = fileExtension;
            this.TypeFlags = typeFlags;
        }

        /// <summary>
        /// Gets empty MimeType instance.
        /// </summary>
        public static readonly MimeType Empty = new MimeType();

        /// <summary>
        /// Gets media type name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets file extension.
        /// </summary>
        public string FileExtension { get; }

        /// <summary>
        /// Gets media type flags.
        /// </summary>
        public TypeFlags TypeFlags { get; }

        /// <summary>
        /// Gets value indicating whether instance is empty.
        /// </summary>
        public bool IsEmpty => this.Equals(Empty);

        /// <summary>
        /// Compares this instance to other instance.
        /// </summary>
        /// <param name="other">The other instance.</param>
        /// <returns>Comparison result.</returns>
        public int CompareTo(MimeType? other)
        {
            return other is null
                ? 1
                : string.Compare(this.Name, other.Name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Checks if this instance equals to another.
        /// </summary>
        /// <param name="other">The other instance.</param>
        /// <returns>true if instances are equal; otherwise false.</returns>
        public bool Equals(MimeType? other)
        {
            return other != null && string.Equals(this.Name, other.Name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Checks if this instance equals to another object.
        /// </summary>
        /// <param name="obj">Another object.</param>
        /// <returns>true if instances are equal; otherwise false.</returns>
        public override bool Equals(object? obj)
        {
            return this.Equals(obj as MimeType);
        }

        /// <summary>
        /// Returns string representation of this object.
        /// </summary>
        /// <returns>String representation of this object.</returns>
        public override string ToString()
        {
            return this.Name;
        }

        /// <summary>
        /// Gets hash code.
        /// </summary>
        /// <returns>Hash code.</returns>
        public override int GetHashCode()
        {
            return this.Name.ToLower().GetHashCode();
        }

        /// <summary>
        /// Returns MIME type for the specified extension.
        /// </summary>
        /// <param name="extension">File extension.</param>
        /// <returns>MIME type or null if not known.</returns>
        public static MimeType? FromExtension(string extension)
        {
            return ExtToTypeMap.GetValueOrDefault(extension);
        }

        /// <summary>
        /// Determines file's MIME type by examining file extension.
        /// </summary>
        /// <param name="filename">Name of the file.</param>
        /// <returns>MIME type or null if not known.</returns>
        public static MimeType? FromFile(string filename)
        {
            return FromExtension(Path.GetExtension(filename));
        }

        /// <summary>
        /// Resolves content type.
        /// </summary>
        /// <param name="contentType">Content type.</param>
        /// <returns>MIME type or null if not known.</returns>
        public static MimeType? Parse(string? contentType)
        {
            return contentType is null ? null : KnownTypes.Find(x => x.Name.Equals(contentType, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The MIME type for ZIP archives.
        /// </summary>
        public static readonly MimeType ApplicationZip = new MimeType("application/zip", ".zip", TypeFlags.Binary);

        /// <summary>
        /// The MIME type for gzip compressed files.
        /// </summary>
        public static readonly MimeType ApplicationGzip = new MimeType("application/gzip", ".gz", TypeFlags.Binary);

        /// <summary>
        /// The MIME type for JSON text.
        /// </summary>
        public static readonly MimeType ApplicationJson = new MimeType("application/json", ".json", TypeFlags.Text);

        /// <summary>
        /// The MIME type for PDF documents.
        /// </summary>
        public static readonly MimeType ApplicationPdf = new MimeType("application/pdf", ".pdf", TypeFlags.Binary);

        /// <summary>
        /// The MIME type for Word documents in the legacy .doc format.
        /// </summary>
        public static readonly MimeType ApplicationMsWord = new MimeType("application/msword", ".doc", TypeFlags.Binary | TypeFlags.Office);

        /// <summary>
        /// The MIME type for Excel workbooks in the legacy .xls format.
        /// </summary>
        public static readonly MimeType ApplicationMsExcel = new MimeType("application/vnd.ms-excel", ".xls", TypeFlags.Binary | TypeFlags.Office);

        /// <summary>
        /// The MIME type for PowerPoint presentations in the legacy .pps format.
        /// </summary>
        public static readonly MimeType ApplicationMsPowerpoint = new MimeType("application/vnd.ms-powerpoint", ".pps", TypeFlags.Binary | TypeFlags.Office);

        /// <summary>
        /// The MIME type for Word documents in the .docx format.
        /// </summary>
        public static readonly MimeType ApplicationOfficeDocument = new MimeType("application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx", TypeFlags.Binary | TypeFlags.Office);

        /// <summary>
        /// The MIME type for Excel workbooks in the .xlsx format.
        /// </summary>
        public static readonly MimeType ApplicationOfficeSheet = new MimeType("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx", TypeFlags.Binary | TypeFlags.Office);

        /// <summary>
        /// The MIME type for PowerPoint presentations in the .pptx format.
        /// </summary>
        public static readonly MimeType ApplicationOfficePresentation = new MimeType("application/vnd.openxmlformats-officedocument.presentationml.presentation", ".pptx", TypeFlags.Binary | TypeFlags.Office);

        /// <summary>
        /// The MIME type for JavaScript text.
        /// </summary>
        public static readonly MimeType TextJavaScript = new MimeType("text/javascript", ".js", TypeFlags.Text);

        /// <summary>
        /// The MIME type for plain text.
        /// </summary>
        public static readonly MimeType TextPlain = new MimeType("text/plain", ".txt", TypeFlags.Text);

        /// <summary>
        /// The MIME type for HTML text.
        /// </summary>
        public static readonly MimeType TextHtml = new MimeType("text/html", ".html", TypeFlags.Text);

        /// <summary>
        /// The MIME type for comma-separated values.
        /// </summary>
        public static readonly MimeType TextCsv = new MimeType("text/csv", ".csv", TypeFlags.Text);

        /// <summary>
        /// The MIME type for CSS text.
        /// </summary>
        public static readonly MimeType TextCss = new MimeType("text/css", ".css", TypeFlags.Text);

        /// <summary>
        /// The MIME type for Markdown text.
        /// </summary>
        public static readonly MimeType TextMarkdown = new MimeType("text/markdown", ".md", TypeFlags.Text);

        /// <summary>
        /// The MIME type for animated PNG images.
        /// </summary>
        public static readonly MimeType ImageApng = new MimeType("image/apng", ".apng", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for AVIF images.
        /// </summary>
        public static readonly MimeType ImageAvif = new MimeType("image/avif", ".avif", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for BMP images.
        /// </summary>
        public static readonly MimeType ImageBmp = new MimeType("image/bmp", ".bmp", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for GIF images.
        /// </summary>
        public static readonly MimeType ImageGif = new MimeType("image/gif", ".gif", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for icon images.
        /// </summary>
        public static readonly MimeType ImageIco = new MimeType("image/vnd.microsoft.icon", ".ico", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for JPEG images.
        /// </summary>
        public static readonly MimeType ImageJpeg = new MimeType("image/jpeg", ".jpg", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for PNG images.
        /// </summary>
        public static readonly MimeType ImagePng = new MimeType("image/png", ".png", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for SVG images.
        /// </summary>
        public static readonly MimeType ImageSvg = new MimeType("image/svg+xml", ".svg", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for TIFF images.
        /// </summary>
        public static readonly MimeType ImageTiff = new MimeType("image/tiff", ".tiff", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for WebP images.
        /// </summary>
        public static readonly MimeType ImageWebp = new MimeType("image/webp", ".webp", TypeFlags.Binary | TypeFlags.Image);

        /// <summary>
        /// The MIME type for MP4 video.
        /// </summary>
        public static readonly MimeType VideoMp4 = new MimeType("video/mp4", ".mp4", TypeFlags.Binary | TypeFlags.Video);

        /// <summary>
        /// The MIME type for MPEG video.
        /// </summary>
        public static readonly MimeType VideoMpeg = new MimeType("video/mpeg", ".mpeg", TypeFlags.Binary | TypeFlags.Video);

        /// <summary>
        /// The MIME type for MPEG audio files with the .mp3 extension.
        /// </summary>
        public static readonly MimeType AudioMpeg = new MimeType("audio/mpeg", ".mp3", TypeFlags.Binary | TypeFlags.Audio);

        /// <summary>
        /// Maps file extension to MIME type.
        /// </summary>
        private static readonly Dictionary<string, MimeType> ExtToTypeMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { ApplicationZip.FileExtension, ApplicationZip },
            { ApplicationGzip.FileExtension, ApplicationGzip },
            { ApplicationJson.FileExtension, ApplicationJson },
            { ApplicationPdf.FileExtension, ApplicationPdf },
            { ApplicationMsWord.FileExtension, ApplicationMsWord },
            { ApplicationMsExcel.FileExtension, ApplicationMsExcel },
            { ApplicationMsPowerpoint.FileExtension, ApplicationMsPowerpoint },
            { ApplicationOfficeDocument.FileExtension, ApplicationOfficeDocument },
            { ApplicationOfficeSheet.FileExtension, ApplicationOfficeSheet },
            { ApplicationOfficePresentation.FileExtension, ApplicationOfficePresentation },
            { TextJavaScript.FileExtension, TextJavaScript },
            { TextPlain.FileExtension, TextPlain },
            { TextHtml.FileExtension, TextHtml },
            { ".htm", TextHtml },
            { TextCsv.FileExtension, TextCsv },
            { TextCss.FileExtension, TextCss },
            { TextMarkdown.FileExtension, TextMarkdown },
            { ImageApng.FileExtension, ImageApng },
            { ImageAvif.FileExtension, ImageAvif },
            { ImageBmp.FileExtension, ImageBmp },
            { ImageGif.FileExtension, ImageGif },
            { ImageIco.FileExtension, ImageIco },
            { ImageJpeg.FileExtension, ImageJpeg },
            { ".jpeg", ImageJpeg },
            { ImagePng.FileExtension, ImagePng },
            { ImageSvg.FileExtension, ImageSvg },
            { ImageTiff.FileExtension, ImageTiff },
            { ".tif", ImageTiff },
            { ImageWebp.FileExtension, ImageWebp },
            { VideoMp4.FileExtension, VideoMp4 },
            { VideoMpeg.FileExtension, VideoMpeg },
            { AudioMpeg.FileExtension, AudioMpeg }
        };

        /// <summary>
        /// Supported/known content types.
        /// </summary>
        private static readonly List<MimeType> KnownTypes =
        [
            ApplicationZip,
            ApplicationGzip,
            ApplicationJson,
            ApplicationPdf,

            ApplicationMsWord,
            ApplicationMsExcel,
            ApplicationMsPowerpoint,
            ApplicationOfficeDocument,
            ApplicationOfficeSheet,
            ApplicationOfficePresentation,

            TextJavaScript,
            TextPlain,
            TextHtml,
            TextCsv,
            TextCss,
            TextMarkdown,
            ImageApng,
            ImageAvif,
            ImageBmp,
            ImageGif,
            ImageIco,
            ImageJpeg,
            ImagePng,
            ImageSvg,
            ImageTiff,
            ImageWebp,
            VideoMp4,
            VideoMpeg,
            AudioMpeg
        ];
    }

    /// <summary>
    /// Flags indicating MIME type categories.
    /// </summary>
    [Flags]
    public enum TypeFlags
    {
        /// <summary>
        /// No specific type.
        /// </summary>
        None = 0,
        
        /// <summary>
        /// Text-based content.
        /// </summary>
        Text = 1,
        
        /// <summary>
        /// Binary content.
        /// </summary>
        Binary = 2,
    
        /// <summary>
        /// Image content.
        /// </summary>
        Image = 4,
      
        /// <summary>
        /// Video content.
        /// </summary>
        Video = 8,
        
        /// <summary>
        /// Audio content.
        /// </summary>
        Audio = 16,
        
        /// <summary>
        /// Microsoft Office document.
        /// </summary>
        Office = 32
    }
}
