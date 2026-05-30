using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Simulacrum.AI.Web
{
    /// <summary>
    /// Converts HTML to plain text, stripping boilerplate (navigation, headers, footers)
    /// using the Readability algorithm before extracting text.
    /// </summary>
    public static class HtmlUtil
    {
        private static readonly HtmlParser Parser = new HtmlParser();
        private static readonly string[] RemovableTags =
            ["script", "style", "noscript", "template", "svg", "math", "header", "footer", "nav", "aside", "form", "iframe"];
        private static readonly string[] NoiseSelectors =
        [
            "[class*=\"cookie\" i]", "[id*=\"cookie\" i]",
            "[class*=\"banner\" i]", "[id*=\"banner\" i]",
            "[class*=\"newsletter\" i]",
            "[class*=\"subscribe\" i]",
            "[class*=\"popup\" i]", "[id*=\"popup\" i]",
            "[role=\"banner\"]", "[role=\"navigation\"]", "[role=\"complementary\"]"
        ];
        private static readonly Regex WhitespaceRegex = new Regex(@"[ \t]+", RegexOptions.Compiled);
        private static readonly Regex BlankLinesRegex = new Regex(@"(\r?\n){3,}", RegexOptions.Compiled);

        private static readonly HashSet<string> BlockElements = new(StringComparer.OrdinalIgnoreCase)
        {
            "p", "div", "h1", "h2", "h3", "h4", "h5", "h6",
            "li", "ul", "ol", "dt", "dd",
            "tr", "td", "th", "table", "caption",
            "blockquote", "pre", "figure", "figcaption",
            "article", "section", "header", "footer", "main", "nav", "aside",
            "address", "hr"
        };

        /// <summary>
        /// Converts an HTML string to plain text. Uses SmartReader (Readability algorithm) to
        /// isolate the main article content first; falls back to the full body if the page is
        /// not classified as an article (e.g. search results, login walls).
        /// </summary>
        /// <param name="html">Raw HTML source.</param>
        /// <returns>Plain text with normalised whitespace and blank lines.</returns>
        public static string HtmlToText(string html)
        {
            if (string.IsNullOrEmpty(html))
            {
                return string.Empty;
            }

            return ExtractTextFromHtml(html);
        }

        /// <summary>Recursively appends the visible text of <paramref name="node"/> to <paramref name="sb"/>,
        /// inserting newlines around block-level elements and at <c>&lt;br&gt;</c> tags.</summary>
        private static void ExtractText(INode node, StringBuilder sb)
        {
            if (node is IText textNode)
            {
                sb.Append(textNode.Data);
                return;
            }

            if (node is not IElement element) return;

            if (element.TagName.Equals("BR", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append('\n');
                return;
            }

            bool isBlock = BlockElements.Contains(element.TagName);
            if (isBlock)
            {
                sb.Append('\n');
            }

            foreach (INode child in element.ChildNodes)
            {
                ExtractText(child, sb);
            }

            if (isBlock) sb.Append('\n');
        }

        /// <summary>
        /// Parses <paramref name="html"/> with AngleSharp, removes non-content tags, walks the DOM
        /// to build plain text, then normalises whitespace and blank lines.
        /// </summary>
        private static string ExtractTextFromHtml(string html)
        {
            using IDocument document = Parser.ParseDocument(html);

            // Remove unwanted elements
            foreach (string tag in RemovableTags)
            {
                foreach (IElement element in document.QuerySelectorAll(tag).ToList())
                {
                    element.Remove();
                }
            }

            // Remove common noise by class/id/role hints
            foreach (string selector in NoiseSelectors)
            {
                try
                {
                    foreach (IElement element in document.QuerySelectorAll(selector).ToList())
                    {
                        element.Remove();
                    }
                }
                catch (Exception)
                {
                    // Invalid selector on odd DOMs — skip
                }
            }

            StringBuilder sb = new StringBuilder();
            if (document.Body != null)
            {
                foreach (INode child in document.Body.ChildNodes)
                {
                    ExtractText(child, sb);
                }
            }

            string text = sb.ToString();

            // Collapse horizontal whitespace runs (preserving newlines)
            text = WhitespaceRegex.Replace(text, " ");

            // Collapse excessive blank lines
            text = BlankLinesRegex.Replace(text, "\n\n");

            return text.Trim();
        }
    }
}
