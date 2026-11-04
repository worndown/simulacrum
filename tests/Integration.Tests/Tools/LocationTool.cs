using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Integration.Tests.Tools
{
    public class LocationTool : AIFunctionDeclaration
    {
        private static readonly JsonDocument SchemaDoc = JsonDocument.Parse(
            """
            {
                "type": "object"
            }
            """);

        public override string Name => "get_location";

        public override string Description => "Returns user's current location information: city, country, region and latitude/longitude coordinates.";

        public override JsonElement JsonSchema => SchemaDoc.RootElement.Clone();
    }

    public class LocationInfo
    {
        [JsonPropertyName("city")]
        public string City { get; set; } = string.Empty;

        [JsonPropertyName("region")]
        public string Region { get; set; } = string.Empty;

        [JsonPropertyName("region_code")]
        public string RegionCode { get; set; } = string.Empty;

        [JsonPropertyName("country")]
        public string Country { get; set; } = string.Empty;

        [JsonPropertyName("country_code")]
        public string CountryCode { get; set; } = string.Empty;

        [JsonPropertyName("latitude")]
        public double Latitude { get; set; }

        [JsonPropertyName("longitude")]
        public double Longitude { get; set; }
    }
}
