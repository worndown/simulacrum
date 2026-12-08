using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Ports the tool branches of the pinned Jinja templates. Ordinary text still uses LLamaSharp.
/// </summary>
internal static class LlamaNativeToolRenderer
{
    private const string XmlInstructions = "\n\nIf you choose to call a function ONLY reply in the following format with NO suffix:\n\n<tool_call>\n<function=example_function_name>\n<parameter=example_parameter_1>\nvalue_1\n</parameter>\n<parameter=example_parameter_2>\nThis is the value for the second parameter\nthat can span\nmultiple lines\n</parameter>\n</function>\n</tool_call>\n\n<IMPORTANT>\nReminder:\n- Function calls MUST follow the specified format: an inner <function=...></function> block must be nested within <tool_call></tool_call> XML tags\n- Required parameters MUST be specified\n- You may provide optional reasoning for your function call in natural language BEFORE the function call, but NOT after\n- If there is no function call available, answer the question like normal with your current knowledge and do not tell the user about function calls\n</IMPORTANT>";
    private const string Qwen38Reasoning = "Reasoning effort is set to xhigh. Please think carefully through the task, validate key assumptions, consider plausible alternatives, and prioritize correctness, consistency, and clarity in the final answer.";
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Determines whether a name is safe to use as a native function or parameter identifier.
    /// </summary>
    internal static bool IsIdentifier(string name) => name.Length > 0 &&
                                                      (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    /// <summary>
    /// Renders request history and function declarations using the selected native tool template.
    /// </summary>
    internal static LlamaPrompt Render(LlamaRequest request, Func<LlamaImageRequestPart, string>? image = null, DateTime? date = null)
    {
        LlamaToolProtocol tools = request.Tools!;
        string system = string.Join("\n\n", new[] { request.Instructions }.Where(s => !string.IsNullOrEmpty(s))
            .Concat(request.Messages.Where(m => m.Role == ChatRole.System).Select(m => Body(m, image))));
        return tools.Profile.Id switch
        {
            "qwen-json" or "qwen-xml" => Qwen(request, system, image),
            "llama3-json" => Llama3(request, system, image, date ?? DateTime.UtcNow),
            "gpt-oss-harmony" => Harmony(request, system, image, date ?? DateTime.UtcNow),
            _ => throw new InvalidOperationException("A native tool profile is required.")
        };
    }

    /// <summary>
    /// Renders a historical function call using the selected native protocol and validates its identifiers.
    /// </summary>
    internal static string RenderCall(LlamaToolProfile profile, LlamaFunctionCallPart call)
    {
        if (!IsIdentifier(call.Name))
        {
            throw new NotSupportedException($"Unsafe historical native function name '{call.Name}'.");
        }

        return profile.Id switch
        {
            "qwen-json" => "<tool_call>\n{\"name\": " + TemplateJson(call.Name) + ", \"arguments\": " + TemplateJson(call.Arguments) + "}\n</tool_call>",
            "qwen-xml" => "<tool_call>\n<function=" + call.Name + ">\n" + string.Concat(call.Arguments.EnumerateObject().Select(p =>
                IsIdentifier(p.Name)
                    ? "<parameter=" + p.Name + ">\n" + (p.Value.ValueKind == JsonValueKind.String
                        ? p.Value.GetString()
                        : !profile.PreserveQwenThinking && p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null
                            ? p.Value.ValueKind switch { JsonValueKind.True => "True", JsonValueKind.False => "False", _ => "None" }
                            : TemplateJson(p.Value)) + "\n</parameter>\n"
                    : throw new NotSupportedException($"Unsafe historical XML parameter name '{p.Name}'."))) + "</function>\n</tool_call>",
            "llama3-json" => "{\"name\": " + TemplateJson(call.Name) + ", \"parameters\": " + TemplateJson(call.Arguments) + "}",
            "gpt-oss-harmony" => "<|start|>assistant to=functions." + call.Name + "<|channel|>commentary json<|message|>" + TemplateJson(call.Arguments) + "<|call|>",
            _ => throw new InvalidOperationException()
        };
    }

    /// <summary>
    /// Serializes values with the sorted keys, spacing, and HTML-safe ASCII escaping used by Jinja templates.
    /// </summary>
    internal static string TemplateJson(object? value, int? indent = null) => Json(value is JsonElement element ? element : JsonSerializer.SerializeToElement(value), indent, 0);

    /// <summary>
    /// Creates the template's function declaration object from a snapshotted function.
    /// </summary>
    private static object Declaration(LlamaFunction function) => new
    {
        type = "function", function = new { name = function.Name, description = function.Description, parameters = function.Schema }
    };

    /// <summary>
    /// Renders a Qwen JSON or parameter-block prompt with tool history and the assistant generation prefix.
    /// </summary>
    private static LlamaPrompt Qwen(LlamaRequest request, string system, Func<LlamaImageRequestPart, string>? image)
    {
        LlamaToolProtocol tools = request.Tools!;
        IReadOnlyList<LlamaFunction> functions = tools.Mode == ChatToolMode.None ? [] : tools.Functions;
        bool xml = tools.Profile.Id == "qwen-xml";
        StringBuilder text = new();
        if (functions.Count > 0)
        {
            text.Append("<|im_start|>system\n");
            if (tools.Profile.PreserveQwenThinking && !tools.Required)
            {
                text.Append(Qwen38Reasoning).Append("\n\n");
            }

            if (!xml && system.Length > 0)
            {
                text.Append(system).Append("\n\n");
            }

            text.Append(xml
                ? "# Tools\n\nYou have access to the following functions:\n\n<tools>"
                : "# Tools\n\nYou may call one or more functions to assist with the user query.\n\nYou are provided with function signatures within <tools></tools> XML tags:\n<tools>");
            foreach (LlamaFunction function in functions)
            {
                text.Append('\n').Append(TemplateJson(Declaration(function)));
            }

            text.Append("\n</tools>").Append(xml
                ? XmlInstructions
                : "\n\nFor each function call, return a json object with function name and arguments within <tool_call></tool_call> XML tags:\n<tool_call>\n{\"name\": <function-name>, \"arguments\": <args-json-object>}\n</tool_call>");
            if (xml && system.Trim().Length > 0)
            {
                text.Append("\n\n").Append(system.Trim());
            }

            AppendMode(text, tools);
            text.Append("<|im_end|>\n");
        }
        else if (system.Length > 0 || tools.Profile.PreserveQwenThinking || tools.Mode == ChatToolMode.None)
        {
            text.Append("<|im_start|>system\n");
            if (tools.Profile.PreserveQwenThinking)
            {
                text.Append(Qwen38Reasoning).Append(system.Length > 0 ? "\n\n" : "");
            }

            text.Append(xml ? system.Trim() : system);
            AppendMode(text, tools);
            text.Append("<|im_end|>\n");
        }

        int lastQuery = request.Messages.ToList().FindLastIndex(m => m.Role == ChatRole.User);
        for (int i = 0; i < request.Messages.Count; i++)
        {
            LlamaRequestMessage message = request.Messages[i];
            if (message.Role == ChatRole.System)
            {
                continue;
            }

            if (message.Role == ChatRole.Tool)
            {
                if (i == 0 || request.Messages[i - 1].Role != ChatRole.Tool)
                {
                    text.Append("<|im_start|>user");
                }

                foreach ((LlamaFunctionResultPart result, LlamaRequestMessage content) in Results(message))
                {
                    text.Append("\n<tool_response>\n").Append(ResultBody(result, content, image)).Append("\n</tool_response>");
                }

                if (i + 1 == request.Messages.Count || request.Messages[i + 1].Role != ChatRole.Tool)
                {
                    text.Append("<|im_end|>\n");
                }

                continue;
            }

            string body = Body(message, image);
            if (xml)
            {
                body = body.Trim();
            }

            text.Append("<|im_start|>").Append(message.Role.Value).Append('\n');
            if (message.Role == ChatRole.Assistant)
            {
                string reasoning = string.Concat(message.Parts.OfType<LlamaReasoningPart>().Select(p => p.Text));
                if ((i > lastQuery || tools.Profile.PreserveQwenThinking) && (xml || reasoning.Length > 0))
                {
                    text.Append("<think>\n").Append(xml ? reasoning.Trim() : reasoning.Trim('\n')).Append("\n</think>\n\n");
                }

                text.Append(body);
                LlamaFunctionCallPart[] calls = message.Parts.OfType<LlamaFunctionCallPart>().ToArray();
                for (int c = 0; c < calls.Length; c++)
                {
                    if (c > 0 || body.Length > 0)
                    {
                        text.Append(xml && c == 0 ? "\n\n" : "\n");
                    }

                    text.Append(RenderCall(tools.Profile, calls[c]));
                }
            }
            else
            {
                text.Append(body);
            }

            text.Append("<|im_end|>\n");
        }

        string prefix = "<|im_start|>assistant\n";
        if (xml || tools.Required)
        {
            prefix += tools.Profile.PreserveQwenThinking && !tools.Required ? "<think>\n" : "<think>\n\n</think>\n\n";
        }

        if (tools.Required)
        {
            prefix += "<tool_call>\n";
        }

        return new LlamaPrompt(text.Append(prefix).ToString(), prefix);
    }

    /// <summary>
    /// Renders a Llama 3 prompt with function declarations, historical results, and the assistant prefix.
    /// </summary>
    private static LlamaPrompt Llama3(LlamaRequest request, string system, Func<LlamaImageRequestPart, string>? image, DateTime date)
    {
        LlamaToolProtocol tools = request.Tools!;
        IReadOnlyList<LlamaFunction> functions = tools.Mode == ChatToolMode.None ? [] : tools.Functions;
        StringBuilder text = new("<|begin_of_text|><|start_header_id|>system<|end_header_id|>\n\n");
        if (functions.Count > 0)
        {
            text.Append("Environment: ipython\n");
        }

        text.Append("Cutting Knowledge Date: December 2023\nToday Date: ").Append(tools.Profile.TemplateHash == "e10ca381b1ccc5cf9db52e371f3b6651576caee0a630b452e2816b2d404d4b65"
            ? "26 Jul 2024"
            : date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)).Append("\n\n").Append(system.Trim());
        AppendMode(text, tools);
        text.Append("<|eot_id|>");
        bool firstUser = true;
        foreach (LlamaRequestMessage message in request.Messages.Where(m => m.Role != ChatRole.System))
        {
            LlamaFunctionCallPart[] calls = message.Parts.OfType<LlamaFunctionCallPart>().ToArray();
            if (calls.Length > 1)
            {
                throw new NotSupportedException("Llama 3.x supports one historical function call per turn.");
            }

            if (message.Role == ChatRole.Tool)
            {
                foreach ((LlamaFunctionResultPart result, LlamaRequestMessage content) in Results(message))
                {
                    text.Append("<|start_header_id|>ipython<|end_header_id|>\n\n").Append(TemplateJson(ResultValue(result, content, image))).Append("<|eot_id|>");
                }

                continue;
            }

            text.Append("<|start_header_id|>").Append(message.Role.Value).Append("<|end_header_id|>\n\n");
            if (message.Role == ChatRole.User && firstUser && functions.Count > 0)
            {
                text.Append("Given the following functions, please respond with a JSON for a function call with its proper arguments that best answers the given prompt.\n\nRespond in the format {\"name\": function name, \"parameters\": dictionary of argument name and its value}.Do not use variables.\n\n");
                foreach (LlamaFunction function in functions)
                {
                    text.Append(TemplateJson(Declaration(function), 4)).Append("\n\n");
                }
            }

            if (message.Role == ChatRole.User)
            {
                firstUser = false;
            }

            // Typed calls always win over raw framing. Preserve any accompanying typed text.
            text.Append(Body(message, image).Trim());
            if (calls.Length > 0)
            {
                text.Append(RenderCall(tools.Profile, calls[0]));
            }

            text.Append("<|eot_id|>");
        }

        const string prefix = "<|start_header_id|>assistant<|end_header_id|>\n\n";
        return new LlamaPrompt(text.Append(prefix).ToString(), prefix);
    }

