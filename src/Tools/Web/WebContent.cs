using System.Text.Json.Serialization;

namespace Simulacrum.AI.Web
{
    /// <summary>
    /// Contains a web page's title, URI, search snippet, and extracted text.
    /// </summary>
    public class WebContent
    {
        /// <summary>
        /// Gets or sets the web page title.
        /// </summary>
        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the web page URI.
        /// </summary>
        [JsonPropertyName("uri")]
        public string Uri { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the snippet supplied by the search engine.
        /// </summary>
        [JsonPropertyName("snippet")]
        public string Snippet { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the extracted page text or fallback snippet.
        /// </summary>
        [JsonPropertyName("content")]
        public string Content { get; set; } = string.Empty;
    }
}
