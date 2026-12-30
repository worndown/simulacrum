using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests.Providers.Anthropic;

internal static class AnthropicTestSupport
{
    internal const string Endpoint = "https://anthropic.invalid/";

    internal const string CanonicalUsage = """
                                           {"input_tokens":25,"cache_creation_input_tokens":7,"cache_read_input_tokens":3,"output_tokens":99,
                                            "cache_creation":{"ephemeral_5m_input_tokens":5,"ephemeral_1h_input_tokens":2},
                                            "output_tokens_details":{"thinking_tokens":11}}
                                           """;

    internal const string CanonicalStartUsage = """
                                                {"input_tokens":25,"cache_creation_input_tokens":7,"cache_read_input_tokens":3,"output_tokens":11,
                                                 "cache_creation":{"ephemeral_5m_input_tokens":5,"ephemeral_1h_input_tokens":2},
                                                 "output_tokens_details":{"thinking_tokens":11}}
                                                """;

    internal static AnthropicClient Client(ScriptedHttpHandler handler, string endpoint = Endpoint) => new()
    {
        ApiKey = "test-key",
        BaseUrl = endpoint,
        HttpClient = new HttpClient(handler),
        MaxRetries = 0
    };

    internal static AnthropicMessagesChatClient ChatClient(ScriptedHttpHandler handler)
        => new(Client(handler), ModelRegistry.Anthropic.ClaudeHaiku55);

    internal static Microsoft.Extensions.AI.ChatOptions Budget(Microsoft.Extensions.AI.ChatOptions? options = null)
    {
        Microsoft.Extensions.AI.ChatOptions request = options?.Clone() ?? new();
        request.MaxOutputTokens ??= 2048;
        return request;
    }

    internal static Microsoft.Extensions.AI.ChatOptions? RequestOptions(Microsoft.Extensions.AI.IChatClient client,
        Microsoft.Extensions.AI.ChatOptions? options = null) => client is AnthropicMessagesChatClient ? Budget(options) : options;

    internal static string MessageResponse(string usage) => $$"""
                                                              {"id":"msg1","type":"message","role":"assistant","model":"test-model",
                                                               "content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{{usage}}}
                                                              """;

    internal static string MessageStream(string startUsage, params string[] deltaUsages)
    {
        List<string> events =
        [
            $$$"""{"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model","content":[],"stop_reason":null,"stop_sequence":null,"usage":{{{startUsage}}}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"ok"}}""",
            """{"type":"content_block_stop","index":0}"""
        ];
        events.AddRange(deltaUsages.Select(usage => $$"""
                                                      {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{{usage}}}
                                                      """));
        events.Add("""{"type":"message_stop"}""");
        return string.Concat(events.Select(json =>
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return $"event: {document.RootElement.GetProperty("type").GetString()}\ndata: {JsonSerializer.Serialize(document.RootElement)}\n\n";
        }));
    }

    internal static HttpResponseMessage SseResponse(string sse)
        => new(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };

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

    internal static string Page(params JsonObject[] models) => Page(false, models);

    internal static string Page(bool hasMore, params JsonObject[] models) => new JsonObject
    {
        ["data"] = Models(models),
        ["has_more"] = hasMore,
        ["first_id"] = models.FirstOrDefault()?["id"]?.DeepClone(),
        ["last_id"] = models.LastOrDefault()?["id"]?.DeepClone()
    }.ToJsonString();
}
