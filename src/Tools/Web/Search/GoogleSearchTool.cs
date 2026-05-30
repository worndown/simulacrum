using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Simulacrum.AI.Web.Search
{
    /// <summary>
    /// Google custom search based web search tool.
    /// </summary>
    public class GoogleSearchTool : DelegatingAIFunction, IDisposable
    {
        private static readonly JsonDocument SchemaDoc = JsonDocument.Parse(
            """
            {
                "type": "object",
                "properties": {
                    "query": {
                        "type": "string",
                        "description": "The search query. Prefer one well-formed query that captures the whole information need rather than several narrow ones."
                    },
                    "pastDays": {
                        "type": "integer",
                        "description": "Optional. Restrict results to pages from the last N days. Omit or 0 for no date restriction."
                    },
                    "sort": {
                        "type": "string",
                        "description": "Optional. Sort expression (e.g. 'date'). Omit for relevance-based ordering."
                    },
                    "numResults": {
                        "type": "integer",
                        "description": "Optional. Number of results to return, 1-10. Defaults to 5."
                    }
                },
                "required": [ "query" ]
            }
            """);

        /// <summary>
        /// Initializes a new instance of the GoogleSearchTool class.
        /// </summary>
        /// <param name="searchEngineId">Search engine id.</param>
        /// <param name="apiKey">Search API key.</param>
        public GoogleSearchTool(string searchEngineId, string apiKey)
            : this(searchEngineId, apiKey, loggerFactory: null)
        {
        }

        /// <summary>
        /// Initializes a new instance of the GoogleSearchTool class.
        /// </summary>
        /// <param name="searchEngineId">Search engine id.</param>
        /// <param name="apiKey">Search API key.</param>
        /// <param name="loggerFactory">Logger factory used to create the internal function logger.</param>
        public GoogleSearchTool(string searchEngineId, string apiKey, ILoggerFactory? loggerFactory)
            : base(new GoogleSearchFunction(searchEngineId, apiKey, loggerFactory?.CreateLogger<GoogleSearchFunction>()))
        {
        }

        /// <summary>
        /// Gets tool's name.
        /// </summary>
        public override string Name => "web_search";

        /// <summary>
        /// Gets tool's description.
        /// </summary>
        public override string Description =>
            "Searches the web with the given query and returns up to 10 top results. Each result contains a title, URL, " +
            "a short Google snippet, and the extracted readable page content (roughly 2500 characters). " +
            "A single call is usually enough to answer a question — issue additional calls only to investigate a distinctly different topic. " +
            "Repeated calls with the same or similar queries are cached, but still cost latency, so prefer broad queries.";

        /// <summary>
        /// Gets tool's input schema.
        /// </summary>
        public override JsonElement JsonSchema => SchemaDoc.RootElement.Clone();

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            if (this.InnerFunction is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
