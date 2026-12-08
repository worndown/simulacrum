using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Parses complete native responses. All calls are validated before any content escapes.
/// </summary>
internal static partial class LLamaNativeToolParser
{
    /// <summary>
    /// Parses native assistant framing and validates all function calls before returning response content.
    /// </summary>
    internal static ChatMessage Parse(LLamaToolProtocol tools, string raw, IModelInfo model, string responseId, string prefix)
    {
        LLamaNativeTextParser framing = new(tools.Profile, prefix, _ => { });
        framing.Append(raw);
        framing.ValidateTerminal();
        List<AIContent> contents = [];
        int calls = 0;
        string replay;
        if (tools.Profile.Id == "gpt-oss-harmony")
        {
            replay = raw.StartsWith("<|start|>", StringComparison.Ordinal) || raw.StartsWith("<|im_start|>", StringComparison.Ordinal) ? raw : prefix + raw;
            string text = NormalizeHarmony(replay);
            while (text.Length > 0)
            {
                if (!text.StartsWith("<|start|>assistant", StringComparison.Ordinal))
                {
                    throw new JsonException("Expected an assistant Harmony frame.");
                }

                int assistantEnd = "<|start|>assistant".Length;
                if (text.Length > assistantEnd && text[assistantEnd] is not (' ' or '<'))
                {
                    throw new JsonException("Invalid Harmony speaker.");
                }

                int separator = text.IndexOf("<|message|>", StringComparison.Ordinal);
                if (separator < 0)
                {
                    throw new JsonException("Incomplete Harmony header.");
                }

                string header = text["<|start|>assistant".Length..separator];
                Match recipient = Recipient().Match(header);
                if (header.Split("to=", StringSplitOptions.None).Length > 2)
                {
                    throw new JsonException("Ambiguous Harmony function recipients.");
                }

                int channelIndex = header.IndexOf("<|channel|>", StringComparison.Ordinal);
                string channel = channelIndex < 0 ? "" : header[(channelIndex + 11)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                string body = text[(separator + 11)..];
                Match terminal = Terminal().Match(body);
                string payload = terminal.Success ? body[..terminal.Index] : body;
                string end = terminal.Value;
                if (recipient.Success)
                {
                    if (channel is not ("analysis" or "commentary"))
                    {
                        throw new JsonException("Function recipients require an analysis/commentary channel.");
                    }

                    if (end != "<|call|>")
                    {
                        throw new JsonException("A complete function frame must end with the Harmony handoff marker.");
                    }

                    contents.Add(tools.ValidateCall(recipient.Groups[1].Value, JsonElement.Parse(payload), responseId, calls++));
                }
                else
                {
                    if (header.Contains("to=", StringComparison.Ordinal) || end == "<|call|>")
                    {
                        throw new JsonException("Unknown or missing Harmony function recipient.");
                    }

                    if (channel is not ("analysis" or "final" or "commentary" or ""))
                    {
                        throw new JsonException($"Unsupported Harmony channel '{channel}'.");
                    }

                    if (payload.Contains("<|start|>", StringComparison.Ordinal))
                    {
                        throw new JsonException("A Harmony frame is missing its end marker.");
                    }

                    if (payload.Length > 0)
                    {
                        contents.Add(channel == "analysis" ? new TextReasoningContent(payload) : new TextContent(payload));
                    }
                }

                if (!terminal.Success)
                {
                    break; // Ordinary text may end at the output limit.
                }

                text = body[(terminal.Index + terminal.Length)..];
                if (end is "<|return|>" or "<|call|>" && text.Length > 0)
                {
                    throw new JsonException("Unexpected content after a terminal Harmony frame.");
                }
            }
        }
        else
        {
            string bodyPrefix = prefix.StartsWith("<|im_start|>assistant\n", StringComparison.Ordinal) ? prefix["<|im_start|>assistant\n".Length..] : "";
            replay = bodyPrefix + raw;
            string text = replay.TrimEnd();
            foreach (string end in new[] { "<|im_end|>", "<|eot_id|>", "<|eom_id|>", "<|end_of_text|>" })
            {
                if (text.EndsWith(end, StringComparison.Ordinal))
                {
                    text = text[..^end.Length].TrimEnd();
                    break;
                }
            }

            if (text.StartsWith("<|python_tag|>", StringComparison.Ordinal))
            {
                text = text[14..];
            }

            text = text.TrimStart('\r', '\n');
            if (text.StartsWith("<think>", StringComparison.Ordinal))
            {
                int end = text.IndexOf("</think>", StringComparison.Ordinal);
                if (end < 0)
                {
                    if (text.Contains("<tool_call", StringComparison.Ordinal))
                    {
                        throw new JsonException("Incomplete reasoning/tool payload.");
                    }

                    contents.Add(new TextReasoningContent(text[7..].Trim('\r', '\n')));
                    text = "";
                }
                else
                {
                    string reasoning = text[7..end].Trim('\r', '\n');
                    if (!string.IsNullOrWhiteSpace(reasoning))
                    {
                        contents.Add(new TextReasoningContent(reasoning));
                    }

                    text = text[(end + 8)..].TrimStart('\r', '\n');
                }
            }

            if (tools.Profile.Id == "llama3-json")
            {
                if (text.TrimStart().StartsWith('{'))
                {
                    JsonElement value = JsonElement.Parse(text);
                    if (value.TryGetProperty("name", out _) || value.TryGetProperty("parameters", out _))
                    {
                        RequireCallFields(value, "parameters");
                        contents.Add(tools.ValidateCall(value.GetProperty("name").GetString()!, value.GetProperty("parameters"), responseId, calls++));
                        text = "";
                    }
                }

                if (text.Length > 0)
                {
                    contents.Add(new TextContent(text));
                }
            }
            else
            {
                int start = text.IndexOf("<tool_call>", StringComparison.Ordinal);
                if (start < 0)
                {
                    if (text.Contains("<tool_call", StringComparison.Ordinal) || text.Contains("<function=", StringComparison.Ordinal))
                    {
                        throw new JsonException("Incomplete or unframed tool payload.");
                    }

                    if (text.Length > 0)
                    {
                        contents.Add(new TextContent(text));
                    }
                }
                else
                {
                    string answer = text[..start].TrimEnd('\r', '\n');
                    if (answer.Length > 0)
                    {
                        contents.Add(new TextContent(answer));
                    }

                    text = text[start..];
                    while (text.Length > 0)
                    {
                        if (!text.StartsWith("<tool_call>", StringComparison.Ordinal))
                        {
                            throw new JsonException("Unexpected content after a function call.");
                        }

                        string name;
                        JsonElement arguments;
                        if (tools.Profile.Id == "qwen-json")
                        {
                            // Read the JSON value before its closing tag. Tag-looking text inside
                            // quoted arguments belongs to the value, not to protocol framing.
                            byte[] bytes = Encoding.UTF8.GetBytes(text[11..]);
                            Utf8JsonReader reader = new(bytes);
                            using JsonDocument document = JsonDocument.ParseValue(ref reader);
                            JsonElement value = document.RootElement.Clone();
                            RequireCallFields(value, "arguments");
                            name = value.GetProperty("name").GetString()!;
                            arguments = value.GetProperty("arguments");
                            string suffix = Encoding.UTF8.GetString(bytes.AsSpan(checked((int)reader.BytesConsumed))).TrimStart();
                            if (!suffix.StartsWith("</tool_call>", StringComparison.Ordinal))
                            {
                                throw new JsonException("Incomplete tool_call closing marker.");
                            }

                            text = suffix[12..].Trim();
                        }
                        else
                        {
                            int end = text.IndexOf("</tool_call>", StringComparison.Ordinal);
                            if (end < 0)
                            {
                                throw new JsonException("Incomplete tool_call payload.");
                            }

                            (name, arguments) = Xml(tools, text[11..end].Trim());
                            text = text[(end + 12)..].Trim();
                        }

                        contents.Add(tools.ValidateCall(name, arguments, responseId, calls++));
                    }
                }
            }
        }

        if (tools.Required && calls == 0)
        {
            throw new JsonException("A function call is required by ToolMode.");
        }

        if (contents.Count == 0)
        {
            contents.Add(new TextContent(string.Empty));
        }

        return new ChatMessage(ChatRole.Assistant, contents) { RawRepresentation = replay };
    }

    /// <summary>
    /// Converts alternative Harmony token spellings to the parser's canonical framing markers.
    /// </summary>
    internal static string NormalizeHarmony(string text) => text.Replace("<|meta_sep|>", "<|channel|>", StringComparison.Ordinal)
        .Replace("<|im_start|>", "<|start|>", StringComparison.Ordinal).Replace("<|im_sep|>", "<|message|>", StringComparison.Ordinal)
        .Replace("<|im_end|>", "<|end|>", StringComparison.Ordinal).Replace("<|ghissue|>", "<|call|>", StringComparison.Ordinal)
        .Replace("<|fim_suffix|>", "<|return|>", StringComparison.Ordinal);

    /// <summary>
    /// Recognizes supported assistant text channels without function recipients and identifies reasoning channels.
    /// </summary>
    internal static bool TryTextChannel(string header, out bool reasoning)
    {
        reasoning = false;
        const string assistant = "<|start|>assistant";
        if (!header.StartsWith(assistant, StringComparison.Ordinal) ||
            (header.Length > assistant.Length && header[assistant.Length] is not (' ' or '<')) ||
            header.Contains("to=", StringComparison.Ordinal))
        {
            return false;
        }

        int channelIndex = header.IndexOf("<|channel|>", StringComparison.Ordinal);
        string channel = channelIndex < 0 ? "" : header[(channelIndex + 11)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        reasoning = channel == "analysis";
        return channel is "analysis" or "final" or "commentary" or "";
    }

    /// <summary>
    /// Requires a function call object to contain exactly a name and the expected argument field, without duplicate keys.
    /// </summary>
    private static void RequireCallFields(JsonElement value, string arguments)
    {
        LLamaToolProtocol.RejectDuplicateKeys(value);
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2 || !value.TryGetProperty("name", out _) || !value.TryGetProperty(arguments, out _))
        {
            throw new JsonException($"Expected exactly name and {arguments} fields.");
        }
    }

    /// <summary>
    /// Parses a Qwen function block and converts its parameter values using the declared schema.
    /// </summary>
    private static (string Name, JsonElement Arguments) Xml(LLamaToolProtocol tools, string payload)
    {
        if (!payload.StartsWith("<function=", StringComparison.Ordinal))
        {
            throw new JsonException("Expected a Qwen XML function block.");
        }

        int headerEnd = payload.IndexOf('>');
        if (headerEnd < 0)
        {
            throw new JsonException("Incomplete XML function header.");
        }

        string name = payload[10..headerEnd];
        LLamaFunction function = tools.Functions.FirstOrDefault(f => f.Name == name) ?? throw new JsonException($"Unknown generated function '{name}'.");
        string rest = payload[(headerEnd + 1)..].Trim();
        Dictionary<string, string> parameters = new(StringComparer.Ordinal);
        while (!rest.StartsWith("</function>", StringComparison.Ordinal))
        {
            if (!rest.StartsWith("<parameter=", StringComparison.Ordinal))
            {
                throw new JsonException("Expected an XML parameter block.");
            }

            int keyEnd = rest.IndexOf('>');
            int end = rest.IndexOf("</parameter>", StringComparison.Ordinal);
            if (keyEnd < 0 || end < keyEnd)
            {
                throw new JsonException("Incomplete XML parameter block.");
            }

            string key = rest[11..keyEnd];
            string value = rest[(keyEnd + 1)..end];
            if (value.StartsWith("\r\n", StringComparison.Ordinal))
            {
                value = value[2..];
            }
            else if (value.StartsWith('\n'))
            {
                value = value[1..];
            }

            if (value.EndsWith("\r\n", StringComparison.Ordinal))
            {
                value = value[..^2];
            }
            else if (value.EndsWith('\n'))
            {
                value = value[..^1];
            }

            if (!parameters.TryAdd(key, value))
            {
                throw new JsonException($"Duplicate XML parameter '{key}'.");
            }

            rest = rest[(end + 12)..].Trim();
        }

        if (rest != "</function>")
        {
            throw new JsonException("Unexpected suffix after XML function block.");
        }

        return (name, LLamaXmlArguments.Convert(function, parameters));
    }

    /// <summary>
    /// Gets the regular expression that identifies a Harmony function recipient.
    /// </summary>
    [GeneratedRegex(@"(?:^| )to=functions\.([A-Za-z_][A-Za-z0-9_.-]*)(?: |<|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Recipient();

    /// <summary>
    /// Gets the regular expression that identifies a terminal Harmony frame marker.
    /// </summary>
    [GeneratedRegex(@"<\|(?:end|return|call)\|>", RegexOptions.CultureInvariant)]
    private static partial Regex Terminal();
}