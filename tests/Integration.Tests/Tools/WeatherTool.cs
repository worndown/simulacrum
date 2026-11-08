using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Integration.Tests.Tools
{
    public class WeatherTool : AIFunctionDeclaration
    {
        private static readonly JsonDocument SchemaDoc = JsonDocument.Parse(
            """
            {
                "type": "object",
                "properties": {
                    "date": {
                        "type": "string",
                        "description": "The date for which weather information should be returned."
                    },
                    "latitude": {
                        "type": [ "number"],
                        "description": "The latitude."
                    },
                    "longitude": {
                        "type": [ "number" ],
                        "description": "The longitude."
                    }
                },
                "required": [
                    "date",
                    "latitude",
                    "longitude"
                ]
            }
            """);

        public override string Name => "weather_info";

        public override string Description => "Returns past, current or future weather information for the specified date and location.";

        public override JsonElement JsonSchema => SchemaDoc.RootElement.Clone();
    }
}
