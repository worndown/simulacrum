using System.Reflection;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Converters;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Integration.Tests
{
    internal class TestResources
    {
        public TestResources()
        {
            this.PdfDataContent = LoadEmbeddedContent("document.pdf");
            this.JpegDataContent = LoadEmbeddedContent("parrot.jpg");
            this.DocxDataContent = LoadEmbeddedWordDocumentAsTextContent("document.docx");
            this.XlsxDataContent = LoadEmbeddedSpreadSheetAsTextContent("spreadsheet.xlsx");
        }

        public DataContent DocxDataContent { get; }
        public DataContent PdfDataContent { get; }
        public DataContent JpegDataContent { get; }
        public List<DataContent> XlsxDataContent { get; }

        private static DataContent LoadEmbeddedContent(string filename)
        {
            MimeType mimeType = MimeType.FromFile(filename) ?? throw new FormatException($"Unsupported file content: {filename}");
            using (Stream resourceStream = GetEmbeddedResourceStream(filename))
            {
                using (MemoryStream memoryStream = new MemoryStream())
                {
                    resourceStream.CopyTo(memoryStream);
                    byte[] data = memoryStream.ToArray();
                    return new DataContent(data, mimeType.Name) { Name = filename };
                }
            }
        }

        private static DataContent LoadEmbeddedWordDocumentAsTextContent(string filename)
        {
            using (Stream resourceStream = GetEmbeddedResourceStream(filename))
            {
                string text = DocxToTextConverter.Convert(resourceStream);
                string dataUri = DataUri.EncodeContent(text, MimeType.TextPlain);
                return new DataContent(dataUri) { Name = filename };
            }
        }

        private static List<DataContent> LoadEmbeddedSpreadSheetAsTextContent(string filename)
        {
            List<DataContent> contents = new List<DataContent>();
            using (Stream resourceStream = GetEmbeddedResourceStream(filename))
            {
                List<Sheet> sheets = XlsxToCsvConverter.Convert(resourceStream);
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
                    contents.Add(new DataContent(dataUri) { Name = sheetName });
                }
            }

            return contents;
        }

        private static Stream GetEmbeddedResourceStream(string filename)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            string resourcePrefix = $"{typeof(TestResources).Namespace}.TestData";
            string resourceName = $"{resourcePrefix}.{filename}";
            return assembly.GetManifestResourceStream(resourceName) ?? throw new InvalidOperationException($"Embedded test resource '{resourceName}' was not found."); ;
        }
    }
}
