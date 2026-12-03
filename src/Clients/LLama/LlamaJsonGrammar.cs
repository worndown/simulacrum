using System.Text.Json;
using Json.Schema;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Bounded managed schema-to-GBNF compiler. Primitive and ordered-object construction follows
/// llama.cpp c0c7e147e7efa6c5858754b47259ba4880f8a906/common/json-schema-to-grammar.cpp.
/// Semantic constraints are always checked against the original schema after generation.
/// </summary>
internal sealed class LlamaJsonGrammar
{
    private const int MaxRules = 4096;
    private readonly Dictionary<string, string> references = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> rules = new(StringComparer.Ordinal);
    private readonly HashSet<string> unguardedReferences = new(StringComparer.Ordinal);
    private JsonElement rootSchema;

    /// <summary>
    /// Gets schema constraints that require validation after generation rather than enforcement by the grammar.
    /// </summary>
    internal HashSet<string> ValidationOnlyConstraints { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Validates a function schema and rejects duplicate keys, external references, and nested schema resources.
    /// </summary>
    internal static void ValidateSchema(JsonElement schema)
    {
        if (schema.ValueKind is not (JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False))
        {
            throw new ArgumentException("Function parameter schemas must be JSON schema objects or booleans.");
        }

        LlamaToolProtocol.RejectDuplicateKeys(schema);
        foreach (JsonElement node in SchemaNodes(schema))
        {
            foreach (string keyword in new[] { "$ref", "$dynamicRef", "$recursiveRef" })
            {
                if (node.TryGetProperty(keyword, out JsonElement reference))
                {
                    string? target = reference.GetString();
                    if (target is null || !target.StartsWith('#'))
                    {
                        throw new NotSupportedException($"External schema references are not supported: '{target}'. Use local references.");
                    }

                    _ = ResolveReference(schema, target);
                }
            }

            // Embedded resource IDs change reference scope; the compiler supports a single local resource.
            if (node.TryGetProperty("$id", out _) && node.GetRawText() != schema.GetRawText())
            {
                throw new NotSupportedException("Nested schema $id resources are not supported. Use root-local $defs references.");
            }
        }

        _ = JsonSchema.Build(schema);
    }

    /// <summary>
    /// Resolves a local schema reference through an anchor or JSON pointer.
    /// </summary>
    internal static JsonElement ResolveReference(JsonElement schema, string reference)
    {
        string fragment = Uri.UnescapeDataString(reference[1..]);
        if (fragment.Length == 0)
        {
            return schema;
        }

        if (!fragment.StartsWith('/'))
        {
            return SchemaNodes(schema).FirstOrDefault(n => n.TryGetProperty("$anchor", out JsonElement anchor) && anchor.GetString() == fragment)
                is { ValueKind: JsonValueKind.Object } found
                ? found
                : throw new ArgumentException($"Unresolved local schema reference '{reference}'.");
        }

        JsonElement target = schema;
        foreach (string segment in fragment[1..].Split('/'))
        {
            string key = segment.Replace("~1", "/").Replace("~0", "~");
            if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty(key, out JsonElement property))
            {
                target = property;
            }
            else if (target.ValueKind == JsonValueKind.Array && int.TryParse(key, out int index) && index >= 0 && index < target.GetArrayLength())
            {
                target = target[index];
            }
            else
            {
                throw new ArgumentException($"Unresolved local schema reference '{reference}'.");
            }
        }

        return target;
    }

