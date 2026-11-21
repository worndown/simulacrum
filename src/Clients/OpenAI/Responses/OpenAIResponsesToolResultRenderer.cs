using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.OpenAI.Responses
{
    /// <summary>
    /// Prepares the string-valued function output supported by the OpenAI Responses SDK.
    /// Mixed content is preserved as polymorphic JSON text, not native multimodal input.
    /// </summary>
    internal static class OpenAIResponsesToolResultRenderer
    {
        public static string Render(FunctionResultContent content)
        {
            try
            {
                return content.Result switch
                {
                    null => content.Exception?.Message ?? "null",
                    string text => text,
                    TextContent text => text.Text,
                    JsonElement json => RenderJson(json),
                    JsonDocument document => document.RootElement.GetRawText(),
                    AIContent value => JsonSerializer.Serialize<AIContent>(value, AIJsonUtilities.DefaultOptions),
                    IEnumerable<AIContent> values => RenderContents(values),
                    object value => JsonSerializer.Serialize(value, AIJsonUtilities.DefaultOptions)
                };
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    $"Failed to prepare OpenAI Responses tool result for call '{content.CallId}'. " +
                    "The result must contain defined JSON or a supported serializable value.", exception);
            }
        }

        private static string RenderJson(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Undefined)
            {
                throw new InvalidOperationException("An undefined JsonElement cannot be rendered as a tool result.");
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
        }

        private static string RenderContents(IEnumerable<AIContent> values)
        {
            // Snapshot once: tool results can be lazy, single-pass enumerables.
            AIContent[] contents = values.ToArray();
            if (contents.Length == 0)
            {
                return "[]";
            }

            if (contents.All(content => content is TextContent))
            {
                return string.Join("\n", contents.Cast<TextContent>().Select(content => content.Text));
            }

            // The declared base type supplies the discriminator and supported derived properties.
            return JsonSerializer.Serialize<AIContent[]>(contents, AIJsonUtilities.DefaultOptions);
        }
    }
}
