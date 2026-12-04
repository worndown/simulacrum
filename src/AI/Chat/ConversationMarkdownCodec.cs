using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat;

/// <summary>
/// Provider-independent conversation Markdown. The display is adapted from Chatterbox's role
/// headings and user quotes; only the trailing encoded payload is authoritative on import.
/// </summary>
/// <remarks>
/// Uses the same durable JSON contract as SQLite. Runtime RawRepresentation objects and live
/// exceptions are excluded by that contract; application properties and stored replay envelopes
/// remain opaque and are preserved. No presentation types or legacy Chatterbox formats are used.
/// </remarks>
internal static class ConversationMarkdownCodec
{
    internal const int SchemaVersion = 1;
    internal const string FooterPrefix = "<!-- simulacrum-conversation:";

    private static readonly Regex Fence = new(
        @"^(?<quote>(?: {0,3}> ?)*)(?:(?<indent> {0,3})(?<list>(?:[-+*]|\d{1,9}[.)]) +))?(?<space> {0,3})(?<fence>`{3,}|~{3,})(?<tail>.*)$",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Encodes every durable conversation field and renders a readable document.
    /// </summary>
    public static string Encode(ConversationData conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        string payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
            new Payload(SchemaVersion, conversation), AIJsonUtilities.DefaultOptions));

        StringBuilder document = new();
        document.Append("# ").Append(EscapeInline(conversation.Name ?? "", "Conversation")).Append("\n\n");
        Dictionary<string, string> toolNames = new(StringComparer.Ordinal);

        if (conversation.Messages.Count == 0)
        {
            document.Append("_No messages._\n\n");
        }

        foreach (ChatMessage message in conversation.Messages)
        {
            document.Append("## ").Append(RoleLabel(message.Role)).Append("\n\n");
            StringBuilder body = new();
            bool labelResponses = message.Role == ChatRole.Assistant &&
                                  message.Contents.Any(content => content is TextReasoningContent);
            AppendContents(body, message.Contents, toolNames, labelResponses);
            if (body.Length == 0)
            {
                body.Append("_Empty message._\n");
            }

            if (message.Role == ChatRole.User)
            {
                using StringReader lines = new(body.ToString());
                while (lines.ReadLine() is { } line)
                {
                    document.Append(line.Length == 0 ? ">" : "> " + line).Append('\n');
                }
            }
            else
            {
                document.Append(body);
            }

            document.Append('\n');
        }

