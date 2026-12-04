using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.TestSupport;

// Shared by codec tests, SQLite integration tests, and the consumer of freshly packed NuGet files.
internal static class MarkdownConversationFixture
{
    internal static readonly byte[] AttachmentBytes = [0, 1, 2, 128, 255];

    internal static ConversationData Create()
    {
        DateTimeOffset created = new(2026, 12, 1, 10, 30, 15, TimeSpan.FromHours(-8));
        AdditionalPropertiesDictionary opaque = new()
        {
            ["application.private"] = JsonSerializer.SerializeToElement(new
            {
                storedPath = @"C:\private\original", nullable = (string?)null,
                unknown = new { values = new object[] { 42, true, "東京🙂" } },
                replayEnvelope = new { protocol = "opaque", payload = "private-replay-payload" }
            }),
            ["nullable"] = null
        };
        ChatMessage[] messages =
        [
            new(ChatRole.System, "Keep the answer readable."),
            new(new ChatRole("developer"), "Preserve paragraphs, lists, tables, and links."),
            new(ChatRole.User,
            [
                new TextContent("First question line.\nSecond question line.\n\n- First item\n- Second item\n\n" +
                                "[Reference](https://example.com/guide)\n\n```text\nquoted code\n```\n\n" +
                                "Original text: correlation_id=keep-this-visible"),
                new DataContent(AttachmentBytes, "image/png") { Name = "photo.png", AdditionalProperties = opaque },
                new UriContent("https://private.example/original.pdf", "application/pdf"),
                new HostedFileContent("private-hosted-file") { Name = "report.pdf", SizeInBytes = 42, CreatedAt = created }
            ]),
            new(ChatRole.Assistant,
            [
                new TextReasoningContent("Check the source.\n\n1. Read it.\n2. Compare the values.")
                { ProtectedData = "private-protected-reasoning", AdditionalProperties = opaque },
                new TextContent("Paragraph one.\n\nParagraph two with [a link](https://example.com).\n\n" +
                                "- Alpha\n- Beta\n\n| Item | Value |\n| --- | --- |\n| Answer | 42 |\n\n" +
                                "```csharp\nvar answer = 42;\n```"),
                new FunctionCallContent("private-function-call", "lookup", new Dictionary<string, object?> { ["secret"] = "private-arguments" }),
                new CodeInterpreterToolCallContent("private-code-call")
                { Inputs = [new DataContent(new byte[] { 115, 101, 99, 114, 101, 116 }, "text/x-python")] }
            ]),
            new(ChatRole.Tool,
            [
                new FunctionResultContent("private-function-call", "Readable tool result.\n\n- Result item"),
                new FunctionResultContent("private-function-call", JsonSerializer.SerializeToElement(new { secret = "private-structured-result" })),
                new CodeInterpreterToolResultContent("private-code-call") { Outputs = [new TextContent("Computed output: 42")] }
            ]),
            new(new ChatRole("critic*"),
            [
                new TextContent("Custom role feedback."),
                new AIContent { AdditionalProperties = opaque },
                new ErrorContent("Readable error")
            ]),
            new(ChatRole.Assistant, (string?)null),
            new(ChatRole.User, [new TextContent("")]),
            new(ChatRole.Assistant,
            [
                new TextContent("```text\nAn unfinished assistant fence"),
                new TextReasoningContent("Reasoning after unfinished code."),
                new DataContent(new byte[] { 3 }, "application/octet-stream") { Name = "data.bin" }
            ]),
            new(ChatRole.User, "~~~~text\nAn unfinished quoted fence")
        ];
        for (int i = 0; i < messages.Length; i++)
        {
            messages[i].MessageId = new Guid($"20000000-0000-0000-0000-{i + 1:D12}").ToString();
            messages[i].CreatedAt = created.AddSeconds(i);
            messages[i].AuthorName = "private-author";
            messages[i].AdditionalProperties = opaque;
        }
        return new(new Guid("10000000-0000-0000-0000-000000000001"), "Markdown [sample]\n東京", "/Exact/東京/ Space ",
            created, created.AddTicks(123), true, true, messages);
    }
}