    /// <summary>
    /// Compiles function declarations and tool selection constraints into a bounded GBNF response grammar.
    /// </summary>
    internal string Compile(LlamaToolProtocol protocol)
    {
        // JSON strings exclude unescaped control characters; whitespace is bounded to reduce grammar work.
        this.rules["space"] = "[ \\t\\n\\r]{0,16}";
        this.rules["char"] = "[^\"\\\\\\x00-\\x1F] | [\\\\] ([\"\\\\bfnrt] | \"u\" [0-9a-fA-F]{4})";
        this.rules["string"] = "\"\\\"\" char* \"\\\"\" space";
        this.rules["number"] = "\"-\"? (\"0\" | [1-9] [0-9]*) (\".\" [0-9]+)? ([eE] [+-]? [0-9]+)? space";
        this.rules["integer"] = "\"-\"? (\"0\" | [1-9] [0-9]*) space";
        this.rules["boolean"] = "(\"true\" | \"false\") space";
        this.rules["null"] = "\"null\" space";
        this.rules["value"] = "object | array | string | number | boolean | null";
        this.rules["object"] = "\"{\" space (string \":\" space value (\",\" space string \":\" space value)*)? \"}\" space";
        this.rules["array"] = "\"[\" space (value (\",\" space value)*)? \"]\" space";
        List<string> calls = [];
        foreach (LlamaFunction function in protocol.Functions)
        {
            this.rootSchema = function.Schema;
            this.references.Clear();
            this.unguardedReferences.Clear();
            foreach (JsonElement node in SchemaNodes(function.Schema))
            foreach (JsonProperty property in node.EnumerateObject())
            {
                if (property.Name is not ("type" or "properties" or "required" or "additionalProperties" or "items" or
                    "enum" or "const" or "anyOf" or "$ref" or "$defs" or "definitions" or "$schema" or "$id" or "$anchor" or
                    "title" or "description" or "default" or "examples" or "deprecated" or "readOnly" or "writeOnly"))
                {
                    this.ValidationOnlyConstraints.Add(property.Name);
                }
            }

            if (SchemaNodes(function.Schema).Any(node => node.TryGetProperty("$ref", out _) && node.EnumerateObject().Any(p =>
                    p.Name is not ("$ref" or "$defs" or "definitions" or "$schema" or "$id" or "$anchor" or "title" or
                        "description" or "default" or "examples" or "deprecated" or "readOnly" or "writeOnly"))))
            {
                this.ValidationOnlyConstraints.Add("$ref sibling constraints");
            }

            string arguments = this.Build(function.Schema, 0);
            if (arguments == "value")
            {
                arguments = "object"; // Function arguments are always named fields.
            }

            if (protocol.RequiredName is null || protocol.RequiredName == function.Name)
            {
                calls.Add(this.Add(protocol.Profile.Id switch
                {
                    "gpt-oss-harmony" => Literal(function.Name + "<|channel|>commentary json<|message|>") + " " + arguments,
                    "qwen-xml" => this.BuildXmlFunction(function),
                    _ => $"\"{{\" space {JsonLiteral("name")} \":\" space {JsonLiteral(function.Name)} \",\" space {JsonLiteral(protocol.Profile.Id == "llama3-json" ? "parameters" : "arguments")} \":\" space {arguments} \"}}\" space"
                }));
            }
        }

        if (protocol.Profile.IsNative)
        {
            this.rules["call"] = calls.Count == 0 ? "[a] [^\\x00-\\U0010FFFF]" : string.Join(" | ", calls);
            this.rules["root"] = protocol.Profile.Id is "qwen-json" or "qwen-xml"
                ? "space call " + Literal("</tool_call>") + " space " + (protocol.AllowMultiple
                    ? "(" + Literal("<tool_call>") + " space call " + Literal("</tool_call>") + " space)*"
                    : "")
                : protocol.Profile.Id == "gpt-oss-harmony"
                    ? "call"
                    : "space call";
            return string.Join("\n", this.rules.Select(rule => $"{rule.Key} ::= {rule.Value}"));
        }

        this.rules["answer"] = $"\"{{\" space {JsonLiteral("kind")} \":\" space {JsonLiteral("answer")} \",\" space {JsonLiteral("text")} \":\" space string \"}}\" space";
        List<string> alternatives = [];
        if (!protocol.Required)
        {
            alternatives.Add("answer");
        }

        if (protocol.Mode != Microsoft.Extensions.AI.ChatToolMode.None && calls.Count > 0)
        {
            this.rules["call"] = string.Join(" | ", calls);
            this.rules["calls"] = $"\"{{\" space {JsonLiteral("kind")} \":\" space {JsonLiteral("tool_calls")} \",\" space {JsonLiteral("calls")} \":\" space \"[\" space call " +
                                  (protocol.AllowMultiple ? "(\",\" space call)* " : "") + "\"]\" space \"}\" space";
            alternatives.Add("calls");
        }

        this.rules["root"] = "space (" + string.Join(" | ", alternatives) + ")";
        return string.Join("\n", this.rules.Select(rule => $"{rule.Key} ::= {rule.Value}"));
    }

    /// <summary>
    /// Enumerates object schemas within recognized schema keywords.
    /// </summary>
    private static IEnumerable<JsonElement> SchemaNodes(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        yield return schema;
        foreach (JsonProperty property in schema.EnumerateObject())
        {
            IEnumerable<JsonElement> children = property.Name switch
            {
                "$defs" or "definitions" or "properties" or "patternProperties" or "dependentSchemas"
                    when property.Value.ValueKind == JsonValueKind.Object => property.Value.EnumerateObject().Select(p => p.Value),
                "allOf" or "anyOf" or "oneOf" or "prefixItems"
                    when property.Value.ValueKind == JsonValueKind.Array => property.Value.EnumerateArray(),
                "items" or "additionalProperties" or "unevaluatedProperties" or "unevaluatedItems" or "contains" or
                    "propertyNames" or "not" or "if" or "then" or "else" or "contentSchema" => [property.Value],
                _ => []
            };
            foreach (JsonElement child in children)
            foreach (JsonElement node in SchemaNodes(child))
            {
                yield return node;
            }
        }
    }

