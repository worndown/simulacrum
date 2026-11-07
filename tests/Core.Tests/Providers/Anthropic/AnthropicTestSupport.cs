using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Simulacrum.AI.Tests.Utilities;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests.Providers;

internal static class AnthropicTestSupport
{
    internal const string Endpoint = "https://anthropic.invalid/";

    internal static AnthropicClient Client(ScriptedHttpHandler handler, string endpoint = Endpoint) => new()
    {
        ApiKey = "test-key",
        BaseUrl = endpoint,
        HttpClient = new HttpClient(handler),
        MaxRetries = 0
    };

    internal static JsonObject Support(bool supported) => new() { ["supported"] = supported };

    internal static JsonObject Source(string id = "new-model")
    {
        JsonObject source = JsonNode.Parse("""
            {
              "id":"new-model","display_name":"Cloud model","lifecycle":"active",
              "max_input_tokens":200000,"max_tokens":65536,
              "capabilities":{
                "image_input":{"supported":true},"pdf_input":{"supported":true},
                "thinking":{"supported":true,"types":{"adaptive":{"supported":true},"disabled":{"supported":true}}},
                "effort":{"supported":true,"low":{"supported":true},"medium":{"supported":true},
                  "high":{"supported":true},"xhigh":{"supported":true},"max":{"supported":true}}
              }
            }
            """)!.AsObject();
        source["id"] = id;
        return source;
    }

    internal static JsonArray Models(JsonObject[] models) => new(models.Select(model => model.DeepClone()).ToArray());
    internal static void Seed(ModelCatalogCache cache, params JsonObject[] models)
        => cache.Store(JsonSerializer.SerializeToElement(Models(models)));
    internal static string Page(params JsonObject[] models) => Page(false, models);
    internal static string Page(bool hasMore, params JsonObject[] models) => new JsonObject
    {
        ["data"] = Models(models),
        ["has_more"] = hasMore,
        ["first_id"] = models.FirstOrDefault()?["id"]?.DeepClone(),
        ["last_id"] = models.LastOrDefault()?["id"]?.DeepClone()
    }.ToJsonString();
}