    /// <summary>
    /// Renders a Harmony prompt with channel framing, function declarations, and historical calls and results.
    /// </summary>
    private static LlamaPrompt Harmony(LlamaRequest request, string system, Func<LlamaImageRequestPart, string>? image, DateTime date)
    {
        LlamaToolProtocol tools = request.Tools!;
        IReadOnlyList<LlamaFunction> functions = tools.Mode == ChatToolMode.None ? [] : tools.Functions;
        StringBuilder text = new("<|start|>system<|message|>You are ChatGPT, a large language model trained by OpenAI.\nKnowledge cutoff: 2024-06\nCurrent date: ");
        text.Append(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append("\n\nReasoning: medium\n\n# Valid channels: analysis, commentary, final. Channel must be included for every message.");
        if (functions.Count > 0)
        {
            text.Append("\nCalls to these tools must go to the commentary channel: 'functions'.");
        }

        text.Append("<|end|>");
        if (system.Length > 0 || functions.Count > 0 || tools.Mode == ChatToolMode.None)
        {
            text.Append("<|start|>developer<|message|>");
            if (system.Length > 0)
            {
                text.Append("# Instructions\n\n").Append(system).Append("\n\n");
            }

            if (functions.Count > 0)
            {
                text.Append("# Tools\n\n## functions\n\nnamespace functions {\n\n");
                foreach (LlamaFunction function in functions)
                {
                    text.Append("// ").Append(function.Description).Append("\ntype ").Append(function.Name).Append(" = ");
                    JsonElement schema = LlamaXmlArguments.Dereference(function.Schema, function.Schema);
                    if (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out JsonElement properties) && properties.EnumerateObject().Any())
                    {
                        text.Append("(_: {\n");
                        foreach (JsonProperty property in properties.EnumerateObject())
                        {
                            if (property.Value.TryGetProperty("description", out JsonElement description))
                            {
                                text.Append("// ").Append(description.GetString()).Append('\n');
                            }

                            text.Append(property.Name).Append(IsRequired(schema, property.Name) ? "" : "?").Append(": ").Append(TypeScript(function.Schema, property.Value));
                            if (property.Value.TryGetProperty("default", out JsonElement defaultValue))
                            {
                                text.Append(", // default: ").Append(TemplateJson(defaultValue));
                            }

                            text.Append(",\n");
                        }

                        text.Append("}) => any;\n\n");
                    }
                    else
                    {
                        text.Append("() => any;\n\n");
                    }
                }

                text.Append("} // namespace functions");
            }

            AppendMode(text, tools);
            text.Append("<|end|>");
        }

        for (int i = 0; i < request.Messages.Count; i++)
        {
            LlamaRequestMessage message = request.Messages[i];
            if (message.Role == ChatRole.System)
            {
                continue;
            }

            if (message.Role == ChatRole.Tool)
            {
                foreach ((LlamaFunctionResultPart result, LlamaRequestMessage content) in Results(message))
                {
                    text.Append("<|start|>functions.").Append(result.Name).Append(" to=assistant<|channel|>commentary<|message|>")
                        .Append(TemplateJson(ResultValue(result, content, image))).Append("<|end|>");
                }

                continue;
            }

            if (message.Role == ChatRole.User)
            {
                text.Append("<|start|>user<|message|>").Append(Body(message, image)).Append("<|end|>");
            }
            else
            {
                LlamaFunctionCallPart[] calls = message.Parts.OfType<LlamaFunctionCallPart>().ToArray();
                if (calls.Length > 1)
                {
                    throw new NotSupportedException("The pinned Harmony template supports one historical function call per turn.");
                }

                string reasoning = string.Concat(message.Parts.OfType<LlamaReasoningPart>().Select(p => p.Text));
                bool futureFinal = request.Messages.Skip(i + 1).Any(m => m.Role == ChatRole.Assistant && !m.Parts.OfType<LlamaFunctionCallPart>().Any());
                if (calls.Length > 0)
                {
                    if (reasoning.Length > 0 && !futureFinal)
                    {
                        text.Append("<|start|>assistant<|channel|>analysis<|message|>").Append(reasoning).Append("<|end|>");
                    }

                    string body = Body(message, image);
                    if (body.Length > 0)

                        // The template uses assistant content as pre-call analysis. A separate
                        // frame preserves typed content when reasoning is also present or pruned.
                    {
                        text.Append("<|start|>assistant<|channel|>").Append(reasoning.Length == 0 && !futureFinal ? "analysis" : "commentary")
                            .Append("<|message|>").Append(body).Append("<|end|>");
                    }

                    text.Append(RenderCall(tools.Profile, calls[0]));
                }
                else
                {
                    text.Append("<|start|>assistant<|channel|>final<|message|>").Append(Body(message, image)).Append("<|end|>");
                }
            }
        }

        string prefix = tools.Required ? "<|start|>assistant to=functions." : "<|start|>assistant";
        return new LlamaPrompt(text.Append(prefix).ToString(), prefix);
    }

