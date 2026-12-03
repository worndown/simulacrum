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
        /// <summary>
        /// Renders a normalized tool result as text and adds protocol and call context to preparation failures.
        /// </summary>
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

        /// <summary>
        /// Normalizes tool values to null, text, or detached JSON while preserving supported content discriminators.
        /// </summary>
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

        /// <summary>
        /// Creates a tool result preparation exception with protocol and call identifiers and the underlying failure.
        /// </summary>
        public static InvalidOperationException PreparationError(string protocol, string callId, Exception exception)
            => new($"Failed to prepare {protocol} tool result for call '{callId}'. " +
                "The result must contain defined JSON or a supported serializable value.", exception);

        /// <summary>
        /// Detaches a defined JSON value, returning JSON string values as text and rejecting undefined values.
        /// </summary>
        private static object NormalizeJson(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Undefined)
            {
                throw new InvalidOperationException("An undefined JsonElement cannot be rendered as a tool result.");
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.Clone();
        }

        /// <summary>
        /// Snapshots tool content once, joining text-only values or serializing mixed content with type discriminators.
        /// </summary>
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
