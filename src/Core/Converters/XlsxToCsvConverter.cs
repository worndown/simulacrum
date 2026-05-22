using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using OX = DocumentFormat.OpenXml.Spreadsheet;

namespace Simulacrum.AI.Converters
{
    /// <summary>
    /// Converts Excel workbook to CSV.
    /// </summary>
    internal class XlsxToCsvConverter
    {
        /// <summary>
        /// Common built-in date/time format IDs in Excel
        /// Note: Excel uses many locale-dependent IDs; this list is not exhaustive.
        /// 14-22, 27-36, 45-47, 50-58 are typical date/time related.
        /// </summary>
        private static readonly HashSet<uint> KnownDateIds = [14, 15, 16, 17, 18, 19, 20, 21, 22, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 45, 46, 47, 50, 57, 58];

        /// <summary>
        /// Converts an Excel workbook file to a list of CSV-formatted sheets.
        /// </summary>
        /// <param name="xlsxPath">Path to the Excel workbook file.</param>
        /// <returns>List of sheets with their names and CSV content.</returns>
        /// <exception cref="ArgumentNullException">Thrown when xlsxPath is null or empty.</exception>
        /// <exception cref="FileNotFoundException">Thrown when the specified file does not exist.</exception>
        /// <exception cref="InvalidDataException">Thrown when the workbook is invalid or missing required parts.</exception>
        public static List<Sheet> Convert(string xlsxPath)
        {
            if (string.IsNullOrEmpty(xlsxPath))
            {
                throw new ArgumentNullException(nameof(xlsxPath));
            }

            if (!File.Exists(xlsxPath))
            {
                throw new FileNotFoundException("File not found.", xlsxPath);
            }

            using (Stream stream = File.OpenRead(xlsxPath))
            {
                return Convert(stream);
            }
        }

        /// <summary>
        /// Converts an Excel workbook file to a list of CSV-formatted sheets.
        /// </summary>
        /// <param name="xlsxStream">The stream containing the Excel workbook file.</param>
        /// <returns>List of sheets with their names and CSV content.</returns>
        /// <exception cref="ArgumentNullException">Thrown when xlsxPath is null or empty.</exception>
        /// <exception cref="FileNotFoundException">Thrown when the specified file does not exist.</exception>
        /// <exception cref="InvalidDataException">Thrown when the workbook is invalid or missing required parts.</exception>
        public static List<Sheet> Convert(Stream xlsxStream)
        {
            List<Sheet> results = new List<Sheet>();

            using (SpreadsheetDocument doc = SpreadsheetDocument.Open(xlsxStream, false))
            {
                WorkbookPart wbPart = doc.WorkbookPart ?? throw new InvalidDataException("Invalid workbook: missing WorkbookPart.");

                // Shared strings cache
                List<string> sharedStrings = LoadSharedStrings(wbPart);

                // Stylesheet for date/time detection
                OX.Stylesheet? stylesheet = wbPart.WorkbookStylesPart?.Stylesheet;

                IEnumerable<OX.Sheet> sheets = wbPart.Workbook?.Sheets?.Elements<OX.Sheet>() ?? [];
                foreach (OX.Sheet sheet in sheets)
                {
                    if (wbPart.GetPartById(sheet.Id!) is not WorksheetPart wsPart)
                    {
                        continue;
                    }

                    StringBuilder sb = new StringBuilder(4096);

                    // Iterate rows in order
                    IEnumerable<OX.Row> rows = wsPart.Worksheet?.Descendants<OX.Row>() ?? [];
                    foreach (OX.Row row in rows)
                    {
                        List<string> rowFields = new List<string>();
                        int currentColIndex = 0;

                        // Cells are typically ordered; ensure order by column reference
                        List<OX.Cell> cells = row.Elements<OX.Cell>()
                                       .OrderBy(c => GetColumnIndexFromCellReference(c.CellReference?.Value))
                                       .ToList();

                        foreach (OX.Cell cell in cells)
                        {
                            int cellColIdx = GetColumnIndexFromCellReference(cell.CellReference?.Value);

                            // Fill missing columns with empty fields
                            while (currentColIndex < cellColIdx)
                            {
                                rowFields.Add(string.Empty);
                                currentColIndex++;
                            }

                            string text = GetCellText(cell, sharedStrings, stylesheet);
                            rowFields.Add(CsvEscape(text));
                            currentColIndex++;
                        }

                        // End of row: no need to pad trailing empties unless desired
                        sb.Append(string.Join(",", rowFields));
                        sb.Append(Environment.NewLine);
                    }

                    results.Add(new Sheet
                    {
                        Name = sheet.Name?.Value ?? "Sheet",
                        Content = sb.ToString()
                    });
                }
            }

            return results;
        }

