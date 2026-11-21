using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients
{
    /// <summary>
    /// Prepares canonical tool values for cloud clients. Mixed content uses polymorphic
    /// JSON text where the client does not supply native multimodal function output.
    /// </summary>
    internal static class ToolResultRenderer
    {
        public static string Render(FunctionResultContent content, string protocol)
        {
            try
            {
                return NormalizeValue(content.Result, content.Exception) switch
                {
                    null => "null",
                    string text => text,
                    JsonElement json => json.GetRawText(),
                    _ => throw new InvalidOperationException("Unexpected prepared tool value.")
                };
            }
            catch (Exception exception)
            {
                throw PreparationError(protocol, content.CallId, exception);
            }
        }

        // JsonElement values detach objects from SDK-specific serialization and retain
        // AIContent discriminators. Text stays a string for native structured responses.
        public static object? NormalizeValue(object? value, Exception? exception = null)
        {
            return value switch
            {
                null => exception?.Message,
                string text => text,
                TextContent text => text.Text,
                JsonElement json => NormalizeJson(json),
                JsonDocument document => document.RootElement.Clone(),
                AIContent content => JsonSerializer.SerializeToElement<AIContent>(content, AIJsonUtilities.DefaultOptions),
                IEnumerable<AIContent> contents => NormalizeContents(contents),
                object result => JsonSerializer.SerializeToElement(result, AIJsonUtilities.DefaultOptions)
            };
        }

        public static InvalidOperationException PreparationError(string protocol, string callId, Exception exception)
            => new($"Failed to prepare {protocol} tool result for call '{callId}'. " +
                "The result must contain defined JSON or a supported serializable value.", exception);

        private static object NormalizeJson(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Undefined)
            {
                throw new InvalidOperationException("An undefined JsonElement cannot be rendered as a tool result.");
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.Clone();
        }

        private static object NormalizeContents(IEnumerable<AIContent> values)
        {
            // Snapshot once: tool results can be lazy, single-pass enumerables.
            AIContent[] contents = values.ToArray();
            if (contents.Length > 0 && contents.All(content => content is TextContent))
            {
                return string.Join("\n", contents.Cast<TextContent>().Select(content => content.Text));
            }

            // The declared base type supplies the discriminator and supported derived properties.
            return JsonSerializer.SerializeToElement<AIContent[]>(contents, AIJsonUtilities.DefaultOptions);
        }
    }
}
