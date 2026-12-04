using System.Text.Json;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.TestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationMarkdownRendererTests
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().Build();

    [TestMethod]
    public void Encode_MatchesReadableFixtureAndRecoversAllEncodedFields()
    {
        ConversationData expected = MarkdownConversationFixture.Create();
        string markdown = ConversationMarkdownCodec.Encode(expected);
        string filename = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Markdown", "all-roles.md");
        string fixture = File.ReadAllText(filename).Replace("\r\n", "\n");
        if (fixture != markdown)
        {
            File.WriteAllText(Path.ChangeExtension(filename, ".received.md"), markdown);
        }
        Assert.AreEqual(fixture, markdown, "Review all-roles.received.md before updating the fixture.");
        Assert.AreEqual(Json(expected), Json(ConversationMarkdownCodec.Decode(fixture)));

        string visible = markdown[..markdown.LastIndexOf(ConversationMarkdownCodec.FooterPrefix, StringComparison.Ordinal)];
        foreach (string hidden in new[] { expected.Id.ToString(), expected.Path, "20000000-", "private-", "application.private",
                     "storedPath", "replayEnvelope", "protectedData", "$type", "createdAt", "isArchived", "data:image/png;base64" })
        {
            Assert.IsFalse(visible.Contains(hidden, StringComparison.Ordinal), $"Generated data leaked: {hidden}");
        }
        StringAssert.Contains(visible, "correlation_id=keep-this-visible");
    }

    [TestMethod]
    public void Fixture_RendersHeadingsQuotesListsTablesLinksAndGeneratedSectionsOutsideFences()
    {
        string markdown = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Markdown", "all-roles.md"));
        MarkdownDocument document = Markdown.Parse(markdown, Pipeline);
        string[] headings = document.Descendants<HeadingBlock>()
            .Select(h => string.Concat(h.Inline!.Descendants<LiteralInline>().Select(l => l.Content.ToString()))).ToArray();
        CollectionAssert.AreEqual(new[] { "Markdown [sample] 東京", "System", "Developer", "User", "Assistant", "Tool",
            "critic*", "Assistant", "User", "Assistant", "User" }, headings);
        Assert.HasCount(3, document.Descendants<QuoteBlock>().ToArray());
        Assert.HasCount(4, document.Descendants<ListBlock>().ToArray());
        Assert.HasCount(4, document.Descendants<FencedCodeBlock>().ToArray());
        Assert.HasCount(1, document.Descendants<HtmlBlock>().ToArray(), "The footer must render as a hidden HTML comment, outside code.");

        string html = Markdown.ToHtml(markdown, Pipeline);
        foreach (string rendered in new[] { "<blockquote>", "<table>", "<td>42</td>", "<a href=\"https://example.com\">a link</a>",
                     "<strong>Reasoning</strong>", "<p><strong>Response</strong></p>", "<strong>Tool result: lookup</strong>", "<em>Empty message.</em>",
                     "<em>Content has no readable representation.</em>", "<p>Reasoning after unfinished code.</p>",
                     "<p>Attachment: data.bin (application/octet-stream).</p>" })
        {
            StringAssert.Contains(html, rendered);
        }
        // Keep a browser-viewable standard-renderer document as local inspection evidence.
        string directory = Path.Combine(AppContext.BaseDirectory, "TestResults", "markdown");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "all-roles.html"), """
            <!doctype html><html lang="en"><meta charset="utf-8"><title>Markdown conversation fixture</title>
            <style>body{max-width:850px;margin:40px auto;font:16px/1.5 system-ui}blockquote{border-left:4px solid #ccc;padding-left:20px;color:#444}pre{background:#eee;padding:16px;overflow:auto}table{border-collapse:collapse}th,td{border:1px solid #ccc;padding:8px 16px}h2{margin-top:32px}</style>
            <body>
            """ + html + "</body></html>");
    }

    [TestMethod]
    public void Encode_RendersResponseLabelOutsideUnfinishedReasoningFence()
    {
        DateTimeOffset created = new(2026, 12, 1, 10, 30, 15, TimeSpan.FromHours(-8));
        ConversationData data = new(Guid.NewGuid(), "Title", "/", created, created, false, false,
            [new ChatMessage(ChatRole.Assistant,
                [new TextReasoningContent("```text\nUnfinished reasoning"), new TextContent("Response text.")])]);

        string html = Markdown.ToHtml(ConversationMarkdownCodec.Encode(data), Pipeline);

        StringAssert.Contains(html, "</code></pre>\n<p><strong>Response</strong></p>\n<p>Response text.</p>");
    }

    private static string Json(ConversationData data) => JsonSerializer.Serialize(data, AIJsonUtilities.DefaultOptions);
}