    /// <summary>
    /// Appends instructions that enforce the requested tool selection and multiple-call limits.
    /// </summary>
    private static void AppendMode(StringBuilder text, LlamaToolProtocol tools)
    {
        if (tools.Mode == ChatToolMode.None)
        {
            text.Append("\n\nDo not call functions. Answer normally using the available information.");
        }
        else if (tools.RequiredName is { } name)
        {
            text.Append("\n\nYou must call function ").Append(name).Append(" with arguments satisfying its schema.");
        }
        else if (tools.Required)
        {
            text.Append("\n\nYou must call an available function with arguments satisfying its schema.");
        }

        if (!tools.AllowMultiple && tools.Profile.SupportsMultiple)
        {
            text.Append("\n\nCall at most one function per response.");
        }
    }

    /// <summary>
    /// Determines whether an object schema lists a property as required.
    /// </summary>
    private static bool IsRequired(JsonElement schema, string name) => schema.TryGetProperty("required", out JsonElement required) && required.EnumerateArray().Any(p => p.GetString() == name);

    /// <summary>
    /// Renders a bounded TypeScript representation of a function parameter schema for Harmony declarations.
    /// </summary>
    private static string TypeScript(JsonElement root, JsonElement schema, int depth = 0)
    {
        if (depth > 16)
        {
            return "any";
        }

        schema = LlamaXmlArguments.Dereference(root, schema);
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return "any";
        }

