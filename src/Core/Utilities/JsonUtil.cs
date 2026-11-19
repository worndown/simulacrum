using System.Text.Json;
using Json.Schema;

namespace Simulacrum.AI.Utilities
{
    /// <summary>
    /// Provides utility methods for working with JSON data.
    /// </summary>
    internal static class JsonUtil
    {
        /// <summary>
        /// Tries to parse a json string.
        /// </summary>
        /// <param name="json">Json to parse.</param>
        /// <param name="elem">Resulting json element.</param>
        /// <returns>true if parsing was successful; false otherwise.</returns>
        public static bool TryParseJson(string json, out JsonElement elem)
        {
            try
            {
                elem = JsonElement.Parse(json);
                return true;
            }
            catch (JsonException)
            {
                elem = default;
                return false;
            }
        }

        /// <summary>
        /// Parses a JSON string into a dictionary of parameter name-value pairs.
        /// Top-level properties are extracted; strings, numbers, and booleans are unboxed,
        /// while objects and arrays remain as cloned <see cref="JsonElement"/> instances.
        /// </summary>
        /// <param name="json">JSON string representing a flat object with function arguments.</param>
        /// <returns>
        /// A dictionary with named parameter values, or <see langword="null"/> if <paramref name="json"/> is the literal JSON <c>null</c>.
        /// Returns an empty dictionary if <paramref name="json"/> is <see langword="null"/> or empty.
        /// </returns>
        public static IDictionary<string, object?>? ExtractArguments(string json)
        {
            Dictionary<string, object?> arguments = new Dictionary<string, object?>();
            if (string.IsNullOrEmpty(json))
            {
                return arguments;
            }

            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            // Populate the dictionary with top-level properties
            foreach (JsonProperty property in root.EnumerateObject())
            {
                arguments[property.Name] = GetElementValue(property.Value);
            }

            return arguments;
        }

        /// <summary>
        /// Copies function arguments, unboxing top-level JSON primitives using the same rules as
        /// <see cref="ExtractArguments"/> and cloning JSON objects and arrays. Other CLR values are preserved.
        /// </summary>
        /// <param name="arguments">Provider argument values, or <see langword="null"/>.</param>
        /// <returns>A normalized copy, or <see langword="null"/> when arguments are null.</returns>
        public static IDictionary<string, object?>? NormalizeArguments(IDictionary<string, object?>? arguments)
        {
            if (arguments is null)
            {
                return null;
            }

            Dictionary<string, object?> normalized = new Dictionary<string, object?>();
            foreach (KeyValuePair<string, object?> argument in arguments)
            {
                normalized[argument.Key] = argument.Value is JsonElement element
                    ? GetElementValue(element)
                    : argument.Value;
            }

            return normalized;
        }

        /// <summary>
        /// Parses a JSON schema and extracts list of required properties, if any.
        /// </summary>
        /// <param name="schema">JSON schema.</param>
        /// <returns>A list with required parameter names.</returns>
        public static List<string> GetSchemaRequiredParameters(JsonElement schema)
        {
            List<string> result = new List<string>();
            if (schema.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Input JSON must be an object.", nameof(schema));
            }

            if (!schema.TryGetProperty("required", out JsonElement required) || required.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (JsonElement element in required.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String)
                {
                    result.Add(element.GetString()!);
                }
            }

            return result;
        }

        /// <summary>
        /// Converts a dictionary of <see cref="JsonElement"/> values into a dictionary of CLR objects.
        /// Strings, numbers, and booleans are unboxed, while objects and arrays remain as cloned
        /// <see cref="JsonElement"/> instances.
        /// </summary>
        /// <param name="input">A read-only dictionary of property names to <see cref="JsonElement"/> values, or <see langword="null"/>.</param>
        /// <returns>A dictionary with unwrapped CLR values, or <see langword="null"/> if <paramref name="input"/> is <see langword="null"/>.</returns>
        public static IDictionary<string, object?>? Convert(IReadOnlyDictionary<string, JsonElement>? input)
        {
            if (input is null)
            {
                return null;
            }

            var result = new Dictionary<string, object?>(input.Count, StringComparer.Ordinal);
            foreach (var kv in input)
            {
                result[kv.Key] = GetElementValue(kv.Value);
            }

            return result;
        }

        /// <summary>
        /// Serializes a dictionary of argument name-value pairs to a JSON string.
        /// </summary>
        /// <param name="arguments">Dictionary with argument values, or <see langword="null"/>.</param>
        /// <returns>A JSON object string, or <c>"{}"</c> if <paramref name="arguments"/> is <see langword="null"/>.</returns>
        public static string ArgumentsToJson(IDictionary<string, object?>? arguments)
        {
            if (arguments == null)
            {
                return "{}";
            }

            return JsonSerializer.Serialize(arguments);
        }

        /// <summary>
        /// Extracts top-level properties from a JSON object element into a dictionary of cloned <see cref="JsonElement"/> values.
        /// </summary>
        /// <param name="inputSchema">A <see cref="JsonElement"/> that must be an object, null, or undefined.</param>
        /// <returns>A read-only dictionary of property names to cloned element values, or an empty dictionary if <paramref name="inputSchema"/> is null or undefined.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="inputSchema"/> is not an object, null, or undefined.</exception>
        public static IReadOnlyDictionary<string, JsonElement> ToInputProperties(JsonElement inputSchema)
        {
            if (inputSchema.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return new Dictionary<string, JsonElement>();
            }

            if (inputSchema.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Input JSON must be an object.", nameof(inputSchema));
            }

            Dictionary<string, JsonElement> result = new Dictionary<string, JsonElement>();

            foreach (JsonProperty prop in inputSchema.EnumerateObject())
            {
                result[prop.Name] = prop.Value.Clone();
            }

            return result;
        }