    /// <summary>
    /// Escapes a value as a quoted literal for a GBNF rule.
    /// </summary>
    private static string Literal(string value) => JsonSerializer.Serialize(value);

    /// <summary>
    /// Builds a grammar literal for a JSON string followed by bounded whitespace.
    /// </summary>
    private static string JsonLiteral(string value) => Literal(JsonSerializer.Serialize(value)) + " space";

    /// <summary>
    /// Builds grammar for a Qwen function block and its schema-directed parameter blocks.
    /// </summary>
    private string BuildXmlFunction(LlamaFunction function)
    {
        // Qwen's parameter blocks are a tag protocol, not an XML document. Strings are raw;
        // objects/arrays use JSON. Exclude the closing delimiter from raw values.
        this.rules["xml-char"] = "[^<] | \"<\" [^/] | \"</\" [^p] | \"</p\" [^a] | \"</pa\" [^r] | \"</par\" [^a] | \"</para\" [^m] | \"</param\" [^e] | \"</parame\" [^t] | \"</paramet\" [^e] | \"</paramete\" [^r] | \"</parameter\" [^>]";
        JsonElement schema = LlamaXmlArguments.Dereference(function.Schema, function.Schema);
        if (schema.ValueKind == JsonValueKind.False)
        {
            return this.Add("[a] [^\\x00-\\U0010FFFF]");
        }

        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("properties", out JsonElement properties))
        {
            this.ValidationOnlyConstraints.Add("XML undeclared parameter shapes");
            return Literal("<function=" + function.Name + ">") + " space (" + Literal("<parameter=") +
                   " [a-zA-Z_] [a-zA-Z0-9_.-]* " + Literal(">") + " space xml-char* " + Literal("</parameter>") +
                   " space)* " + Literal("</function>") + " space";
        }

        HashSet<string> required = schema.TryGetProperty("required", out JsonElement requiredProperties)
            ? requiredProperties.EnumerateArray().Select(p => p.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];
        List<string> parameters = [];
        foreach (JsonProperty property in properties.EnumerateObject())
        {
            if (!LlamaNativeToolRenderer.IsIdentifier(property.Name))
            {
                throw new NotSupportedException($"Qwen XML parameter names must be protocol-safe identifiers: '{property.Name}'.");
            }

            HashSet<string> types = LlamaXmlArguments.Types(function.Schema, property.Value);
            List<string> values = [];
            if (types.Contains("string") || types.Count == 0)
            {
                values.Add("xml-char*");
            }

            if (types.Any(t => t != "string"))
            {
                values.Add(this.Build(property.Value, 0));
            }

            string parameter = Literal("<parameter=" + property.Name + ">") + " space (" + string.Join(" | ", values) + ") " + Literal("</parameter>") + " space";
            parameters.Add(required.Contains(property.Name) ? "(" + parameter + ")" : "(" + parameter + ")?");
        }