        if (schema.TryGetProperty("enum", out JsonElement enumeration))
        {
            return string.Join(" | ", enumeration.EnumerateArray().Select(v => TemplateJson(v)));
        }

        if (schema.TryGetProperty("anyOf", out JsonElement union) || schema.TryGetProperty("oneOf", out union))
        {
            return string.Join(" | ", union.EnumerateArray().Select(v => TypeScript(root, v, depth + 1)));
        }

        if (!schema.TryGetProperty("type", out JsonElement type))
        {
            return "any";
        }

        if (type.ValueKind == JsonValueKind.Array)
        {
            return string.Join(" | ", type.EnumerateArray().Select(t => t.GetString() is "integer" or "number" ? "number" : t.GetString()));
        }

        return type.GetString() switch
        {
            "integer" or "number" => "number", "string" => "string", "boolean" => "boolean", "null" => "null",
            "array" => schema.TryGetProperty("items", out JsonElement items) ? ArrayType(items) : "any[]",
            "object" => schema.TryGetProperty("properties", out JsonElement properties) && properties.EnumerateObject().Any()
                ? "{\n" + string.Join(", ", properties.EnumerateObject().Select(p => p.Name + (IsRequired(schema, p.Name) ? "" : "?") + ": \n                " + TypeScript(root, p.Value, depth + 1))) + "}"
                : "object",
            _ => "any"
        };

