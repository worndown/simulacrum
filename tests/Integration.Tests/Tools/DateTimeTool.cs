using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Integration.Tests.Tools
{
    public class DateTimeTool : AIFunctionDeclaration
    {
        private static readonly JsonDocument SchemaDoc = JsonDocument.Parse(
            """
            {
                "type": "object"
            }
            """);

        public override string Name => "get_datetime";

        public override string Description => "Returns current date and time.";

        public override JsonElement JsonSchema => SchemaDoc.RootElement.Clone();
    }
}