        document.Append(FooterPrefix).Append(payload).Append(" -->\n");
        return document.ToString();
    }

    /// <summary>
    /// Decodes the trailing version-1 payload, ignoring edits to the visible body.
    /// </summary>
    public static ConversationData Decode(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        string document = markdown.TrimEnd();
        int footer = document.LastIndexOf(FooterPrefix, StringComparison.Ordinal);
        if (footer < 0 || (footer > 0 && document[footer - 1] != '\n') || !document.EndsWith(" -->", StringComparison.Ordinal))
        {
            throw new FormatException("The document has no valid trailing Simulacrum conversation payload.");
        }
        string payload = document[(footer + FooterPrefix.Length)..^4];
        if (payload.Length == 0 || payload.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('+' or '/' or '=')))
        {
            throw new FormatException("The conversation payload is not valid Base64.");
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(payload);
            using JsonDocument json = JsonDocument.Parse(bytes);
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty(JsonName(nameof(Payload.Version)), out JsonElement version) ||
                !version.TryGetInt32(out int schemaVersion))
            {
                throw new FormatException("The conversation payload has no valid schema version.");
            }

            if (schemaVersion != SchemaVersion)
            {
                throw new NotSupportedException($"Unsupported conversation Markdown schema version: {schemaVersion}.");
            }

            JsonElement data = root.GetProperty(JsonName(nameof(Payload.Conversation)));
            RequireFields(data, nameof(ConversationData.Id), nameof(ConversationData.Path),
                nameof(ConversationData.CreatedAt), nameof(ConversationData.UpdatedAt),
                nameof(ConversationData.IsFavorite), nameof(ConversationData.IsArchived), nameof(ConversationData.Messages));
            foreach (JsonElement message in data.GetProperty(JsonName(nameof(ConversationData.Messages))).EnumerateArray())
            {
                RequireFields(message, nameof(ChatMessage.Role), nameof(ChatMessage.Contents));
            }

            ConversationData conversation = data.Deserialize<ConversationData>(AIJsonUtilities.DefaultOptions)
                ?? throw new FormatException("The conversation payload is empty.");
            if (conversation.Path is null ||
                conversation.Messages is null ||
                conversation.Messages.Any(m => m is null || string.IsNullOrWhiteSpace(m.Role.Value) || m.Contents.Any(c => c is null)))
            {
                throw new FormatException("The conversation payload contains invalid messages or metadata.");
            }

            return conversation;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or
                                          InvalidOperationException or KeyNotFoundException)
        {
            throw new FormatException("The conversation Markdown payload is malformed.", exception);
        }
    }

    private static void RequireFields(JsonElement value, params string[] fields)
    {
        foreach (string field in fields)
        {
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty(JsonName(field), out JsonElement property) || property.ValueKind == JsonValueKind.Null)
            {
                throw new FormatException($"The conversation payload is missing '{field}'.");
            }
        }
    }

    private static string JsonName(string name) => AIJsonUtilities.DefaultOptions.PropertyNamingPolicy?.ConvertName(name) ?? name;

    private static string RoleLabel(ChatRole role) => role.Value switch
    {
        "user" => "User",
        "assistant" => "Assistant",
        "system" => "System",
        "developer" => "Developer",
        "tool" => "Tool",
        _ => EscapeInline(role.Value, "Message")
    };

    private static void AppendContents(StringBuilder body, IEnumerable<AIContent> contents,
        Dictionary<string, string> toolNames, bool labelResponses = false)
    {
        // Consecutive text parts form one Markdown run, including fences spanning part boundaries.
        StringBuilder text = new();
        foreach (AIContent content in contents)
        {
            if (content is TextContent part)
            {
                text.Append(part.Text);
                continue;
            }

            FlushText();
            AppendContent(body, content, toolNames);
        }

        FlushText();
        return;

        void FlushText()
        {
            if (text.Length > 0)
            {
                if (labelResponses)
                {
                    Label(body, "Response");
                }

                AppendText(body, text.ToString());
                text.Clear();
            }
        }
    }

    private static void AppendContent(StringBuilder body, AIContent content, Dictionary<string, string> toolNames)
    {
        switch (content)
        {
            case TextContent text:
                AppendText(body, text.Text);
                break;
            case TextReasoningContent reasoning:
                Label(body, "Reasoning");
                AppendText(body, string.IsNullOrEmpty(reasoning.Text) ? "_Reasoning is unavailable._" : reasoning.Text);
                break;
            case FunctionCallContent call:
                toolNames[call.CallId] = call.Name;
                Label(body, "Tool call: " + EscapeInline(call.Name));
                AppendText(body, "_Tool arguments are encoded._");
                break;
            case FunctionResultContent result:
                Label(body, ResultLabel(result.CallId, toolNames));
                AppendResult(body, result.Result, toolNames);
                break;
            case McpServerToolCallContent call:
                toolNames[call.CallId] = call.Name;
                Label(body, "Tool call: " + EscapeInline(call.Name));
                AppendText(body, "_Tool arguments are encoded._");
                break;
            case ToolCallContent call:
                string name = call switch
                {
                    CodeInterpreterToolCallContent => "Code interpreter",
                    WebSearchToolCallContent => "Web search",
                    ImageGenerationToolCallContent => "Image generation",
                    _ => "Tool"
                };
                toolNames[call.CallId] = name;
                Label(body, "Tool call: " + name);
                AppendText(body, "_Tool inputs are encoded._");
                break;
            case ToolResultContent result:
                Label(body, ResultLabel(result.CallId, toolNames));
                IList<AIContent>? outputs = result switch
                {
                    CodeInterpreterToolResultContent code => code.Outputs,
                    WebSearchToolResultContent search => search.Outputs,
                    ImageGenerationToolResultContent image => image.Outputs,
                    McpServerToolResultContent mcp => mcp.Outputs,
                    _ => null
                };
                if (outputs is { Count: > 0 })
                {
                    AppendContents(body, outputs, toolNames);
                }
                else
                {
                    AppendText(body, "_Tool result is encoded._");
                }
                break;
            case DataContent data:
                AppendText(body, $"Attachment: {EscapeInline(data.Name, "Embedded file")} ({EscapeInline(data.MediaType)}).");
                break;
            case UriContent uri:
                AppendText(body, $"Attachment: referenced content ({EscapeInline(uri.MediaType)}).");
                break;
            case HostedFileContent file:
                AppendText(body, "Attachment: " + EscapeInline(file.Name, "Hosted file") + ".");
                break;
            case HostedVectorStoreContent:
                AppendText(body, "_Vector store attachment._");
                break;
            case ErrorContent error:
                Label(body, "Error");
                AppendText(body, string.IsNullOrEmpty(error.Message) ? "_Error details are encoded._" : error.Message);
                break;
            case UsageContent:
                AppendText(body, "_Usage information is encoded._");
                break;
            case InputRequestContent:
                AppendText(body, "_Input requested; details are encoded._");
                break;
            case InputResponseContent:
                AppendText(body, "_Input response; details are encoded._");
                break;
            default:
                AppendText(body, "_Content has no readable representation._");
                break;
        }
    }

    private static string ResultLabel(string callId, Dictionary<string, string> names)
        => names.TryGetValue(callId, out string? name) ? "Tool result: " + EscapeInline(name) : "Tool result";

    private static void AppendResult(StringBuilder body, object? result, Dictionary<string, string> names)
    {
        switch (result)
        {
            case null:
                AppendText(body, "_No result._");
                break;
            case string text:
                AppendText(body, text.Length == 0 ? "_Empty result._" : text);
                break;
            case JsonElement { ValueKind: JsonValueKind.String } json:
                AppendResult(body, json.GetString(), names);
                break;
            case JsonElement { ValueKind: JsonValueKind.Null }:
                AppendText(body, "_No result._");
                break;
            case JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } scalar:
                AppendText(body, scalar.GetRawText());
                break;
            case bool boolean:
                AppendText(body, boolean ? "true" : "false");
                break;
            case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                AppendText(body, Convert.ToString(result, CultureInfo.InvariantCulture)!);
                break;
            case TextContent text:
                AppendResult(body, text.Text, names);
                break;
            case AIContent content:
                AppendContent(body, content, names);
                break;
            case IEnumerable<AIContent> contents:
                int start = body.Length;
                AppendContents(body, contents, names);
                if (body.Length == start)
                {
                    AppendText(body, "_Empty result._");
                }
                break;
            default:
                AppendText(body, "_Structured result is encoded._");
                break;
        }
    }

    private static void Label(StringBuilder body, string label)
    {
        if (body.Length > 0)
        {
            body.Append('\n');
        }
        body.Append("**").Append(label).Append("**\n\n");
    }

    private static void AppendText(StringBuilder body, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (body.Length > 0 && (body.Length < 2 || body[^2] != '\n'))
        {
            body.Append('\n');
        }

        // Close display-only unmatched fences before any generated content, without mutating the
        // authoritative text. Match both CommonMark fence characters, lengths, quotes, and lists.
        char marker = '\0';
        int length = 0;
        int quoteDepth = 0;
        int listIndent = 0;
        string prefix = "";
        StringBuilder display = new();
        using StringReader lines = new(text);
        while (lines.ReadLine() is { } sourceLine)
        {
            int lineStart = display.Length;
            display.Append(sourceLine).Append('\n');
            // Expand tab stops only for fence detection, retaining the original display text.
            string line = ExpandTabs(sourceLine);
            if (marker != '\0')
            {
                if (TryStripContainer(line, quoteDepth, listIndent, out string remainder))
                {
                    if (IsClosingFence(remainder, marker, length))
                    {
                        marker = '\0';
                        // Renderers differ on Unicode whitespace after a closing delimiter.
                        // Remove it in the display so the fence closes consistently everywhere.
                        display.Length = lineStart;
                        display.Append(sourceLine.TrimEnd()).Append('\n');
                    }

                    continue;
                }

                // A fenced block in a quote or list ends when that container ends.
                marker = '\0';
            }

            Match fence = Fence.Match(line);
            if (!fence.Success)
            {
                continue;
            }

            string run = fence.Groups["fence"].Value;
            string tail = fence.Groups["tail"].Value;
            if (run[0] == '`' && tail.Contains('`'))
            {
                continue;
            }

            marker = run[0];
            length = run.Length;
            quoteDepth = fence.Groups["quote"].Value.Count(ch => ch == '>');
            listIndent = fence.Groups["indent"].Length + fence.Groups["list"].Length;
            prefix = fence.Groups["quote"].Value + new string(' ', listIndent) + fence.Groups["space"].Value;
        }

        body.Append(display);
        if (marker != '\0')
        {
            body.Append(prefix).Append(marker, length).Append('\n');
        }
    }

    private static bool TryStripContainer(string line, int quoteDepth, int listIndent, out string remainder)
    {
        int offset = 0;
        for (int i = 0; i < quoteDepth; i++)
        {
            int spaces = 0;
            while (offset < line.Length && line[offset] == ' ' && spaces < 3)
            {
                offset++;
                spaces++;
            }

            if (offset == line.Length || line[offset++] != '>')
            {
                remainder = "";
                return false;
            }

            if (offset < line.Length && line[offset] == ' ')
            {
                offset++;
            }
        }

        remainder = line[offset..];
        if (string.IsNullOrWhiteSpace(remainder))
        {
            return true;
        }

        if (remainder.Length < listIndent || remainder.Take(listIndent).Any(ch => ch != ' '))
        {
            return false;
        }

        remainder = remainder[listIndent..];
        return true;
    }

    private static bool IsClosingFence(string line, char marker, int length)
    {
        int offset = 0;
        while (offset < line.Length && line[offset] == ' ' && offset < 3)
        {
            offset++;
        }
        int start = offset;
        while (offset < line.Length && line[offset] == marker)
        {
            offset++;
        }
        return offset - start >= length && string.IsNullOrWhiteSpace(line[offset..]);
    }

    private static string ExpandTabs(string line)
    {
        if (!line.Contains('\t'))
        {
            return line;
        }
        StringBuilder expanded = new();
        foreach (char ch in line)
        {
            if (ch == '\t')
            {
                expanded.Append(' ', 4 - expanded.Length % 4);
            }
            else
            {
                expanded.Append(ch);
            }
        }
        return expanded.ToString();
    }

    private static string EscapeInline(string? value, string fallback = "")
    {
        StringBuilder escaped = new();
        foreach (char ch in (value ?? "").Trim())
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                escaped.Append(' ');
            }
            else
            {
                if ("\\`*_{}[]()#+-.!|<>&~^$".Contains(ch))
                {
                    escaped.Append('\\');
                }
                escaped.Append(ch);
            }
        }
        string result = escaped.ToString();
        return string.IsNullOrWhiteSpace(result) ? fallback : result;
    }

    private sealed record Payload(int Version, ConversationData Conversation);
}
