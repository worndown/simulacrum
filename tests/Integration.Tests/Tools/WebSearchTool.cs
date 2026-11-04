using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Integration.Tests.Tools
{
    public class WebSearchTool : AIFunctionDeclaration
    {
        private static readonly JsonDocument SchemaDoc = JsonDocument.Parse(
            """
            {
                "type": "object",
                "properties": {
                    "query": {
                        "type": "string",
                        "description": "The query to use for searching the web"
                    },
                    "pastDays": {
                        "type": [ "integer"],
                        "description": "The number of past days to restrict resulting URLs to. Value of 0 means no restriction on past days."
                    },
                    "sort": {
                        "type": [ "string", "null" ],
                        "description": "Optional sort expression to apply to the results. The sort parameter specifies that the results to be sorted, according to the specified expression i.e. sort by date."
                    }
                },
                "required": [
                    "query",
                    "pastDays",
                    "sort"
                ]
            }
            """);

        public override string Name => "web_search";

        public override string Description => "Searches the web using specified query and search options and returns results.";

        public override JsonElement JsonSchema => SchemaDoc.RootElement.Clone();
    }
}