        /// <summary>
        /// Loads shared strings table from the workbook.
        /// </summary>
        /// <param name="wbPart">The workbook part.</param>
        /// <returns>List of shared string values.</returns>
        private static List<string> LoadSharedStrings(WorkbookPart wbPart)
        {
            OX.SharedStringTable? sst = wbPart.SharedStringTablePart?.SharedStringTable;
            if (sst == null)
            {
                return [];
            }

            // InnerText concatenates text across runs if present
            return sst.Elements<OX.SharedStringItem>()
                      .Select(si => si.InnerText ?? string.Empty)
                      .ToList();
        }

        /// <summary>
        /// Extracts and formats text from a cell, handling different data types and date/time formatting.
        /// </summary>
        /// <param name="cell">The cell to extract text from.</param>
        /// <param name="sharedStrings">The shared strings table.</param>
        /// <param name="stylesheet">The workbook stylesheet for format detection.</param>
        /// <returns>Formatted cell text.</returns>
        private static string GetCellText(OX.Cell cell, List<string> sharedStrings, OX.Stylesheet? stylesheet)
        {
            OX.CellValues? dataType = cell.DataType?.Value;
            string raw = cell.CellValue?.InnerText ?? string.Empty;

            if (dataType.HasValue)
            {
                if (dataType.Value == OX.CellValues.SharedString)
                {
                    if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sstIndex) &&
                        sstIndex >= 0 && sstIndex < sharedStrings.Count)
                    {
                        return sharedStrings[sstIndex];
                    }
                    return string.Empty;
                }

                if (dataType.Value == OX.CellValues.InlineString)
                {
                    return cell.InlineString?.InnerText ?? string.Empty;
                }

                if (dataType.Value == OX.CellValues.Boolean)
                {
                    return raw == "1" ? "TRUE" : "FALSE";
                }

                if (dataType.Value == OX.CellValues.Number)
                {
                    return raw;
                }

                if (dataType.Value == OX.CellValues.String)
                {
                    return raw;
                }