        /// <summary>
        /// Converts a dictionary of name-value pairs into a single JSON object <see cref="JsonElement"/>.
        /// Values may be <see langword="null"/>, <see cref="JsonElement"/>, <see cref="JsonDocument"/>,
        /// or any serializable object. Null values and undefined <see cref="JsonElement"/> instances are
        /// written as JSON <c>null</c>.
        /// </summary>
        /// <param name="input">Dictionary with argument values, or <see langword="null"/>.</param>
        /// <returns>A <see cref="JsonElement"/> representing a JSON object with the dictionary entries as properties.</returns>
        public static JsonElement ToJsonSchemaElement(IDictionary<string, object?>? input)
        {
            using MemoryStream buffer = new MemoryStream();
            using Utf8JsonWriter writer = new Utf8JsonWriter(buffer);

            writer.WriteStartObject();

            if (input != null)
            {
                foreach (KeyValuePair<string, object?> kvp in input)
                {
                    writer.WritePropertyName(kvp.Key);
                    object? value = kvp.Value;

                    switch (value)
                    {
                        case null:
                            writer.WriteNullValue();
                            break;

                        case JsonElement je:
                            // Treat 'Undefined' as null; otherwise write the element as-is.
                            if (je.ValueKind == JsonValueKind.Undefined)
                                writer.WriteNullValue();
                            else
                                je.WriteTo(writer);
                            break;

                        case JsonDocument jd:
                            jd.RootElement.WriteTo(writer);
                            break;

                        default:
                            // Serialize arbitrary values (primitives, arrays, objects, etc.)
                            JsonSerializer.Serialize(writer, value);
                            break;
                    }
                }
            }

            writer.WriteEndObject();
            writer.Flush();

            buffer.Position = 0;
            using JsonDocument doc = JsonDocument.Parse(buffer);
            return doc.RootElement.Clone();
        }

        /// <summary>
        /// Converts a dictionary of name-value pairs into a dictionary of <see cref="JsonElement"/> values.
        /// Values may be <see langword="null"/>, <see cref="JsonElement"/>, <see cref="JsonDocument"/>,
        /// or any serializable object. Null values and undefined <see cref="JsonElement"/> instances are
        /// serialized as JSON <c>null</c>.
        /// </summary>
        /// <param name="input">Dictionary with argument values, or <see langword="null"/>.</param>
        /// <returns>A read-only dictionary mapping each key to its corresponding <see cref="JsonElement"/>.</returns>
        public static IReadOnlyDictionary<string, JsonElement> ToJsonSchemaDictionary(IDictionary<string, object?>? input)
        {
            Dictionary<string, JsonElement> result = new Dictionary<string, JsonElement>();

            if (input != null)
            {
                foreach (KeyValuePair<string, object?> kvp in input)
                {
                    object? value = kvp.Value;

                    JsonElement element = value switch
                    {
                        JsonElement je when je.ValueKind != JsonValueKind.Undefined => je.Clone(),
                        JsonElement => JsonSerializer.SerializeToElement<object?>(null),
                        JsonDocument jd => jd.RootElement.Clone(),
                        _ => JsonSerializer.SerializeToElement(value),
                    };

                    result.Add(kvp.Key, element);
                }
            }

            return result;
        }

        /// <summary>
        /// Validates a JSON string against a JSON schema.
        /// </summary>
        /// <param name="schema">JSON schema.</param>
        /// <param name="json">JSON string to validate.</param>
        /// <returns><see langword="true"/> if <paramref name="json"/> conforms to <paramref name="schema"/>; otherwise <see langword="false"/>.</returns>
        public static bool IsValidAgainstSchema(JsonElement schema, string json)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                return IsValidAgainstSchema(schema, document.RootElement.Clone());
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// Validates a JSON element against a JSON schema.
        /// </summary>
        /// <param name="schema">JSON schema.</param>
        /// <param name="json">JSON instance to validate.</param>
        /// <returns><see langword="true"/> if <paramref name="json"/> conforms to <paramref name="schema"/>; otherwise <see langword="false"/>.</returns>
        public static bool IsValidAgainstSchema(JsonElement schema, JsonElement json)
        {
            JsonSchema jsonSchema = JsonSchema.Build(schema);
            EvaluationResults results = jsonSchema.Evaluate(json);
            return results.IsValid;
        }


        /// <summary>
        /// Unwraps a <see cref="JsonElement"/> into a CLR primitive, or returns a cloned element for objects and arrays.
        /// </summary>
        /// <param name="element">The JSON element to unwrap.</param>
        /// <returns>A <see cref="string"/>, <see cref="double"/>, <see cref="bool"/>, cloned <see cref="JsonElement"/>, or <see langword="null"/>.</returns>
        private static object? GetElementValue(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Undefined:
                case JsonValueKind.Null:
                    return null;

                case JsonValueKind.String:
                    return element.GetString();

                case JsonValueKind.Number:
                    return element.GetDouble();

                case JsonValueKind.True:
                    return true;

                case JsonValueKind.False:
                    return false;

                case JsonValueKind.Object:
                case JsonValueKind.Array:
                    return element.Clone();

                default:
                    return element.GetRawText();
            }
        }
    }
}