        this.ValidationOnlyConstraints.Add("XML string constraints");
        return Literal("<function=" + function.Name + ">") + " space " + string.Join(" ", parameters) + " " + Literal("</function>") + " space";
    }

    /// <summary>
    /// Builds a grammar rule for a schema, enforcing nesting limits and productive local references.
    /// </summary>
    private string Build(JsonElement schema, int depth)
    {
        if (depth > 64)
        {
            throw new ArgumentException("Function schema exceeds the grammar nesting limit (64).");
        }

        if (schema.ValueKind == JsonValueKind.True)
        {
            return "value";
        }

        if (schema.ValueKind == JsonValueKind.False)
        {
            return this.Add("[a] [^\\x00-\\U0010FFFF]");
        }

        if (schema.TryGetProperty("$ref", out JsonElement reference))
        {
            string target = reference.GetString()!;
            if (!this.references.TryGetValue(target, out string? name))
            {
                name = this.Add("");
                this.references[target] = name;
                this.unguardedReferences.Add(target);
                this.rules[name] = this.Build(ResolveReference(this.rootSchema, target), depth + 1);
                this.unguardedReferences.Remove(target);
            }
            else if (this.unguardedReferences.Contains(target))
            {
                throw new NotSupportedException($"Recursive schema reference '{target}' must consume an object or array before recurring.");
            }

            // Sibling constraints still receive complete schema validation.
            return name;
        }

        if (schema.TryGetProperty("const", out JsonElement constant))
        {
            return this.Add(Literal(constant.GetRawText()) + " space");
        }

        if (schema.TryGetProperty("enum", out JsonElement values))
        {
            return this.Add(string.Join(" | ", values.EnumerateArray().Select(v => Literal(v.GetRawText()) + " space")));
        }

        if (schema.TryGetProperty("anyOf", out JsonElement union) || schema.TryGetProperty("oneOf", out union))
        {
            return this.Add(string.Join(" | ", union.EnumerateArray().Select(v => this.Build(v, depth + 1))));
        }

        if (schema.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.Array)
        {
            return this.Add(string.Join(" | ", type.EnumerateArray().Select(t => this.BuildType(t.GetString()!, schema, depth))));
        }

        return this.BuildType(type.ValueKind == JsonValueKind.String ? type.GetString()! :
            schema.TryGetProperty("properties", out _) || schema.TryGetProperty("required", out _) ||
            schema.TryGetProperty("additionalProperties", out _) ? "object" : "value", schema, depth);
    }

    /// <summary>
    /// Builds grammar for a schema type, including ordered object members and homogeneous arrays.
    /// </summary>
    private string BuildType(string type, JsonElement schema, int depth)
    {
        if (type == "array" && schema.TryGetProperty("prefixItems", out _))
        {
            // Tuple schemas need the original validator; homogeneous item constraints would reject valid tuples.
            this.ValidationOnlyConstraints.Add("items with prefixItems");
            return "array";
        }

        if (type == "array" && schema.TryGetProperty("items", out JsonElement items))
        {
            if (items.ValueKind == JsonValueKind.False)
            {
                return this.Add("\"[\" space \"]\" space");
            }

            string item = this.BuildNested(items, depth + 1);
            return this.Add($"\"[\" space ({item} (\",\" space {item})*)? \"]\" space");
        }

        if (type != "object")
        {
            return type is "string" or "number" or "integer" or "boolean" or "null" or "array" or "value"
                ? type
                : throw new ArgumentException($"Unsupported schema type '{type}'.");
        }

        if (schema.TryGetProperty("patternProperties", out _))
        {
            this.ValidationOnlyConstraints.Add("object with patternProperties");
            return "object";
        }

        List<JsonProperty> properties = schema.TryGetProperty("properties", out JsonElement props) ? props.EnumerateObject().ToList() : [];
        HashSet<string> required = schema.TryGetProperty("required", out JsonElement req)
            ? req.EnumerateArray().Select(v => v.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];
        foreach (string key in required.Where(key => properties.All(p => p.Name != key)))
        {
            this.ValidationOnlyConstraints.Add("required (undeclared property)");
        }

        properties = properties.OrderByDescending(p => required.Contains(p.Name)).ToList();
        string[] members = properties.Select(p => this.Add($"{JsonLiteral(p.Name)} \":\" space {this.BuildNested(p.Value, depth + 1)}")).ToArray();
        bool extra = !schema.TryGetProperty("additionalProperties", out JsonElement additional) || additional.ValueKind != JsonValueKind.False;
        string tail = extra ? this.Add($"string \":\" space {(additional.ValueKind == JsonValueKind.Object ? this.BuildNested(additional, depth + 1) : "value")}") : "";

        // Two suffix states preserve commas when optional properties are absent, without 2^N expansion.
        string empty = this.Add(extra ? $"({tail} (\",\" space {tail})*)?" : "\"\"");
        string nonempty = this.Add(extra ? $"(\",\" space {tail})*" : "\"\"");
        for (int i = properties.Count - 1; i >= 0; i--)
        {
            bool mandatory = required.Contains(properties[i].Name);
            string nextEmpty = this.Add($"{members[i]} {nonempty}" + (mandatory ? "" : $" | {empty}"));
            nonempty = this.Add($"\",\" space {members[i]} {nonempty}" + (mandatory ? "" : $" | {nonempty}"));
            empty = nextEmpty;
        }

        return this.Add($"\"{{\" space {empty} \"}}\" space");
    }

    /// <summary>
    /// Registers a generated grammar rule and returns its name, enforcing the rule count limit.
    /// </summary>
    private string Add(string rule)
    {
        if (this.rules.Count >= MaxRules)
        {
            throw new ArgumentException($"Function schemas exceed the grammar rule limit ({MaxRules}).");
        }

        string name = "schema-" + this.rules.Count;
        this.rules.Add(name, rule);
        return name;
    }

    /// <summary>
    /// Builds a nested schema rule after an object or array has made recursive references productive.
    /// </summary>
    private string BuildNested(JsonElement schema, int depth)
    {
        string[] references = this.unguardedReferences.ToArray();
        this.unguardedReferences.Clear();
        try
        {
            return this.Build(schema, depth);
        }
        finally
        {
            this.unguardedReferences.UnionWith(references);
        }
    }
}