                if (dataType.Value == OX.CellValues.Error)
                {
                    return raw;
                }
            }
            else
            {
                // No explicit type: could be number/date/blank
                if (string.IsNullOrEmpty(raw))
                    return string.Empty;

                // Try to treat as date/time if style indicates so
                if (cell.StyleIndex != null && IsDateTimeStyle(cell.StyleIndex.Value, stylesheet))
                {
                    if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double oa))
                    {
                        try
                        {
                            DateTime dt = DateTime.FromOADate(oa);
                            // ISO-like format (without timezone)
                            return dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                        }
                        catch
                        {
                            // Fall back to raw if out of range
                        }
                    }
                }
            }

            return raw;
        }

        /// <summary>
        /// Determines whether a cell style represents a date/time format.
        /// </summary>
        /// <param name="styleIndex">The cell style index.</param>
        /// <param name="stylesheet">The workbook stylesheet.</param>
        /// <returns>true if the style indicates date/time formatting; otherwise, false.</returns>
        private static bool IsDateTimeStyle(uint styleIndex, OX.Stylesheet? stylesheet)
        {
            if (stylesheet?.CellFormats == null)
            {
                return false;
            }

            List<OX.CellFormat> cellFormats = stylesheet.CellFormats.Elements<OX.CellFormat>().ToList();
            if (styleIndex >= cellFormats.Count)
            {
                return false;
            }

            OX.CellFormat xf = cellFormats[(int)styleIndex];
            if (xf.NumberFormatId == null)
            {
                return false;
            }

            uint numFmtId = xf.NumberFormatId.Value;
            if (KnownDateIds.Contains(numFmtId))
            {
                return true;
            }

            // For custom formats, inspect FormatCode
            if (stylesheet.NumberingFormats != null)
            {
                OX.NumberingFormat? nf = stylesheet.NumberingFormats.Elements<OX.NumberingFormat>()
                                                    .FirstOrDefault(n => n.NumberFormatId?.Value == numFmtId);
                if (nf?.FormatCode?.Value != null)
                {
                    string code = nf.FormatCode.Value.ToLowerInvariant();

                    // Heuristic: contains date/time tokens and not purely numeric
                    // Remove sections in quotes and bracketed conditions to reduce noise
                    code = StripQuotedAndBracketSections(code);

                    bool hasDateToken =
                        code.Contains("yy") || code.Contains("mm") || code.Contains("m/") || code.Contains("/m") ||
                        code.Contains("dd") || code.Contains("d ") || code.Contains(" h") || code.Contains("h:") ||
                        code.Contains(":m") || code.Contains("ss") || code.Contains("am/pm");

                    return hasDateToken;
                }
            }

            return false;
        }

        /// <summary>
        /// Removes quoted text and bracket sections from a format code string for analysis.
        /// </summary>
        /// <param name="s">The format code string.</param>
        /// <returns>Format code with quotes and brackets removed.</returns>
        private static string StripQuotedAndBracketSections(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return s;
            }

            StringBuilder sb = new StringBuilder(s.Length);
            bool inQuote = false;
            bool inBracket = false;

            foreach (char c in s)
            {
                if (c == '"' && !inBracket)
                {
                    inQuote = !inQuote;
                    continue;
                }

                if (c == '[' && !inQuote)
                {
                    inBracket = true;
                    continue;
                }

                if (c == ']' && inBracket)
                {
                    inBracket = false;
                    continue;
                }

                if (!inQuote && !inBracket)
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Converts an Excel cell reference (e.g., "A1", "B2") to a zero-based column index.
        /// </summary>
        /// <param name="cellRef">The cell reference string.</param>
        /// <returns>Zero-based column index.</returns>
        private static int GetColumnIndexFromCellReference(string? cellRef)
        {
            if (string.IsNullOrEmpty(cellRef))
            {
                return 0;
            }


            // Extract letters at the start (column letters)
            int i = 0;
            int colIndex = 0;
            while (i < cellRef.Length && char.IsLetter(cellRef[i]))
            {
                char ch = char.ToUpperInvariant(cellRef[i]);
                colIndex = colIndex * 26 + (ch - 'A' + 1);
                i++;
            }

            // Convert to zero-based index
            return Math.Max(0, colIndex - 1);
        }

        /// <summary>
        /// Escapes a string value for CSV format by quoting and escaping embedded quotes.
        /// </summary>
        /// <param name="value">The value to escape.</param>
        /// <returns>CSV-escaped string.</returns>
        private static string CsvEscape(string? value)
        {
            if (value == null) return string.Empty;

            bool mustQuote =
                value.Contains('"') ||
                value.Contains(',') ||
                value.Contains('\n') ||
                value.Contains('\r');

            if (!mustQuote)
                return value;

            StringBuilder sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char c in value)
            {
                if (c == '"') sb.Append("\"\"");
                else sb.Append(c);
            }
            sb.Append('"');
            return sb.ToString();
        }
    }

    /// <summary>
    /// Represents workbook sheet.
    /// </summary>
    public record Sheet
    {
        /// <summary>
        /// Gets or sets sheet name.
        /// </summary>
        public required string Name { get; set; }

        /// <summary>
        /// Sheet's content as CSV.
        /// </summary>
        public required string Content { get; set; }
    }
}