        string ArrayType(JsonElement item)
        {
            string inner = TypeScript(root, item, depth + 1);
            return inner.Length > 50 || inner == "object | object" ? "any[]" : inner + "[]";
        }
    }

    /// <summary>
    /// Renders message text and attachments while excluding calls, results, and reasoning parts.
    /// </summary>
    private static string Body(LlamaRequestMessage message, Func<LlamaImageRequestPart, string>? image) =>
        LlamaConverter.RenderParts(message.Parts.Where(p => p is not (LlamaFunctionCallPart or LlamaFunctionResultPart or LlamaReasoningPart)).ToArray(), image);

    /// <summary>
    /// Renders a tool result as plain text when its value is a string, or as template JSON otherwise.
    /// </summary>
    private static string ResultBody(LlamaFunctionResultPart result, LlamaRequestMessage content, Func<LlamaImageRequestPart, string>? image)
    {
        JsonElement value = ResultValue(result, content, image);
        return value.ValueKind == JsonValueKind.String ? value.GetString()! : TemplateJson(value);
    }

    /// <summary>
    /// Obtains a tool result's JSON value and wraps failed results with an error indicator.
    /// </summary>
    private static JsonElement ResultValue(LlamaFunctionResultPart result, LlamaRequestMessage content, Func<LlamaImageRequestPart, string>? image)
    {
        JsonElement value = result.Result ?? JsonSerializer.SerializeToElement(Body(content, image));
        return result.IsError ? JsonSerializer.SerializeToElement(new { is_error = true, result = value }) : value;
    }

    /// <summary>
    /// Associates each tool result with the following content parts up to the next result.
    /// </summary>
    private static IEnumerable<(LlamaFunctionResultPart Result, LlamaRequestMessage Content)> Results(LlamaRequestMessage message)
    {
        for (int i = 0; i < message.Parts.Count; i++)
        {
            if (message.Parts[i] is not LlamaFunctionResultPart result)
            {
                continue;
            }

            List<LlamaRequestPart> parts = [];
            while (i + 1 < message.Parts.Count && message.Parts[i + 1] is not LlamaFunctionResultPart)
            {
                parts.Add(message.Parts[++i]);
            }

            yield return (result, new LlamaRequestMessage(ChatRole.Tool, parts.AsReadOnly(), null));
        }
    }

    /// <summary>
    /// Recursively renders JSON values with sorted object keys and optional indentation.
    /// </summary>
    private static string Json(JsonElement value, int? indent, int depth)
    {
        string padding = indent is { } size ? new string(' ', size * (depth + 1)) : "";
        string closing = indent is { } width ? new string(' ', width * depth) : "";
        return value.ValueKind switch
        {
            JsonValueKind.Object => Join("{", "}", value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => Json(JsonSerializer.SerializeToElement(p.Name), null, 0) + ": " + Json(p.Value, indent, depth + 1))),
            JsonValueKind.Array => Join("[", "]", value.EnumerateArray().Select(v => Json(v, indent, depth + 1))),
            JsonValueKind.String => Escape(JsonSerializer.Serialize(value.GetString(), JsonOptions)),
            _ => value.GetRawText()
        };

        string Join(string open, string close, IEnumerable<string> items)
        {
            string[] entries = items.ToArray();
            return entries.Length == 0 ? open + close
                : indent is null ? open + string.Join(", ", entries) + close
                : open + "\n" + padding + string.Join(",\n" + padding, entries) + "\n" + closing + close;
        }
    }

    /// <summary>
    /// Escapes non-ASCII and HTML-sensitive characters in a serialized JSON string.
    /// </summary>
    private static string Escape(string value)
    {
        StringBuilder escaped = new();
        foreach (char c in value)
        {
            if (c > 127 || c is '<' or '>' or '&' or '\'')
            {
                escaped.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                escaped.Append(c);
            }
        }

        return escaped.ToString();
    }
}