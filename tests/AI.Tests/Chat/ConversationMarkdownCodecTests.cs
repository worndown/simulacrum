using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationMarkdownCodecTests
{
    [TestMethod]
    public void RoundTrip_PreservesCompleteDurableConversationAndOpaqueProperties()
    {
        DateTimeOffset created = new(2026, 12, 1, 10, 30, 15, TimeSpan.FromHours(-8));
        byte[] bytes = [0, 1, 2, 128, 255];
        AdditionalPropertiesDictionary properties = new()
        {
            ["application.private"] = JsonSerializer.SerializeToElement(new
            {
                timestamp = created, storedPath = @"C:\private\snapshot", attachments = new[] { "original/source" },
                replayEnvelope = new { protocol = "opaque", payload = "provider-replay" }, unknown = new { value = "東京" }
            }),
            ["nullable"] = null
        };
        ChatMessage user = new(ChatRole.User,
        [
            new TextContent("Original text: correlation_id=must-stay-visible\r\n\r\n[link](https://example.com)"),
            new DataContent(bytes, "image/png") { Name = "photo.png", AdditionalProperties = properties },
            new UriContent("https://private.example/attachment", "application/pdf"),
            new HostedFileContent("private-file-id") { Name = "report.pdf", CreatedAt = created, SizeInBytes = 42 }
        ]) { MessageId = Guid.NewGuid().ToString(), CreatedAt = created, AuthorName = "Ada", AdditionalProperties = properties };
        ChatMessage assistant = new(ChatRole.Assistant,
        [
            new TextReasoningContent("Think\n\n- Carefully") { ProtectedData = "protected-reasoning", AdditionalProperties = properties },
            new FunctionCallContent("private-call-id", "lookup", new Dictionary<string, object?> { ["secret"] = "private-arguments" })
            { AdditionalProperties = properties },
            new TextContent("Answer") { AdditionalProperties = properties }
        ]) { MessageId = Guid.NewGuid().ToString(), CreatedAt = created.AddSeconds(1), AdditionalProperties = properties };
        ChatMessage tool = new(ChatRole.Tool,
        [new FunctionResultContent("private-call-id", JsonSerializer.SerializeToElement(new { secret = "private-result" }))])
        { MessageId = Guid.NewGuid().ToString() };
        ConversationData original = new(Guid.NewGuid(), "A title\nwith lines", "/Exact/東京/ Space ",
            created, created.AddTicks(123), true, true, [user, assistant, tool]);

        string markdown = ConversationMarkdownCodec.Encode(original);
        ConversationData restored = ConversationMarkdownCodec.Decode(markdown);

        Assert.AreEqual(Json(original), Json(restored));
        CollectionAssert.AreEqual(bytes, ((DataContent)restored.Messages[0].Contents[1]).Data.ToArray());
        Assert.AreEqual(original.CreatedAt.Offset, restored.CreatedAt.Offset);
        Assert.AreEqual(original.UpdatedAt.Ticks, restored.UpdatedAt.Ticks);
        Assert.AreEqual(user.CreatedAt, restored.Messages[0].CreatedAt);
        Assert.AreEqual("protected-reasoning", ((TextReasoningContent)restored.Messages[1].Contents[0]).ProtectedData);

        string visible = Visible(markdown);
        foreach (string hidden in new[] { original.Id.ToString(), user.MessageId!, original.Path, created.ToString("O"),
                     "private-call-id", "private-arguments", "private-result", "private-file-id", "protected-reasoning",
                     "application.private", "provider-replay", "storedPath", "replayEnvelope", "private.example", "$type" })
        {
            Assert.IsFalse(visible.Contains(hidden, StringComparison.Ordinal), $"Internal field leaked: {hidden}");
        }
        StringAssert.Contains(visible, "correlation_id=must-stay-visible");
        StringAssert.Contains(visible, "Attachment: photo\\.png (image/png).");
        StringAssert.Contains(visible, "**Tool call: lookup**");
        StringAssert.Contains(visible, "**Tool result: lookup**");
        StringAssert.Contains(visible, "_Structured result is encoded._");

        string encoded = markdown[(markdown.LastIndexOf(ConversationMarkdownCodec.FooterPrefix, StringComparison.Ordinal) +
                                  ConversationMarkdownCodec.FooterPrefix.Length)..].Trim();
        using JsonDocument payload = JsonDocument.Parse(Convert.FromBase64String(encoded[..^4]));
        Assert.AreEqual(1, payload.RootElement.GetProperty("version").GetInt32());
        StringAssert.Contains(payload.RootElement.GetRawText(), "provider-replay");
    }

    [TestMethod]
    public void Encode_RendersAllRolesAndPreservesMarkdownAndContentOrder()
    {
        const string rich = "Paragraph one.\n\nParagraph two with [link](https://example.com).\n\n" +
                            "- First\n- Second\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n```csharp\nvar x = 1;\n```";
        ConversationData data = Data(
            new ChatMessage(ChatRole.System, "System instruction"),
            new ChatMessage(new ChatRole("developer"), "Developer instruction"),
            new ChatMessage(ChatRole.User, "Question\n\n- One\n- Two\n\n```text\nquoted code\n```"),
            new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("Reason first"), new TextContent(rich)]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("orphan-id", "Tool output\n\n- Result")]),
            new ChatMessage(new ChatRole("critic*\n"), "Custom role text"),
            new ChatMessage(ChatRole.Assistant, (string?)null),
            new ChatMessage(ChatRole.User, [new TextContent("")]),
            new ChatMessage(ChatRole.Assistant, [new AIContent(), new ErrorContent("Readable error")]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("json-text", JsonSerializer.SerializeToElement("JSON string result"))]));

        string visible = Visible(ConversationMarkdownCodec.Encode(data));

        StringAssert.Contains(visible, "## System\n\nSystem instruction");
        StringAssert.Contains(visible, "## Developer\n\nDeveloper instruction");
        StringAssert.Contains(visible, "> Question\n>\n> - One\n> - Two\n>\n> ```text\n> quoted code\n> ```");
        StringAssert.Contains(visible, rich);
        StringAssert.Contains(visible, "## Assistant\n\n**Reasoning**\n\nReason first\n\n**Response**\n\n" + rich);
        StringAssert.Contains(visible, "## Tool\n\n**Tool result**\n\nTool output\n\n- Result");
        StringAssert.Contains(visible, "## critic\\*\n\nCustom role text");
        StringAssert.Contains(visible, "## Assistant\n\n_Empty message._");
        StringAssert.Contains(visible, "> _Empty message._");
        StringAssert.Contains(visible, "_Content has no readable representation._\n\n**Error**\n\nReadable error");
        StringAssert.Contains(visible, "JSON string result");
        Assert.IsLessThan(visible.IndexOf("Reason first", StringComparison.Ordinal), visible.IndexOf("System instruction", StringComparison.Ordinal));
        Assert.IsLessThan(visible.IndexOf("Tool output", StringComparison.Ordinal), visible.IndexOf("Reason first", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Encode_LabelsAssistantTextRunsAroundReasoningAndTools()
    {
        ConversationData data = Data(new ChatMessage(ChatRole.Assistant,
        [
            new TextContent("Before "), new TextContent("reasoning."),
            new TextReasoningContent("First reason"),
            new TextContent("```csharp\nvar "), new TextContent("x = 1;\n```"),
            new FunctionCallContent("call", "lookup"),
            new FunctionResultContent("call", new AIContent[] { new TextContent("Tool output") }),
            new TextContent("After tool"),
            new TextReasoningContent("Second reason"),
            new TextContent("Final answer")
        ]));

        string markdown = ConversationMarkdownCodec.Encode(data);

        Assert.AreEqual("# Title\n\n## Assistant\n\n**Response**\n\nBefore reasoning.\n\n" +
                        "**Reasoning**\n\nFirst reason\n\n**Response**\n\n```csharp\nvar x = 1;\n```\n\n" +
                        "**Tool call: lookup**\n\n_Tool arguments are encoded._\n\n" +
                        "**Tool result: lookup**\n\nTool output\n\n**Response**\n\nAfter tool\n\n" +
                        "**Reasoning**\n\nSecond reason\n\n**Response**\n\nFinal answer\n\n", Visible(markdown));
        Assert.AreEqual(Json(data), Json(ConversationMarkdownCodec.Decode(markdown)));
    }

    [TestMethod]
    public void Encode_DoesNotLabelOrdinaryRepliesOtherRolesOrEmptyText()
    {
        ConversationData data = Data(
            new ChatMessage(ChatRole.User, [new TextReasoningContent("User reasoning"), new TextContent("Question")]),
            new ChatMessage(ChatRole.Assistant, "Ordinary reply"),
            new ChatMessage(ChatRole.Assistant, [new TextReasoningContent(null)]),
            new ChatMessage(ChatRole.Assistant, [new TextContent(""), new TextReasoningContent("Reason"), new TextContent("")]),
            new ChatMessage(ChatRole.Assistant, (string?)null));

        string visible = Visible(ConversationMarkdownCodec.Encode(data));

        Assert.IsFalse(visible.Contains("**Response**", StringComparison.Ordinal));
        StringAssert.Contains(visible, "## Assistant\n\nOrdinary reply");
        StringAssert.Contains(visible, "**Reasoning**\n\n_Reasoning is unavailable._");
        StringAssert.Contains(visible, "## Assistant\n\n_Empty message._");
    }

    [TestMethod]
    public void Encode_RendersHostedToolsWithoutExposingIdsOrInputs()
    {
        ConversationData data = Data(new ChatMessage(ChatRole.Assistant,
        [
            new TextReasoningContent("Check tool outputs"),
            new CodeInterpreterToolCallContent("private-code") { Inputs = [new DataContent(Encoding.UTF8.GetBytes("secret code"), "text/x-python")] },
            new CodeInterpreterToolResultContent("private-code") { Outputs = [new TextContent("Readable output"), new HostedFileContent("secret-file")] },
            new WebSearchToolCallContent("private-search"), new WebSearchToolResultContent("private-search") { Outputs = [new TextContent("Search result")] },
            new McpServerToolCallContent("private-mcp", "remote_lookup", "secret-server"),
            new McpServerToolResultContent("private-mcp") { Outputs = [new TextContent("MCP output")] },
            new ImageGenerationToolCallContent("private-image"), new ImageGenerationToolResultContent("private-image"),
            new TextContent("Answer")
        ]));

        string visible = Visible(ConversationMarkdownCodec.Encode(data));

        foreach (string name in new[] { "Code interpreter", "Web search", "remote\\_lookup", "Image generation" })
        {
            StringAssert.Contains(visible, "**Tool call: " + name + "**");
            StringAssert.Contains(visible, "**Tool result: " + name + "**");
        }
        foreach (string output in new[] { "Readable output", "Search result", "MCP output", "Attachment: Hosted file." })
        {
            StringAssert.Contains(visible, output);
        }
        Assert.IsFalse(visible.Contains("private-", StringComparison.Ordinal));
        Assert.IsFalse(visible.Contains("secret", StringComparison.Ordinal));
        Assert.AreEqual(1, visible.Split("**Response**", StringSplitOptions.None).Length - 1);
        StringAssert.Contains(visible, "**Response**\n\nAnswer");
        Assert.AreEqual(Json(data), Json(ConversationMarkdownCodec.Decode(ConversationMarkdownCodec.Encode(data))));
    }

    [TestMethod]
    public void Encode_RendersReadableScalarResultsAndDescribesEmptyResults()
    {
        ConversationData data = Data(new ChatMessage(ChatRole.Tool,
        [new FunctionResultContent("number", 42), new FunctionResultContent("boolean", true),
            new FunctionResultContent("json-number", JsonSerializer.SerializeToElement(123)),
            new FunctionResultContent("json-boolean", JsonSerializer.SerializeToElement(false)),
            new FunctionResultContent("null", null), new FunctionResultContent("json-null", JsonSerializer.SerializeToElement<object?>(null)),
            new FunctionResultContent("empty-text", new TextContent("")), new FunctionResultContent("empty-list", Array.Empty<AIContent>())]));

        string visible = Visible(ConversationMarkdownCodec.Encode(data));
        foreach (string result in new[] { "42", "true", "123", "false", "_No result._", "_Empty result._" })
        {
            StringAssert.Contains(visible, "**Tool result**\n\n" + result);
        }
    }

    [TestMethod]
    [DataRow("```csharp\nvar x = 1;", "```")]
    [DataRow("~~~~text\n```\ncode", "~~~~")]
    [DataRow("````\n```\ncode", "````")]
    [DataRow("  ```\n  code", "  ```")]
    [DataRow("> ```\n> code", "> ```")]
    [DataRow("- ```\n  code", "  ```")]
    [DataRow("```\n    ```\nstill code", "```")]
    [DataRow("```\n> ```\nstill code", "```")]
    [DataRow("```\n``` trailing text\nstill code", "```")]
    [DataRow("- ```\n      ```\n  still code", "  ```")]
    public void Encode_ClosesUnmatchedFencesBeforeGeneratedSections(string original, string closing)
    {
        ConversationData data = Data(
            new ChatMessage(ChatRole.Assistant, [new TextContent(original), new TextReasoningContent(original),
                new TextContent("Response after unfinished reasoning."), new DataContent(new byte[] { 1 }, "image/png")]),
            new ChatMessage(ChatRole.User, original));

        string markdown = ConversationMarkdownCodec.Encode(data);
        string visible = Visible(markdown);

        StringAssert.Contains(visible, original + "\n" + closing + "\n\n**Reasoning**");
        StringAssert.Contains(visible, original + "\n" + closing +
                                       "\n\n**Response**\n\nResponse after unfinished reasoning.\n\nAttachment:");
        Assert.IsTrue(visible.TrimEnd().EndsWith("> " + closing, StringComparison.Ordinal));
        Assert.AreEqual(Json(data), Json(ConversationMarkdownCodec.Decode(markdown)));
    }

    [TestMethod]
    public void Encode_KeepsFencesSpanningConsecutiveTextPartsAndDoesNotRecloseMatchedFences()
    {
        ConversationData data = Data(new ChatMessage(ChatRole.Assistant,
        [new TextContent("```csharp\nvar "), new TextContent("x = 1;\n```"), new TextContent("\n\nAfter code.")]));

        Assert.AreEqual("# Title\n\n## Assistant\n\n```csharp\nvar x = 1;\n```\n\nAfter code.\n\n",
            Visible(ConversationMarkdownCodec.Encode(data)));
    }

    [TestMethod]
    public void Encode_NormalizesClosingFenceWhitespaceOnlyInDisplay()
    {
        const string original = "```\ncode\n```\u00a0";
        ConversationData data = Data(new ChatMessage(ChatRole.Assistant, [new TextContent(original), new TextReasoningContent("Reason")]));
        string markdown = ConversationMarkdownCodec.Encode(data);

        Assert.AreEqual("# Title\n\n## Assistant\n\n**Response**\n\n```\ncode\n```\n\n**Reasoning**\n\nReason\n\n", Visible(markdown));
        Assert.AreEqual(original, ((TextContent)ConversationMarkdownCodec.Decode(markdown).Messages[0].Contents[0]).Text);
    }

    [TestMethod]
    [DataRow(null, "Conversation")]
    [DataRow("", "Conversation")]
    [DataRow(" \t\n", "Conversation")]
    [DataRow("# Title\r\n[link] <script> &copy; `code`\\end", "\\# Title  \\[link\\] \\<script\\> \\&copy; \\`code\\`\\\\end")]
    [DataRow("line\u0085two\u2028three", "line two three")]
    [DataRow("~~strike~~ ^power^ $math$", "\\~\\~strike\\~\\~ \\^power\\^ \\$math\\$")]
    public void Encode_EscapesSingleLineTitleAndPreservesOriginalName(string? title, string display)
    {
        ConversationData data = Data() with { Name = title };
        string markdown = ConversationMarkdownCodec.Encode(data);

        Assert.AreEqual($"# {display}\n\n_No messages._\n\n", Visible(markdown));
        Assert.AreEqual(title, ConversationMarkdownCodec.Decode(markdown).Name);
    }

    [TestMethod]
    public void Decode_UsesOnlyTheTrailingPayloadAndIgnoresVisibleEdits()
    {
        ConversationData data = Data(new ChatMessage(ChatRole.User, "<!-- simulacrum-conversation:invalid -->"));
        string markdown = ConversationMarkdownCodec.Encode(data);
        string footer = markdown[markdown.LastIndexOf(ConversationMarkdownCodec.FooterPrefix, StringComparison.Ordinal)..];

        Assert.AreEqual(Json(data), Json(ConversationMarkdownCodec.Decode("# Edited\n\nDeleted all visible messages.\n\n" + footer + " \r\n")));
    }

    [TestMethod]
    public void Encode_UsesDurableContractWithoutTraversingRuntimeObjects()
    {
        object raw = new UnserializableRuntimeObject();
        ConversationData data = Data(new ChatMessage(ChatRole.Assistant,
        [new TextContent("Text") { RawRepresentation = raw }, new FunctionResultContent("call", "result") { Exception = new Exception("private exception"), RawRepresentation = raw }])
        { RawRepresentation = raw });

        ConversationData restored = ConversationMarkdownCodec.Decode(ConversationMarkdownCodec.Encode(data));

        Assert.IsNull(restored.Messages[0].RawRepresentation);
        Assert.IsNull(restored.Messages[0].Contents[0].RawRepresentation);
        Assert.IsNull(((FunctionResultContent)restored.Messages[0].Contents[1]).Exception);
        Assert.AreEqual(Json(data), Json(restored));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(2)]
    public void Decode_RejectsUnsupportedVersions(int version)
    {
        Assert.ThrowsExactly<NotSupportedException>(() => ConversationMarkdownCodec.Decode(ExportJson($"{{\"version\":{version}}}")));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("# Ordinary Markdown")]
    [DataRow("<!-- chatterbox-export:v2:e30= -->")]
    [DataRow("<!-- simulacrum-conversation:abc -->")]
    [DataRow("<!-- simulacrum-conversation:!@#$ -->")]
    [DataRow("<!-- simulacrum-conversation:e30= -->\nMore text")]
    public void Decode_RejectsMissingMalformedAndNonTrailingFooters(string markdown)
        => Assert.ThrowsExactly<FormatException>(() => ConversationMarkdownCodec.Decode(markdown));

    [TestMethod]
    [DataRow("not json")]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("{}")]
    [DataRow("{\"version\":\"1\"}")]
    [DataRow("{\"version\":1}")]
    [DataRow("{\"version\":1,\"conversation\":null}")]
    [DataRow("{\"version\":1,\"conversation\":{}}")]
    public void Decode_RejectsMalformedPayloads(string json)
        => Assert.ThrowsExactly<FormatException>(() => ConversationMarkdownCodec.Decode(ExportJson(json)));

    [TestMethod]
    public void Decode_RejectsInvalidUtf8()
        => Assert.ThrowsExactly<FormatException>(() => ConversationMarkdownCodec.Decode(
            ConversationMarkdownCodec.FooterPrefix + Convert.ToBase64String(new byte[] { 0xff, 0xfe, 0x80 }) + " -->"));

    [TestMethod]
    public void Decode_RejectsIncompleteConversationAndMalformedContent()
    {
        JsonObject original = JsonSerializer.SerializeToNode(new { version = 1, conversation = Data(new ChatMessage(ChatRole.User, "Text")) }, AIJsonUtilities.DefaultOptions)!.AsObject();
        foreach (string field in new[] { "id", "path", "createdAt", "updatedAt", "isFavorite", "isArchived", "messages" })
        {
            JsonObject broken = original.DeepClone().AsObject();
            broken["conversation"]!.AsObject().Remove(field);
            Assert.ThrowsExactly<FormatException>(() => ConversationMarkdownCodec.Decode(ExportJson(broken.ToJsonString())), field);
        }
        foreach (string field in new[] { "role", "contents" })
        {
            JsonObject broken = original.DeepClone().AsObject();
            broken["conversation"]!["messages"]![0]!.AsObject().Remove(field);
            Assert.ThrowsExactly<FormatException>(() => ConversationMarkdownCodec.Decode(ExportJson(broken.ToJsonString())), field);
        }
        foreach (string content in new[] { "null", "{\"$type\":\"unknown\"}", "{\"$type\":\"uri\",\"uri\":null}", "{\"$type\":\"data\",\"uri\":\"bad data\"}" })
        {
            JsonObject broken = original.DeepClone().AsObject();
            broken["conversation"]!["messages"]![0]!["contents"] = new JsonArray(JsonNode.Parse(content));
            Assert.ThrowsExactly<FormatException>(() => ConversationMarkdownCodec.Decode(ExportJson(broken.ToJsonString())), content);
        }
    }

    private static ConversationData Data(params ChatMessage[] messages)
        => new(Guid.NewGuid(), "Title", "/", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(1), false, false, messages);

    private static string Json(ConversationData data) => JsonSerializer.Serialize(data, AIJsonUtilities.DefaultOptions);
    private static string Visible(string markdown) => markdown[..markdown.LastIndexOf(ConversationMarkdownCodec.FooterPrefix, StringComparison.Ordinal)];
    private static string ExportJson(string json) => ConversationMarkdownCodec.FooterPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) + " -->";

    private sealed class UnserializableRuntimeObject
    {
        public object Value => throw new InvalidOperationException("Runtime objects must not be inspected.");
    }
}
