using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Simulacrum.AI.Converters;
using OxSheet = DocumentFormat.OpenXml.Spreadsheet.Sheet;
using ConverterSheet = Simulacrum.AI.Converters.Sheet;

namespace Simulacrum.AI.Tests.Converters
{
    /// <summary>
    /// Unit tests for the XlsxToCsvConverter class.
    /// </summary>
    [TestClass]
    public sealed class XlsxToCsvConverterTests
    {
        private string? tempDirectory;

        [TestInitialize]
        public void Setup()
        {
            this.tempDirectory = Path.Combine(Path.GetTempPath(), $"XlsxTests_{Guid.NewGuid()}");
            Directory.CreateDirectory(this.tempDirectory);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (this.tempDirectory != null && Directory.Exists(this.tempDirectory))
            {
                Directory.Delete(this.tempDirectory, true);
            }
        }

        #region Argument Validation Tests

        [TestMethod]
        public void Convert_NullPath_ThrowsArgumentNullException()
        {
            // Act
            Assert.Throws<ArgumentNullException>(() => XlsxToCsvConverter.Convert((string)null!));
        }

        [TestMethod]
        public void Convert_EmptyPath_ThrowsArgumentNullException()
        {
            // Act
            Assert.Throws<ArgumentNullException>(() => XlsxToCsvConverter.Convert(string.Empty));
        }

        [TestMethod]
        public void Convert_NonExistentFile_ThrowsFileNotFoundException()
        {
            // Arrange
            string nonExistentPath = Path.Combine(this.tempDirectory!, "nonexistent.xlsx");

            // Act
            Assert.Throws<FileNotFoundException>(() => XlsxToCsvConverter.Convert(nonExistentPath));
        }

        [TestMethod]
        public void Convert_InvalidWorkbook_ThrowsInvalidDataException()
        {
            // Arrange
            string invalidFile = Path.Combine(this.tempDirectory!, "invalid.xlsx");
            File.WriteAllText(invalidFile, "This is not a valid Excel file");

            // Act
            Assert.Throws<FileFormatException>(() => XlsxToCsvConverter.Convert(invalidFile));
        }

        #endregion

        #region Basic Conversion Tests

        [TestMethod]
        public void Convert_SimpleWorkbook_ReturnsCorrectCsv()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "simple.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", new[]
            {
                new[] { "Name", "Age", "City" },
                new[] { "John", "30", "New York" },
                new[] { "Jane", "25", "Boston" }
            });

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("Sheet1", results[0].Name);

