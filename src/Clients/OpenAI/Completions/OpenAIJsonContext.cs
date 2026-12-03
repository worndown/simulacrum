namespace Simulacrum.AI.Clients.OpenAI.Completions
{
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Represents a text, image, or file element serialized as function tool output.
    /// </summary>
    internal sealed class FunctionToolCallOutputElement
    {
        /// <summary>
        /// Gets or sets the output element's content type discriminator.
        /// </summary>
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        /// <summary>
        /// Gets or sets the text content of the output element.
        /// </summary>
        [JsonPropertyName("text")]
        public string? Text { get; set; }

        /// <summary>
        /// Gets or sets the URL of an image output element.
        /// </summary>
        [JsonPropertyName("image_url")]
        public string? ImageUrl { get; set; }

        /// <summary>
        /// Gets or sets the identifier of an uploaded file.
        /// </summary>
        [JsonPropertyName("file_id")]
        public string? FileId { get; set; }

        /// <summary>
        /// Gets or sets inline encoded file data.
        /// </summary>
        [JsonPropertyName("file_data")]
        public string? FileData { get; set; }

        /// <summary>
        /// Gets or sets the URL of a file output element.
        /// </summary>
        [JsonPropertyName("file_url")]
        public string? FileUrl { get; set; }

        /// <summary>
        /// Gets or sets the file's display name.
        /// </summary>
        [JsonPropertyName("filename")]
        public string? FileName { get; set; }
    }

    /// <summary>
    /// Represents the object parameter schema serialized for an OpenAI function tool.
    /// </summary>
    internal sealed class ToolJson
    {
        /// <summary>
        /// Gets or sets the schema's JSON type, which defaults to object.
        /// </summary>
        [JsonPropertyName("type")]
        public string Type { get; set; } = "object";

        /// <summary>
        /// Gets or sets the names of required function parameters.
        /// </summary>
        [JsonPropertyName("required")]
        public HashSet<string> Required { get; set; } = [];

        /// <summary>
        /// Gets or sets the JSON schemas for declared function parameters.
        /// </summary>
        [JsonPropertyName("properties")]
        public Dictionary<string, JsonElement> Properties { get; set; } = [];

        /// <summary>
        /// Gets or sets whether the schema permits undeclared parameters.
        /// </summary>
        [JsonPropertyName("additionalProperties")]
        public bool AdditionalProperties { get; set; }

        /// <summary>
        /// Gets or sets additional schema keywords preserved during JSON serialization.
        /// </summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    /// <summary>
    /// Provides source-generated JSON serialization metadata for OpenAI tool schemas and output values.
    /// </summary>
    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web,
        UseStringEnumConverter = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true)]
    [JsonSerializable(typeof(ToolJson))]
    [JsonSerializable(typeof(IDictionary<string, object?>))]
    [JsonSerializable(typeof(string))]
    [JsonSerializable(typeof(string[]))]
    [JsonSerializable(typeof(IEnumerable<string>))]
    [JsonSerializable(typeof(JsonElement))]
    [JsonSerializable(typeof(List<FunctionToolCallOutputElement>))]
    internal partial class OpenAIJsonContext : JsonSerializerContext
    {
    }
}
