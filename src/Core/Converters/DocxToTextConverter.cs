using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Simulacrum.AI.Converters
{
    /// <summary>
    /// Converts DOCX (Word) documents to plain text with markdown formatting.
    /// Supports paragraphs, tables, lists, hyperlinks, and images.
    /// </summary>
    internal static class DocxToTextConverter
    {
        /// <summary>
        /// Converts a DOCX file to plain text.
        /// </summary>
        /// <param name="docxPath">The file path to the DOCX document.</param>
        /// <returns>A plain text representation of the document with markdown formatting.</returns>
        public static string Convert(string docxPath)
        {
            using WordprocessingDocument doc = WordprocessingDocument.Open(docxPath, false);
            return Convert(doc);
        }

        /// <summary>
        /// Converts a DOCX stream to plain text.
        /// </summary>
        /// <param name="docxStream">The stream containing the DOCX document.</param>
        /// <returns>A plain text representation of the document with markdown formatting.</returns>
        public static string Convert(Stream docxStream)
        {
            using WordprocessingDocument doc = WordprocessingDocument.Open(docxStream, false);
            return Convert(doc);
        }

        /// <summary>
        /// Converts a WordprocessingDocument to plain text by processing its body elements.
        /// </summary>
        /// <param name="doc">The WordprocessingDocument to convert.</param>
        /// <returns>A plain text representation of the document with markdown formatting.</returns>
        private static string Convert(WordprocessingDocument doc)
        {
            MainDocumentPart? main = doc.MainDocumentPart;
            if (main?.Document?.Body == null)
            {
                return string.Empty;
            }

            NumberingMapper numbering = NumberingMapper.Build(main);
            ListState listState = new ListState();
            StringBuilder sb = new StringBuilder();

            foreach (OpenXmlElement element in main.Document.Body.ChildElements)
            {
                switch (element)
                {
                    case Paragraph p:
                    {
                        string line = ConvertParagraph(p, numbering, listState, main);
                        sb.AppendLine(line);
                        break;
                    }
                    case Table t:
                    {
                        string text = ConvertTable(t, numbering, listState, main);
                        sb.Append(text);
                        // Ensure a blank line after the table for readability
                        if (!text.EndsWith(Environment.NewLine))
                        {
                            sb.AppendLine();
                        }

                        break;
                    }
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Converts a Word paragraph to plain text with appropriate indentation and list formatting.
        /// </summary>
        /// <param name="p">The paragraph to convert.</param>
        /// <param name="numbering">The numbering mapper for list formatting.</param>
        /// <param name="listState">The current state of list counters.</param>
        /// <param name="main">The main document part for resolving references.</param>
        /// <returns>A formatted string representing the paragraph.</returns>
        private static string ConvertParagraph(Paragraph p, NumberingMapper numbering, ListState listState,
            MainDocumentPart main)
        {
            // Determine list label (if any)
            string? label = numbering.GetListLabel(p, listState, out int levelIndex);

            // Build paragraph indentation (approximation via spaces)
            string indent = BuildIndentString(p.ParagraphProperties, levelIndex);

            // Extract textual content from runs (respecting line breaks and tabs; ignoring font decorations)
            string content = ExtractParagraphText(p, main);

            // Compose line: indent + [label + space] + content
            if (!string.IsNullOrEmpty(label))
            {
                return $"{indent}{label} {content}".TrimEnd();
            }

            return $"{indent}{content}".TrimEnd();
        }

        /// <summary>
        /// Converts a Word table to markdown table format.
        /// </summary>
        /// <param name="t">The table to convert.</param>
        /// <param name="numbering">The numbering mapper for list formatting within cells.</param>
        /// <param name="listState">The current state of list counters.</param>
        /// <param name="main">The main document part for resolving references.</param>
        /// <returns>A markdown-formatted table string.</returns>
        private static string ConvertTable(Table t, NumberingMapper numbering, ListState listState,
            MainDocumentPart main)
        {
            // TODO: add horizontal lines at the beginning and end of the table?
            StringBuilder sb = new StringBuilder();

            foreach (TableRow row in t.Elements<TableRow>())
            {
                List<string> cellTexts = new List<string>();
                foreach (TableCell cell in row.Elements<TableCell>())
                {
                    // Convert cell content (concatenate paragraphs and nested tables)
                    StringBuilder cellSb = new StringBuilder();
                    foreach (OpenXmlElement cellChild in cell.ChildElements)
                    {
                        switch (cellChild)
                        {
                            case Paragraph p:
                                cellSb.AppendLine(ConvertParagraph(p, numbering, listState, main));
                                break;
                            case Table nested:
                                cellSb.Append(ConvertTable(nested, numbering, listState, main));
                                break;
                        }
                    }

                    string cellText = cellSb.ToString().TrimEnd();
                    // If cell is empty, keep it empty to preserve grid
                    cellTexts.Add(string.IsNullOrWhiteSpace(cellText)
                        ? ""
                        : cellText.Replace(Environment.NewLine, " "));
                }

                sb.Append("| ");
                sb.Append(string.Join(" | ", cellTexts));
                sb.AppendLine(" |");
            }

            return sb.ToString();
        }

        /// <summary>
        /// Extracts text content from a paragraph, including runs, hyperlinks, and fields.
        /// </summary>
        /// <param name="p">The paragraph to extract text from.</param>
        /// <param name="main">The main document part for resolving hyperlink references.</param>
        /// <returns>The extracted text with markdown formatting for hyperlinks.</returns>
        private static string ExtractParagraphText(Paragraph p, MainDocumentPart main)
        {
            StringBuilder sb = new StringBuilder();

            foreach (OpenXmlElement child in p.ChildElements)
            {
                switch (child)
                {
                    case Run r:
                        sb.Append(ExtractRunText(r));
                        break;

                    case Hyperlink hl:
                    {
                        string display = ExtractHyperlinkDisplayText(hl);
                        string? href = ResolveHyperlinkUri(hl, main);
                        if (!string.IsNullOrEmpty(href))
                        {
                            sb.Append($"[{EscapeMarkdownText(display)}]({href})");
                        }
                        else
                        {
                            sb.Append(display);
                        }

                        break;
                    }

                    // Content controls (inline)
                    case SdtRun sdtRun:
                        foreach (Run run in sdtRun.Descendants<Run>())
                        {
                            sb.Append(ExtractRunText(run));
                        }

                        break;

                    // Simple fields (e.g., PAGE, TOC) — use displayed text
                    case SimpleField field:
                    {
                        string display = ExtractRunsText(field.Descendants<Run>());
                        if (TryParseHyperlinkField(field, out string? href))
                        {
                            sb.Append(!string.IsNullOrEmpty(href)
                                ? $"[{EscapeMarkdownText(display)}]({href})"
                                : display);
                        }
                        else
                        {
                            sb.Append(display);
                        }

                        break;
                    }
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Extracts the display text from a hyperlink element.
        /// </summary>
        /// <param name="hl">The hyperlink element.</param>
        /// <returns>The visible text of the hyperlink.</returns>
        private static string ExtractHyperlinkDisplayText(Hyperlink hl)
        {
            StringBuilder sb = new StringBuilder();
            foreach (Run run in hl.Elements<Run>())
            {
                sb.Append(ExtractRunText(run));
            }

            return sb.ToString();
        }

        /// <summary>
        /// Resolves the URI target of a hyperlink, either external or internal (anchor).
        /// </summary>
        /// <param name="hl">The hyperlink element.</param>
        /// <param name="main">The main document part containing hyperlink relationships.</param>
        /// <returns>The URI string, or null if it cannot be resolved.</returns>
        private static string? ResolveHyperlinkUri(Hyperlink hl, MainDocumentPart main)
        {
            // External hyperlink via relationship ID
            if (hl.Id != null)
            {
                HyperlinkRelationship? rel = main.HyperlinkRelationships.FirstOrDefault(r => r.Id == hl.Id);
                if (rel?.Uri != null)
                {
                    return rel.Uri.ToString();
                }
            }

            // Internal anchor (bookmark)
            if (hl.Anchor != null && !string.IsNullOrWhiteSpace(hl.Anchor.Value))
            {
                return "#" + hl.Anchor.Value;
            }

            return null;
        }

        /// <summary>
        /// Attempts to parse a HYPERLINK field instruction and extract the URI.
        /// </summary>
        /// <param name="field">The simple field containing the HYPERLINK instruction.</param>
        /// <param name="href">The extracted URI if successful.</param>
        /// <returns>True if the field is a HYPERLINK field and the URI was extracted; otherwise, false.</returns>
        private static bool TryParseHyperlinkField(SimpleField field, out string? href)
        {
            href = null;
            string instr = field.Instruction?.Value ?? string.Empty;
            if (string.IsNullOrWhiteSpace(instr))
            {
                return false;
            }

            // Look for HYPERLINK instruction. Examples:
            // " HYPERLINK \"https://example.com\" "
            // " HYPERLINK https://example.com \o \"Tooltip\" "
            // " HYPERLINK \"bookmark\" \\l \"bookmark\" "
            Match matchQuoted = Regex.Match(instr, @"\bHYPERLINK\b\s+""([^""]+)""", RegexOptions.IgnoreCase);
            Match matchUnquoted = Regex.Match(instr, @"\bHYPERLINK\b\s+(\S+)", RegexOptions.IgnoreCase);

            string candidate = matchQuoted.Success
                ? matchQuoted.Groups[1].Value
                : matchUnquoted.Success
                    ? matchUnquoted.Groups[1].Value
                    : string.Empty;

            if (string.IsNullOrEmpty(candidate))
            {
                return false;
            }

            // If it's a bookmark with \l switch, prefer anchor syntax
            Match anchorMatch = Regex.Match(instr, @"\\l\s+""([^""]+)""", RegexOptions.IgnoreCase);
            if (anchorMatch.Success)
            {
                candidate = "#" + anchorMatch.Groups[1].Value;
            }

            href = candidate;
            return true;
        }

        /// <summary>
        /// Extracts text from a collection of runs.
        /// </summary>
        /// <param name="runs">The runs to extract text from.</param>
        /// <returns>The concatenated text from all runs.</returns>
        private static string ExtractRunsText(IEnumerable<Run> runs)
        {
            StringBuilder sb = new StringBuilder();
            foreach (Run r in runs)
                sb.Append(ExtractRunText(r));
            return sb.ToString();
        }

        /// <summary>
        /// Escapes special markdown characters in text to prevent unintended formatting.
        /// </summary>
        /// <param name="s">The text to escape.</param>
        /// <returns>The escaped text.</returns>
        private static string EscapeMarkdownText(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            // Escape brackets used in markdown link text
            return s.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");
        }

        /// <summary>
        /// Extracts text content from a run, including text, line breaks, tabs, and images.
        /// </summary>
        /// <param name="r">The run to extract text from.</param>
        /// <returns>The extracted text with appropriate formatting.</returns>
        private static string ExtractRunText(Run r)
        {
            StringBuilder sb = new StringBuilder();
            foreach (OpenXmlElement e in r.ChildElements)
            {
                switch (e)
                {
                    case Text t:
                        // Respect xml:space="preserve"
                        sb.Append(t.Text);
                        break;

                    case Break:
                        // Line break inside paragraph
                        sb.Append(Environment.NewLine);
                        break;

                    case TabChar:
                        sb.Append('\t');
                        break;

                    case Drawing:
                        sb.Append(ExtractImagePlaceholder(e));
                        break;
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Creates a placeholder text for an image embedded in the document.
        /// </summary>
        /// <param name="drawingElement">The drawing element containing the image.</param>
        /// <returns>A markdown-style placeholder with the image description or name.</returns>
        private static string ExtractImagePlaceholder(OpenXmlElement drawingElement)
        {
            // Try to get description (alt text) or name from picture properties
            string? descr = null;
            string? name = null;

            DocumentFormat.OpenXml.Drawing.Pictures.NonVisualPictureProperties? picNvProps =
                drawingElement.Descendants<DocumentFormat.OpenXml.Drawing.Pictures.NonVisualPictureProperties>()
                    .FirstOrDefault();
            if (picNvProps?.NonVisualDrawingProperties != null)
            {
                descr = picNvProps.NonVisualDrawingProperties.Description?.Value;
                name = picNvProps.NonVisualDrawingProperties.Name?.Value;
            }

            // Fallback to generic NonVisualDrawingProperties
            DocumentFormat.OpenXml.Drawing.NonVisualDrawingProperties? nvProps =
                drawingElement.Descendants<DocumentFormat.OpenXml.Drawing.NonVisualDrawingProperties>()
                    .FirstOrDefault();
            if (descr == null && nvProps != null)
                descr = nvProps.Description?.Value;
            if (name == null && nvProps != null)
                name = nvProps.Name?.Value;

            string label = descr ?? name ?? "Image";
            return $"[Image: {label}]";
        }

        /// <summary>
        /// Builds an indentation string based on paragraph properties and list level.
        /// </summary>
        /// <param name="pPr">The paragraph properties containing indentation information.</param>
        /// <param name="levelIndex">The list level index for additional indentation.</param>
        /// <returns>A string of tabs and spaces representing the indentation.</returns>
        private static string BuildIndentString(ParagraphProperties? pPr, int levelIndex)
        {
            // Use paragraph left indentation if available; otherwise derive from list level.
            // Convert twips (1/1440 inch) to a reasonable number of spaces (approx).
            int leftTwips = 0;
            if (pPr?.Indentation != null)
            {
                // Prefer 'start' (BiDi aware) then 'left'
                leftTwips = ParseTwips(pPr.Indentation.Start) ?? ParseTwips(pPr.Indentation.Left) ?? 0;
            }

            // Approximate: 1 tab per 0.5 inch (720 twips), else spaces (4 per 240 twips)
            int tabs = leftTwips / 720;
            int remainingTwips = leftTwips % 720;
            int spaces =
                Math.Max(levelIndex * 2, Math.Max(0, remainingTwips / 240 * 2)); // Minimum indent from list level

            return new string('\t', tabs) + new string(' ', spaces);
        }

        /// <summary>
        /// Parses a string value representing twips (1/1440 of an inch) to an integer.
        /// </summary>
        /// <param name="val">The string value to parse.</param>
        /// <returns>The parsed integer value, or null if parsing fails.</returns>
        private static int? ParseTwips(StringValue? val)
        {
            if (val is null)
            {
                return null;
            }

            if (int.TryParse(val.Value, out int i))
            {
                return i;
            }

            return null;
        }

        /// <summary>
        /// Maintains the state of list counters across paragraphs for proper numbering.
        /// </summary>
        private class ListState
        {
            /// <summary>
            /// Gets the dictionary of counter arrays indexed by numbering ID.
            /// Each array contains counters for all 9 possible list levels.
            /// </summary>
            public Dictionary<int, int[]> Counters { get; } = new();

            /// <summary>
            /// Gets the dictionary tracking the last processed level for each numbering ID.
            /// </summary>
            public Dictionary<int, int> LastLevel { get; } = new();
        }

        /// <summary>
        /// Maps numbering definitions from the document to generate list labels.
        /// </summary>
        private class NumberingMapper
        {
            private readonly Dictionary<int, NumInstance> numInstances;

            /// <summary>
            /// Initializes a mapper with the document's numbering instances.
            /// </summary>
            private NumberingMapper(Dictionary<int, NumInstance> numInstances)
            {
                this.numInstances = numInstances;
            }

            /// <summary>
            /// Builds a numbering mapper from the document's numbering definitions.
            /// </summary>
            /// <param name="main">The main document part containing numbering definitions.</param>
            /// <returns>A configured NumberingMapper instance.</returns>
            public static NumberingMapper Build(MainDocumentPart main)
            {
                NumberingDefinitionsPart? numDefinitions = main.NumberingDefinitionsPart;
                Dictionary<int, NumInstance> numInstances = new();

                if (numDefinitions?.Numbering is null)
                {
                    return new NumberingMapper(numInstances);
                }

                // Map AbstractNumId -> LevelInfo[]
                Dictionary<int, LevelInfo[]> abstractMap = numDefinitions.Numbering.Elements<AbstractNum>()
                    .ToDictionary(
                        a => a.AbstractNumberId!.Value,
                        BuildLevels
                    );

                // Build Num instances with overrides applied
                foreach (NumberingInstance num in numDefinitions.Numbering.Elements<NumberingInstance>())
                {
                    int numId = num.NumberID!.Value;
                    int absId = num.AbstractNumId!.Val!.Value;

                    abstractMap.TryGetValue(absId, out LevelInfo[]? baseLevels);
                    LevelInfo[] levels = CloneLevels(baseLevels);

                    // Apply level overrides (start values etc.)
                    foreach (LevelOverride ov in num.Elements<LevelOverride>())
                    {
                        int lvlIdx = ov.LevelIndex!.Value;
                        if (lvlIdx >= 0 && lvlIdx < levels.Length)
                        {
                            StartOverrideNumberingValue? startOv =
                                ov.Elements<StartOverrideNumberingValue>().FirstOrDefault();
                            if (startOv?.Val != null)
                                levels[lvlIdx].Start = (int)startOv.Val.Value;
                            // Note: more overrides exist; for simplicity we only apply starts
                        }
                    }

                    numInstances[numId] = new NumInstance(absId, levels);
                }

                return new NumberingMapper(numInstances);
            }

            /// <summary>
            /// Builds level information array from an abstract numbering definition.
            /// </summary>
            /// <param name="abstractNum">The abstract numbering definition.</param>
            /// <returns>An array of 9 level information objects.</returns>
            private static LevelInfo[] BuildLevels(AbstractNum abstractNum)
            {
                LevelInfo[] levels = new LevelInfo[9];
                foreach (Level lvl in abstractNum.Elements<Level>())
                {
                    int idx = lvl.LevelIndex?.Value ?? -1;
                    if (idx < 0 || idx >= levels.Length)
                    {
                        continue;
                    }

                    EnumValue<NumberFormatValues> fmt = lvl.NumberingFormat?.Val ?? NumberFormatValues.Decimal;
                    int start = (int)(lvl.StartNumberingValue?.Val ?? 1);
                    StringValue lvlText = lvl.LevelText?.Val ?? DefaultLevelText(fmt);
                    EnumValue<LevelSuffixValues> suffix = lvl.LevelSuffix?.Val ?? LevelSuffixValues.Space;

                    // Optional paragraph indent per level (can be used if paragraph has no ind)
                    int? indentLeft = null;
                    int? hanging = null;

                    levels[idx] = new LevelInfo
                    {
                        Format = fmt,
                        Start = start,
                        LevelText = lvlText,
                        Suffix = suffix,
                        IndentLeftTwips = indentLeft,
                        HangingTwips = hanging
                    };
                }

                // Fill missing levels with defaults
                for (int i = 0; i < levels.Length; i++)
                {
                    levels[i] ??= new LevelInfo
                    {
                        Format = NumberFormatValues.Decimal,
                        Start = 1,
                        LevelText = "%1.",
                        Suffix = LevelSuffixValues.Space
                    };
                }

                return levels;
            }

            /// <summary>
            /// Creates a deep copy of a level information array.
            /// </summary>
            /// <param name="src">The source array to clone.</param>
            /// <returns>A new array with copied level information.</returns>
            private static LevelInfo[] CloneLevels(LevelInfo[]? src)
            {
                if (src == null)
                {
                    src = BuildLevels(new AbstractNum { AbstractNumberId = 0 });
                }

                LevelInfo[] clone = new LevelInfo[src.Length];
                for (int i = 0; i < src.Length; i++)
                {
                    LevelInfo s = src[i];
                    clone[i] = new LevelInfo
                    {
                        Format = s.Format,
                        Start = s.Start,
                        LevelText = s.LevelText,
                        Suffix = s.Suffix,
                        IndentLeftTwips = s.IndentLeftTwips,
                        HangingTwips = s.HangingTwips
                    };
                }

                return clone;
            }

            /// <summary>
            /// Gets the list label for a paragraph and updates the list state.
            /// </summary>
            /// <param name="p">The paragraph to get the label for.</param>
            /// <param name="state">The current list state to update.</param>
            /// <param name="levelIndex">Outputs the list level index.</param>
            /// <returns>The formatted list label, or null if the paragraph is not part of a list.</returns>
            public string? GetListLabel(Paragraph p, ListState state, out int levelIndex)
            {
                levelIndex = 0;

                NumberingProperties? numPr = p.ParagraphProperties?.NumberingProperties;
                if (numPr?.NumberingId?.Val == null || numPr.NumberingLevelReference?.Val == null)
                {
                    return null;
                }

                int numId = numPr.NumberingId.Val.Value;
                levelIndex = numPr.NumberingLevelReference.Val.Value;

                if (!this.numInstances.TryGetValue(numId, out NumInstance? instance))
                {
                    return null;
                }

                // Initialize counters for this numId if needed
                if (!state.Counters.TryGetValue(numId, out int[]? counters))
                {
                    counters = new int[9];
                    state.Counters[numId] = counters;
                    state.LastLevel[numId] = levelIndex;
                    counters[levelIndex] = instance.Levels[levelIndex].Start;
                }
                else
                {
                    int last = state.LastLevel[numId];

                    if (levelIndex > last)
                    {
                        counters[levelIndex] = instance.Levels[levelIndex].Start;
                    }
                    else if (levelIndex == last)
                    {
                        counters[levelIndex] = counters[levelIndex] == 0
                            ? instance.Levels[levelIndex].Start
                            : counters[levelIndex] + 1;
                    }
                    else // levelIndex < last (ascend)
                    {
                        counters[levelIndex] = counters[levelIndex] == 0
                            ? instance.Levels[levelIndex].Start
                            : counters[levelIndex] + 1;

                        // Reset deeper levels
                        for (int i = levelIndex + 1; i < counters.Length; i++)
                        {
                            counters[i] = 0;
                        }
                    }

                    state.LastLevel[numId] = levelIndex;
                }

                // Format the label using LevelText and formats for referenced levels
                return FormatLabel(instance.Levels, levelIndex, counters);
            }

            /// <summary>
            /// Formats a list label using the level text pattern and current counter values.
            /// </summary>
            /// <param name="levels">The array of level information.</param>
            /// <param name="levelIndex">The current level index.</param>
            /// <param name="counters">The current counter values for all levels.</param>
            /// <returns>The formatted label string.</returns>
            private static string FormatLabel(LevelInfo[] levels, int levelIndex, int[] counters)
            {
                LevelInfo lvlInfo = levels[levelIndex];
                string pattern = lvlInfo.LevelText ?? DefaultLevelText(lvlInfo.Format);

                // Bullets often have plain symbol, no %1; just return it
                if (lvlInfo.Format == NumberFormatValues.Bullet && !pattern.Contains('%'))
                {
                    return pattern == "" ? "•" : pattern;
                }

                // Replace %N tokens with values using each level's format
                string result = Regex.Replace(pattern, "%([1-9])", m =>
                {
                    int refLevel = int.Parse(m.Groups[1].Value) - 1;
                    if (refLevel < 0 || refLevel >= levels.Length)
                    {
                        return "";
                    }

                    NumberFormatValues fmt = levels[refLevel].Format;
                    int counter = counters[refLevel];
                    if (counter <= 0)
                    {
                        counter = levels[refLevel].Start;
                    }

                    return FormatCounter(counter, fmt);
                });

                // Suffix: space/tab/nothing
                if (lvlInfo.Suffix == LevelSuffixValues.Tab)
                {
                    result += "\t";
                }
                else if (lvlInfo.Suffix == LevelSuffixValues.Nothing)
                {
                    result += "";
                }
                else
                {
                    result += " ";
                }

                return result.TrimEnd();
            }

            /// <summary>
            /// Returns a default level text pattern for a given number format.
            /// </summary>
            /// <param name="fmt">The number format.</param>
            /// <returns>A default level text pattern.</returns>
            private static string DefaultLevelText(NumberFormatValues fmt)
            {
                // Reasonable defaults when LevelText is missing
                return fmt == NumberFormatValues.Bullet ? "•" : "%1.";
            }

            /// <summary>
            /// Formats a counter value according to the specified number format.
            /// </summary>
            /// <param name="counter">The counter value to format.</param>
            /// <param name="fmt">The number format to use.</param>
            /// <returns>The formatted counter string.</returns>
            private static string FormatCounter(int counter, NumberFormatValues fmt)
            {
                if (fmt == NumberFormatValues.Decimal) return counter.ToString();
                if (fmt == NumberFormatValues.UpperRoman) return ToRoman(counter, uppercase: true);
                if (fmt == NumberFormatValues.LowerRoman) return ToRoman(counter, uppercase: false);
                if (fmt == NumberFormatValues.UpperLetter) return ToLetters(counter, uppercase: true);
                if (fmt == NumberFormatValues.LowerLetter) return ToLetters(counter, uppercase: false);
                if (fmt == NumberFormatValues.Bullet) return "•";

                // Fallbacks for uncommon formats
                if (fmt == NumberFormatValues.Ordinal || fmt == NumberFormatValues.OrdinalText) return counter + "th";
                if (fmt == NumberFormatValues.Hex) return counter.ToString("X");
                return counter.ToString();
            }
        }

        /// <summary>
        /// Represents a numbering instance with its abstract definition and level configurations.
        /// </summary>
        private class NumInstance
        {
            /// <summary>
            /// Gets the abstract numbering definition ID.
            /// </summary>
            public int AbstractNumId { get; }

            /// <summary>
            /// Gets the array of level information for this numbering instance.
            /// </summary>
            public LevelInfo[] Levels { get; }

            /// <summary>
            /// Initializes a new instance of the NumInstance class.
            /// </summary>
            /// <param name="absId">The abstract numbering definition ID.</param>
            /// <param name="levels">The array of level information.</param>
            public NumInstance(int absId, LevelInfo[] levels)
            {
                this.AbstractNumId = absId;
                this.Levels = levels;
            }
        }

        /// <summary>
        /// Contains configuration information for a single list level.
        /// </summary>
        private class LevelInfo
        {
            /// <summary>
            /// Gets or sets the number format (decimal, roman, letter, bullet, etc.).
            /// </summary>
            public NumberFormatValues Format { get; set; } = NumberFormatValues.Decimal;

            /// <summary>
            /// Gets or sets the starting number for this level.
            /// </summary>
            public int Start { get; set; } = 1;

            /// <summary>
            /// Gets or sets the level text pattern (e.g., "%1." for "1.", "%1.%2" for "1.1").
            /// </summary>
            public string? LevelText { get; set; } = "%1.";

            /// <summary>
            /// Gets or sets the suffix to append after the number (space, tab, or nothing).
            /// </summary>
            public LevelSuffixValues Suffix { get; set; } = LevelSuffixValues.Space;

            /// <summary>
            /// Gets or sets the left indentation in twips (1/1440 inch).
            /// </summary>
            public int? IndentLeftTwips { get; set; }

            /// <summary>
            /// Gets or sets the hanging indentation in twips (1/1440 inch).
            /// </summary>
            public int? HangingTwips { get; set; }
        }

        // --------- Helpers for letter/roman formats ---------

        /// <summary>
        /// Converts a number to alphabetic representation (a, b, c, ... z, aa, ab, ...).
        /// </summary>
        /// <param name="number">The number to convert (1-based).</param>
        /// <param name="uppercase">True for uppercase letters, false for lowercase.</param>
        /// <returns>The alphabetic representation of the number.</returns>
        private static string ToLetters(int number, bool uppercase)
        {
            // 1 -> a, 26 -> z, 27 -> aa, etc.
            StringBuilder sb = new StringBuilder();
            while (number > 0)
            {
                number--; // shift to 0-based
                sb.Insert(0, (char)('a' + (number % 26)));
                number /= 26;
            }

            string s = sb.ToString();
            return uppercase ? s.ToUpperInvariant() : s;
        }

        /// <summary>
        /// Converts a number to Roman numeral representation.
        /// </summary>
        /// <param name="number">The number to convert.</param>
        /// <param name="uppercase">True for uppercase numerals, false for lowercase.</param>
        /// <returns>The Roman numeral representation of the number.</returns>
        private static string ToRoman(int number, bool uppercase)
        {
            if (number <= 0)
            {
                return number.ToString();
            }

            (int val, string sym)[] map =
            [
                (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"),
                (100, "C"), (90, "XC"), (50, "L"), (40, "XL"),
                (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")
            ];

            StringBuilder sb = new StringBuilder();
            foreach ((int val, string sym) in map)
            {
                while (number >= val)
                {
                    sb.Append(sym);
                    number -= val;
                }
            }

            string s = sb.ToString();
            return uppercase ? s : s.ToLowerInvariant();
        }
    }
}