            string[] lines = results[0].Content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(3, lines.Length);
            Assert.AreEqual("Name,Age,City", lines[0]);
            Assert.AreEqual("John,30,New York", lines[1]);
            Assert.AreEqual("Jane,25,Boston", lines[2]);
        }

        [TestMethod]
        public void Convert_EmptyWorkbook_ReturnsEmptyContent()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "empty.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", Array.Empty<string[]>());

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.AreEqual(1, results.Count);
            Assert.AreEqual("Sheet1", results[0].Name);
            Assert.AreEqual(string.Empty, results[0].Content);
        }

        [TestMethod]
        public void Convert_MultipleSheets_ReturnsAllSheets()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "multi.xlsx");
            this.CreateWorkbookWithMultipleSheets(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.AreEqual(2, results.Count);
            Assert.AreEqual("Sheet1", results[0].Name);
            Assert.AreEqual("Sheet2", results[1].Name);
            Assert.IsTrue(results[0].Content.Contains("Data1"));
            Assert.IsTrue(results[1].Content.Contains("Data2"));
        }

        #endregion

        #region CSV Escaping Tests

        [TestMethod]
        public void Convert_CellsWithCommas_QuotesCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "commas.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", new[]
            {
                new[] { "Name", "Description" },
                new[] { "Item1", "Contains, comma" },
                new[] { "Item2", "No comma" }
            });

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string[] lines = results[0].Content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual("Item1,\"Contains, comma\"", lines[1]);
            Assert.AreEqual("Item2,No comma", lines[2]);
        }

        [TestMethod]
        public void Convert_CellsWithQuotes_EscapesCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "quotes.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", new[]
            {
                new[] { "Name", "Quote" },
                new[] { "Test", "He said \"Hello\"" }
            });

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string[] lines = results[0].Content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.IsTrue(lines[1].Contains("\"\""));
            Assert.IsTrue(lines[1].Contains("He said"));
        }

        [TestMethod]
        public void Convert_CellsWithNewlines_QuotesCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "newlines.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", new[]
            {
                new[] { "Text" },
                new[] { "Line1\nLine2" }
            });

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.IsTrue(results[0].Content.Contains("\"Line1\nLine2\""));
        }

        #endregion

        #region Empty Cell and Sparse Data Tests

        [TestMethod]
        public void Convert_EmptyCells_HandlesCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "empty_cells.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", new[]
            {
                new[] { "A", "", "C" },
                new[] { "", "B", "" },
                new[] { "X", "Y", "Z" }
            });

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string[] lines = results[0].Content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual("A,,C", lines[0]);
            Assert.AreEqual(",B,", lines[1]);
            Assert.AreEqual("X,Y,Z", lines[2]);
        }

        [TestMethod]
        public void Convert_SparseData_FillsGaps()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "sparse.xlsx");
            this.CreateSparseWorkbook(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string[] lines = results[0].Content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.IsTrue(lines[0].Contains("A1"));
            Assert.IsTrue(lines[0].Contains(",,")); // Gap between A and D
        }

        #endregion

        #region Data Type Tests

        [TestMethod]
        public void Convert_SharedStrings_ResolvesCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "shared_strings.xlsx");
            this.CreateWorkbookWithSharedStrings(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.IsTrue(results[0].Content.Contains("SharedText"));
        }

        [TestMethod]
        public void Convert_BooleanValues_ConvertsToTrueFalse()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "boolean.xlsx");
            this.CreateWorkbookWithBooleans(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string content = results[0].Content;
            Assert.IsTrue(content.Contains("TRUE"));
            Assert.IsTrue(content.Contains("FALSE"));
        }

        [TestMethod]
        public void Convert_NumericValues_PreservesNumbers()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "numbers.xlsx");
            this.CreateWorkbookWithNumbers(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string content = results[0].Content;
            Assert.IsTrue(content.Contains("123"));
            Assert.IsTrue(content.Contains("45.67"));
        }

        [TestMethod]
        public void Convert_DateValues_FormatsCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "dates.xlsx");
            this.CreateWorkbookWithDates(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string content = results[0].Content;
            // Should contain date formatted as "yyyy-MM-dd HH:mm:ss"
            Assert.IsTrue(content.Contains("-"));
            Assert.IsTrue(content.Contains(":"));
        }

        [TestMethod]
        public void Convert_InlineStrings_HandlesCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "inline.xlsx");
            this.CreateWorkbookWithInlineStrings(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.IsTrue(results[0].Content.Contains("InlineText"));
        }

        #endregion

        #region Edge Cases

        [TestMethod]
        public void Convert_SingleCell_ReturnsCorrectCsv()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "single.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", new[] { new[] { "OnlyValue" } });

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.AreEqual(1, results.Count);
            string content = results[0].Content.Trim();
            Assert.AreEqual("OnlyValue", content);
        }

        [TestMethod]
        public void Convert_LargeWorkbook_HandlesPerformantly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "large.xlsx");
            string[][] largeData = new string[100][];
            for (int i = 0; i < 100; i++)
            {
                largeData[i] = new[] { $"Row{i}", $"Data{i}", $"Value{i}" };
            }

            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", largeData);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.AreEqual(1, results.Count);
            string[] lines = results[0].Content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(100, lines.Length);
        }

        [TestMethod]
        public void Convert_SpecialCharacters_PreservesCharacters()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "special.xlsx");
            this.CreateSimpleWorkbook(xlsxPath, "Sheet1", new[]
            {
                new[] { "Special", "Chars" },
                new[] { "©®™", "€£¥" },
                new[] { "中文", "日本語" }
            });

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            string content = results[0].Content;
            Assert.IsTrue(content.Contains("©®™"));
            Assert.IsTrue(content.Contains("€£¥"));
            Assert.IsTrue(content.Contains("中文"));
            Assert.IsTrue(content.Contains("日本語"));
        }

        [TestMethod]
        public void Convert_WorkbookWithoutSharedStrings_HandlesCorrectly()
        {
            // Arrange
            string xlsxPath = Path.Combine(this.tempDirectory!, "no_shared.xlsx");
            this.CreateWorkbookWithoutSharedStrings(xlsxPath);

            // Act
            List<ConverterSheet> results = XlsxToCsvConverter.Convert(xlsxPath);

            // Assert
            Assert.AreEqual(1, results.Count);
            Assert.IsNotNull(results[0].Content);
        }

        #endregion

        #region Helper Methods

        private void CreateSimpleWorkbook(string path, string sheetName, string[][] data)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());

            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = sheetName
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;

            uint rowIndex = 1;
            foreach (string[] rowData in data)
            {
                Row row = new Row { RowIndex = rowIndex++ };
                int colIndex = 0;

                foreach (string cellValue in rowData)
                {
                    string cellReference = GetCellReference(colIndex, (int)row.RowIndex.Value - 1);
                    Cell cell = new Cell
                    {
                        CellReference = cellReference,
                        DataType = CellValues.InlineString,
                        InlineString = new InlineString(new Text(cellValue))
                    };
                    row.Append(cell);
                    colIndex++;
                }

                sheetData.Append(row);
            }

            workbookPart.Workbook.Save();
        }

        private void CreateWorkbookWithMultipleSheets(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());

            // Sheet 1
            WorksheetPart worksheetPart1 = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart1.Worksheet = new Worksheet(new SheetData());
            OxSheet sheet1 = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart1),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet1);

            SheetData sheetData1 = worksheetPart1.Worksheet.GetFirstChild<SheetData>()!;
            Row row1 = new Row { RowIndex = 1 };
            row1.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text("Data1"))
            });
            sheetData1.Append(row1);

            // Sheet 2
            WorksheetPart worksheetPart2 = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart2.Worksheet = new Worksheet(new SheetData());
            OxSheet sheet2 = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart2),
                SheetId = 2,
                Name = "Sheet2"
            };
            sheets.Append(sheet2);

            SheetData sheetData2 = worksheetPart2.Worksheet.GetFirstChild<SheetData>()!;
            Row row2 = new Row { RowIndex = 1 };
            row2.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text("Data2"))
            });
            sheetData2.Append(row2);

            workbookPart.Workbook.Save();
        }

        private void CreateSparseWorkbook(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());

            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            Row row = new Row { RowIndex = 1 };

            // A1, D1, G1 (sparse columns)
            row.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text("A1"))
            });
            row.Append(new Cell
            {
                CellReference = "D1",
                DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text("D1"))
            });

            sheetData.Append(row);
            workbookPart.Workbook.Save();
        }

        private void CreateWorkbookWithSharedStrings(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            // Add shared strings
            SharedStringTablePart sharedStringPart = workbookPart.AddNewPart<SharedStringTablePart>();
            sharedStringPart.SharedStringTable = new SharedStringTable();
            sharedStringPart.SharedStringTable.AppendChild(new SharedStringItem(new Text("SharedText")));
            sharedStringPart.SharedStringTable.Save();

            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());
            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            Row row = new Row { RowIndex = 1 };
            row.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.SharedString,
                CellValue = new CellValue("0")
            });
            sheetData.Append(row);

            workbookPart.Workbook.Save();
        }

        private void CreateWorkbookWithBooleans(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());

            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            Row row = new Row { RowIndex = 1 };

            row.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.Boolean,
                CellValue = new CellValue("1")
            });
            row.Append(new Cell
            {
                CellReference = "B1",
                DataType = CellValues.Boolean,
                CellValue = new CellValue("0")
            });

            sheetData.Append(row);
            workbookPart.Workbook.Save();
        }

        private void CreateWorkbookWithNumbers(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());

            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            Row row = new Row { RowIndex = 1 };

            row.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.Number,
                CellValue = new CellValue("123")
            });
            row.Append(new Cell
            {
                CellReference = "B1",
                DataType = CellValues.Number,
                CellValue = new CellValue("45.67")
            });

            sheetData.Append(row);
            workbookPart.Workbook.Save();
        }

        private void CreateWorkbookWithDates(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();

            // Add stylesheet with date format
            WorkbookStylesPart stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
            stylesPart.Stylesheet = new Stylesheet();

            stylesPart.Stylesheet.NumberingFormats = new NumberingFormats();
            stylesPart.Stylesheet.Fonts = new Fonts(new Font());
            stylesPart.Stylesheet.Fills = new Fills(new Fill(), new Fill());
            stylesPart.Stylesheet.Borders = new Borders(new Border());
            stylesPart.Stylesheet.CellStyleFormats = new CellStyleFormats(new CellFormat());

            stylesPart.Stylesheet.CellFormats = new CellFormats();
            // Default format
            stylesPart.Stylesheet.CellFormats.AppendChild(new CellFormat());
            // Date format (format ID 14 is a built-in date format)
            stylesPart.Stylesheet.CellFormats.AppendChild(new CellFormat
                { NumberFormatId = 14, ApplyNumberFormat = true });

            stylesPart.Stylesheet.Save();

            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());
            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            Row row = new Row { RowIndex = 1 };

            // Date value as OLE Automation date
            DateTime testDate = new DateTime(2024, 1, 15, 10, 30, 0);
            double oaDate = testDate.ToOADate();

            row.Append(new Cell
            {
                CellReference = "A1",
                StyleIndex = 1, // Use the date format
                CellValue = new CellValue(oaDate.ToString(System.Globalization.CultureInfo.InvariantCulture))
            });

            sheetData.Append(row);
            workbookPart.Workbook.Save();
        }

        private void CreateWorkbookWithInlineStrings(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());

            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            Row row = new Row { RowIndex = 1 };

            row.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text("InlineText"))
            });

            sheetData.Append(row);
            workbookPart.Workbook.Save();
        }

        private void CreateWorkbookWithoutSharedStrings(string path)
        {
            using SpreadsheetDocument doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            WorkbookPart workbookPart = doc.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            Sheets sheets = workbookPart.Workbook.AppendChild(new Sheets());

            WorksheetPart worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());

            OxSheet sheet = new OxSheet()
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Sheet1"
            };
            sheets.Append(sheet);

            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            Row row = new Row { RowIndex = 1 };

            row.Append(new Cell
            {
                CellReference = "A1",
                DataType = CellValues.Number,
                CellValue = new CellValue("42")
            });

            sheetData.Append(row);
            workbookPart.Workbook.Save();
        }

        private static string GetCellReference(int columnIndex, int rowIndex)
        {
            string columnName = GetColumnName(columnIndex);
            return $"{columnName}{rowIndex + 1}";
        }

        private static string GetColumnName(int columnIndex)
        {
            int dividend = columnIndex + 1;
            string columnName = string.Empty;

            while (dividend > 0)
            {
                int modulo = (dividend - 1) % 26;
                columnName = Convert.ToChar(65 + modulo) + columnName;
                dividend = (dividend - modulo) / 26;
            }

            return columnName;
        }

        #endregion
    }
}
