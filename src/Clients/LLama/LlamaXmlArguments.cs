using System.Text.Json;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Schema-directed conversion of Qwen parameter blocks; no XML entities, DTDs or external resources.
/// </summary>
internal static class LlamaXmlArguments
{
    /// <summary>
    /// Follows local schema references, rejecting cycles that cannot resolve to a concrete schema.
    /// </summary>
    internal static JsonElement Dereference(JsonElement root, JsonElement schema)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        while (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("$ref", out JsonElement reference))
        {
            string target = reference.GetString()!;
            if (!seen.Add(target))
            {
                throw new JsonException("Unproductive XML schema reference cycle.");
            }

            schema = LlamaJsonGrammar.ResolveReference(root, target);
        }

        return schema;
    }

    /// <summary>
    /// Collects possible value types from schema declarations, branches, constants, and enumerations.
    /// </summary>
    internal static HashSet<string> Types(JsonElement root, JsonElement schema, int depth = 0)
    {
        if (depth > 64)
        {
            throw new JsonException("XML schema nesting limit exceeded.");
        }

        schema = Dereference(root, schema);
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        if (schema.TryGetProperty("type", out JsonElement type))
        {
            return type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()!).ToHashSet(StringComparer.Ordinal) : [type.GetString()!];
        }

        if (schema.TryGetProperty("anyOf", out JsonElement union) || schema.TryGetProperty("oneOf", out union) || schema.TryGetProperty("allOf", out union))
        {
            return union.EnumerateArray().SelectMany(s => Types(root, s, depth + 1)).ToHashSet(StringComparer.Ordinal);
        }

        if (schema.TryGetProperty("const", out JsonElement constant))
        {
            return [Type(constant)];
        }

        if (schema.TryGetProperty("enum", out JsonElement enumeration))
        {
            return enumeration.EnumerateArray().Select(Type).ToHashSet(StringComparer.Ordinal);
        }

        return schema.TryGetProperty("properties", out _) ? ["object"] : schema.TryGetProperty("items", out _) ? ["array"] : [];
    }

    /// <summary>
    /// Converts raw Qwen parameter values to JSON arguments according to the function schema.
    /// </summary>
    internal static JsonElement Convert(LlamaFunction function, IReadOnlyDictionary<string, string> parameters)
    {
        Dictionary<string, JsonElement> arguments = new(StringComparer.Ordinal);
        foreach ((string name, string raw) in parameters)
        {
            JsonElement property = Property(function.Schema, function.Schema, name);
            HashSet<string> types = Types(function.Schema, property);

            // Strings such as "42" and "true" stay strings when the schema says string.
            if (types.Contains("null") && raw.Trim() is "null" or "None")
            {
                arguments.Add(name, JsonSerializer.SerializeToElement<object?>(null));
            }
            else if (types.Contains("string") && AcceptsString(function.Schema, property, raw))
            {
                arguments.Add(name, JsonSerializer.SerializeToElement(raw));
            }
            else
            {
                string json = raw.Trim() switch { "True" => "true", "False" => "false", "None" => "null", var value => value };
                try
                {
                    arguments.Add(name, JsonElement.Parse(json));
                }
                catch (JsonException) when (types.Count == 0)
                {
                    arguments.Add(name, JsonSerializer.SerializeToElement(raw));
                }
            }
        }

        return JsonSerializer.SerializeToElement(arguments);
    }

    /// <summary>
    /// Maps a JSON value to its schema type name.
    /// </summary>
    private static string Type(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => "string", JsonValueKind.Number => "number", JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null => "null", JsonValueKind.Array => "array", _ => "object"
    };

    /// <summary>
    /// Resolves a parameter's schema through declared properties, schema branches, or additional properties.
    /// </summary>
    private static JsonElement Property(JsonElement root, JsonElement schema, string name, int depth = 0)
    {
        if (depth > 64)
        {
            throw new JsonException("XML schema nesting limit exceeded.");
        }

        schema = Dereference(root, schema);
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return schema;
        }

        if (schema.TryGetProperty("properties", out JsonElement properties) && properties.TryGetProperty(name, out JsonElement property))
        {
            return property;
        }

        if (schema.TryGetProperty("allOf", out JsonElement union) || schema.TryGetProperty("anyOf", out union) || schema.TryGetProperty("oneOf", out union))
        {
            JsonElement[] found = union.EnumerateArray().Select(branch => Property(root, branch, name, depth + 1))
                .Where(p => p.ValueKind != JsonValueKind.Undefined).ToArray();
            if (found.Length > 0)
            {
                return JsonSerializer.SerializeToElement(new { anyOf = found });
            }
        }

        return schema.TryGetProperty("additionalProperties", out JsonElement additional) ? additional : default;
    }

    /// <summary>
    /// Determines whether a raw value can remain a string under the schema's type, constant, enum, and branch constraints.
    /// </summary>
    private static bool AcceptsString(JsonElement root, JsonElement schema, string value, int depth = 0)
    {
        if (depth > 64)
        {
            throw new JsonException("XML schema nesting limit exceeded.");
        }

        schema = Dereference(root, schema);
        if (schema.ValueKind is JsonValueKind.True or JsonValueKind.Undefined)
        {
            return true;
        }

        if (schema.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        HashSet<string> types = Types(root, schema);
        if (types.Count > 0 && !types.Contains("string"))
        {
            return false;
        }

        if (schema.TryGetProperty("const", out JsonElement constant) && (constant.ValueKind != JsonValueKind.String || constant.GetString() != value))
        {
            return false;
        }

        if (schema.TryGetProperty("enum", out JsonElement enumeration) && !enumeration.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == value))
        {
            return false;
        }

        if (schema.TryGetProperty("anyOf", out JsonElement union) || schema.TryGetProperty("oneOf", out union))
        {
            return union.EnumerateArray().Any(s => AcceptsString(root, s, value, depth + 1));
        }

        if (schema.TryGetProperty("allOf", out JsonElement all))
        {
            return all.EnumerateArray().All(s => AcceptsString(root, s, value, depth + 1));
        }

        return true;
    }
}