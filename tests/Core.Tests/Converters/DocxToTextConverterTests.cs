using System.Reflection;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Simulacrum.AI.Converters;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace Simulacrum.AI.Tests.Converters
{
    /// <summary>
    /// Unit tests for the DocxToTextConverter class.
    /// </summary>
    [TestClass]
    public sealed class DocxToTextConverterTests
    {
        private static readonly MethodInfo ConvertMethod = typeof(DocxToTextConverter)
            .GetMethod("Convert", BindingFlags.NonPublic | BindingFlags.Static, [typeof(WordprocessingDocument)])!;

        #region Basic Conversion Tests

        [TestMethod]
        public void Convert_WithFilePath_ReturnsText()
        {
            // Arrange
            string tempPath = Path.ChangeExtension(Path.GetTempFileName(), ".docx");
            try
            {
                CreateSimpleDocument(tempPath, "Hello World");

                // Act
                string result = DocxToTextConverter.Convert(tempPath);

                // Assert
                Assert.IsTrue(result.Contains("Hello World"));
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        [TestMethod]
        public void Convert_WithStream_ReturnsText()
        {
            // Arrange
            using var stream = new MemoryStream();
            CreateSimpleDocument(stream, "Stream Test");
            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("Stream Test"));
        }

        [TestMethod]
        public void Convert_EmptyDocument_ReturnsEmptyString()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body());
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Empty, result);
        }

        [TestMethod]
        public void Convert_DocumentWithoutBody_ReturnsEmptyString()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document();
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Empty, result);
        }

        #endregion

        #region Paragraph Tests

        [TestMethod]
        public void Convert_MultipleParagraphs_ReturnsSeparateLines()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    new Paragraph(new Run(new Text("First paragraph"))),
                    new Paragraph(new Run(new Text("Second paragraph"))),
                    new Paragraph(new Run(new Text("Third paragraph")))
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Join(Environment.NewLine,
                "First paragraph", "Second paragraph", "Third paragraph", ""), result);
        }

        [TestMethod]
        public void Convert_ParagraphWithLineBreak_IncludesLineBreak()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    new Paragraph(new Run(
                        new Text("Line 1"),
                        new Break(),
                        new Text("Line 2")
                    ))
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("Line 1" + Environment.NewLine + "Line 2"));
        }

        [TestMethod]
        public void Convert_ParagraphWithTab_IncludesTab()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    new Paragraph(new Run(
                        new Text("Before"),
                        new TabChar(),
                        new Text("After")
                    ))
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("Before\tAfter"));
        }

        #endregion

        #region Numbered List Tests

        [TestMethod]
        public void Convert_SimpleNumberedList_ReturnsNumberedItems()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                CreateNumberingPart(mainPart, out int numId);

                mainPart.Document = new Document(new Body(
                    CreateNumberedParagraph("First item", numId, 0),
                    CreateNumberedParagraph("Second item", numId, 0),
                    CreateNumberedParagraph("Third item", numId, 0)
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Join(Environment.NewLine,
                "1. First item", "2. Second item", "3. Third item", ""), result);
        }

        [TestMethod]
        public void Convert_NestedNumberedList_ReturnsIndentedItems()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                CreateNumberingPart(mainPart, out int numId);

                mainPart.Document = new Document(new Body(
                    CreateNumberedParagraph("Level 1 Item 1", numId, 0),
                    CreateNumberedParagraph("Level 2 Item 1", numId, 1),
                    CreateNumberedParagraph("Level 2 Item 2", numId, 1),
                    CreateNumberedParagraph("Level 1 Item 2", numId, 0)
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Join(Environment.NewLine,
                "1. Level 1 Item 1", "  a. Level 2 Item 1",
                "  b. Level 2 Item 2", "2. Level 1 Item 2", ""), result);
        }

        [TestMethod]
        public void Convert_BulletList_ReturnsBulletedItems()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                CreateBulletNumberingPart(mainPart, out int numId);

                mainPart.Document = new Document(new Body(
                    CreateNumberedParagraph("Bullet item 1", numId, 0),
                    CreateNumberedParagraph("Bullet item 2", numId, 0),
                    CreateNumberedParagraph("Bullet item 3", numId, 0)
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Join(Environment.NewLine,
                "• Bullet item 1", "• Bullet item 2", "• Bullet item 3", ""), result);
        }

        #endregion

        #region Table Tests

        [TestMethod]
        public void Convert_SimpleTable_ReturnsMarkdownTable()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    CreateTable(
                        new[] { "Header 1", "Header 2" },
                        new[] { "Row 1 Col 1", "Row 1 Col 2" },
                        new[] { "Row 2 Col 1", "Row 2 Col 2" }
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Join(Environment.NewLine,
                "| Header 1 | Header 2 |", "| Row 1 Col 1 | Row 1 Col 2 |",
                "| Row 2 Col 1 | Row 2 Col 2 |", ""), result);
        }

        [TestMethod]
        public void Convert_TableWithEmptyCells_PreservesStructure()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    CreateTable(
                        new[] { "A", "", "C" },
                        new[] { "", "B", "" }
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual(string.Join(Environment.NewLine, "| A |  | C |", "|  | B |  |", ""), result);
        }

        [TestMethod]
        public void Convert_NestedTable_ReturnsContent()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();

                // Create inner table
                Table innerTable = CreateTable(new[] { "Inner1", "Inner2" });

                // Create outer table with nested table
                Table outerTable = new Table(
                    new TableRow(
                        new TableCell(new Paragraph(new Run(new Text("Outer Cell 1")))),
                        new TableCell(innerTable)
                    )
                );

                mainPart.Document = new Document(new Body(outerTable));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("Outer Cell 1"));
            Assert.IsTrue(result.Contains("Inner1"));
            Assert.IsTrue(result.Contains("Inner2"));
        }

        #endregion

        #region Hyperlink Tests

        [TestMethod]
        public void Convert_ExternalHyperlink_ReturnsMarkdownLink()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                var hyperlinkRel = mainPart.AddHyperlinkRelationship(new Uri("https://example.com"), true);

                mainPart.Document = new Document(new Body(
                    new Paragraph(
                        new Hyperlink(new Run(new Text("Click here"))) { Id = hyperlinkRel.Id }
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual("[Click here](https://example.com/)" + Environment.NewLine, result);
        }

        [TestMethod]
        public void Convert_InternalHyperlink_ReturnsAnchorLink()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    new Paragraph(
                        new Hyperlink(new Run(new Text("Go to bookmark"))) { Anchor = "bookmark1" }
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual("[Go to bookmark](#bookmark1)" + Environment.NewLine, result);
        }

        [TestMethod]
        [DataRow("[Text] with brackets", @"\[Text\] with brackets")]
        [DataRow(@"a\b", @"a\\b")]
        [DataRow(@"\[Text]", @"\\\[Text\]")]
        public void Convert_HyperlinkWithSpecialCharacters_EscapesCharacters(string label, string escapedLabel)
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                var hyperlinkRel = mainPart.AddHyperlinkRelationship(new Uri("https://example.com"), true);

                mainPart.Document = new Document(new Body(
                    new Paragraph(
                        new Hyperlink(new Run(new Text(label))) { Id = hyperlinkRel.Id }
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual($"[{escapedLabel}](https://example.com/)" + Environment.NewLine, result);
        }

        [TestMethod]
        public void Convert_SimpleFieldHyperlink_ReturnsMarkdownLink()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    new Paragraph(
                        new SimpleField(
                                new Run(new Text("Field Link"))
                            )
                            { Instruction = " HYPERLINK \"https://test.com\" " }
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual("[Field Link](https://test.com)" + Environment.NewLine, result);
        }

        #endregion

        #region Image Tests

        [TestMethod]
        public void Convert_ImageWithAltText_ReturnsImagePlaceholder()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                Drawing drawing = CreateDrawingWithAltText("Test Image");

                mainPart.Document = new Document(new Body(
                    new Paragraph(new Run(drawing))
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("[Image: Test Image]"));
        }

        [TestMethod]
        public void Convert_ImageWithoutAltText_ReturnsGenericPlaceholder()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                Drawing drawing = CreateDrawingWithAltText(null);

                mainPart.Document = new Document(new Body(
                    new Paragraph(new Run(drawing))
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("[Image:"));
        }

        #endregion

        #region Content Control Tests

        [TestMethod]
        public void Convert_SdtRun_ExtractsText()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    new Paragraph(
                        new SdtRun(
                            new SdtProperties(),
                            new SdtContentRun(
                                new Run(new Text("Content control text"))
                            )
                        )
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("Content control text"));
        }

        #endregion

        #region Indentation Tests

        [TestMethod]
        public void Convert_ParagraphWithIndentation_ReturnsIndentedText()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                mainPart.Document = new Document(new Body(
                    new Paragraph(
                        new ParagraphProperties(
                            new Indentation { Left = "720" } // 720 twips = 0.5 inch = 1 tab
                        ),
                        new Run(new Text("Indented text"))
                    )
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.AreEqual("\tIndented text" + Environment.NewLine, result);
        }

        #endregion

        #region Mixed Content Tests

        [TestMethod]
        public void Convert_MixedParagraphsListsAndTables_ReturnsAllContent()
        {
            // Arrange
            using var stream = new MemoryStream();
            using (WordprocessingDocument doc =
                   WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            {
                var mainPart = doc.AddMainDocumentPart();
                CreateNumberingPart(mainPart, out int numId);

                mainPart.Document = new Document(new Body(
                    new Paragraph(new Run(new Text("Introduction"))),
                    CreateNumberedParagraph("List item 1", numId, 0),
                    CreateNumberedParagraph("List item 2", numId, 0),
                    CreateTable(new[] { "Col1", "Col2" }),
                    new Paragraph(new Run(new Text("Conclusion")))
                ));
                mainPart.Document.Save();
            }

            stream.Position = 0;

            // Act
            string result = DocxToTextConverter.Convert(stream);

            // Assert
            Assert.IsTrue(result.Contains("Introduction"));
            Assert.IsTrue(result.Contains("List item 1"));
            Assert.IsTrue(result.Contains("List item 2"));
            Assert.IsTrue(result.Contains("Col1"));
            Assert.IsTrue(result.Contains("Col2"));
            Assert.IsTrue(result.Contains("Conclusion"));
        }

        #endregion

        #region Helper Methods

        private static void CreateSimpleDocument(string path, string text)
        {
            using WordprocessingDocument doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
            mainPart.Document.Save();
        }

        private static void CreateSimpleDocument(Stream stream, string text)
        {
            using WordprocessingDocument doc =
                WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true);
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
            mainPart.Document.Save();
        }

        private static void CreateNumberingPart(MainDocumentPart mainPart, out int numId)
        {
            var numberingPart = mainPart.AddNewPart<NumberingDefinitionsPart>();
            numId = 1;

            var abstractNum = new AbstractNum(
                new Level(
                    new NumberingFormat { Val = NumberFormatValues.Decimal },
                    new LevelText { Val = "%1." },
                    new StartNumberingValue { Val = 1 }
                ) { LevelIndex = 0 },
                new Level(
                    new NumberingFormat { Val = NumberFormatValues.LowerLetter },
                    new LevelText { Val = "%2." },
                    new StartNumberingValue { Val = 1 }
                ) { LevelIndex = 1 }
            ) { AbstractNumberId = 1 };

            var numberingInstance = new NumberingInstance(
                new AbstractNumId { Val = 1 }
            ) { NumberID = numId };

            var numbering = new Numbering(abstractNum, numberingInstance);
            numberingPart.Numbering = numbering;
            numberingPart.Numbering.Save();
        }

        private static void CreateBulletNumberingPart(MainDocumentPart mainPart, out int numId)
        {
            var numberingPart = mainPart.AddNewPart<NumberingDefinitionsPart>();
            numId = 1;

            var abstractNum = new AbstractNum(
                new Level(
                    new NumberingFormat { Val = NumberFormatValues.Bullet },
                    new LevelText { Val = "•" },
                    new StartNumberingValue { Val = 1 }
                ) { LevelIndex = 0 }
            ) { AbstractNumberId = 1 };

            var numberingInstance = new NumberingInstance(
                new AbstractNumId { Val = 1 }
            ) { NumberID = numId };

            var numbering = new Numbering(abstractNum, numberingInstance);
            numberingPart.Numbering = numbering;
            numberingPart.Numbering.Save();
        }

        private static Paragraph CreateNumberedParagraph(string text, int numId, int level)
        {
            return new Paragraph(
                new ParagraphProperties(
                    new NumberingProperties(
                        new NumberingLevelReference { Val = level },
                        new NumberingId { Val = numId }
                    )
                ),
                new Run(new Text(text))
            );
        }

        private static Table CreateTable(params string[][] rows)
        {
            Table table = new Table();
            foreach (string[] rowData in rows)
            {
                TableRow row = new TableRow();
                foreach (string cellText in rowData)
                {
                    TableCell cell = new TableCell(new Paragraph(new Run(new Text(cellText))));
                    row.Append(cell);
                }

                table.Append(row);
            }

            return table;
        }

        private static Drawing CreateDrawingWithAltText(string? altText)
        {
            var drawing = new Drawing(
                new DW.Inline(
                    new DW.Extent { Cx = 100000L, Cy = 100000L },
                    new DW.DocProperties { Id = 1U, Name = altText ?? "Image", Description = altText },
                    new A.Graphic(
                        new A.GraphicData(
                                new PIC.Picture(
                                    new PIC.NonVisualPictureProperties(
                                        new PIC.NonVisualDrawingProperties
                                        {
                                            Id = 0U,
                                            Name = altText ?? "Picture",
                                            Description = altText
                                        },
                                        new PIC.NonVisualPictureDrawingProperties()
                                    ),
                                    new PIC.BlipFill(
                                        new A.Blip { Embed = "rId1" },
                                        new A.Stretch(new A.FillRectangle())
                                    ),
                                    new PIC.ShapeProperties()
                                )
                            )
                            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }
                    )
                )
            );
            return drawing;
        }

        #endregion
    }
}
