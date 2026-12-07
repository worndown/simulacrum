using System.Text.Json;
using System.Text.Json.Nodes;
using Google.GenAI;
using Google.GenAI.Types;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core.Tests.Providers.Google;

internal static class GoogleTestSupport
{
    internal const string Error = """{"error":{"code":503,"message":"unavailable","status":"UNAVAILABLE"}}""";

    internal static Client OfflineFactory() => throw new AssertFailedException("A usable cache must not create an SDK client.");

    internal static GoogleInteractionsChatClient ChatClient(ScriptedHttpHandler handler)
        => new(Factory(handler)(), ModelRegistry.Google.Gemini4Hydrogen);

    internal static string Response(string parts) => $$$"""
                                                        {"responseId":"resp1","modelVersion":"gemini-test",
                                                         "candidates":[{"content":{"role":"model","parts":{{{parts}}}},"finishReason":"STOP"}],
                                                         "usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":2,"totalTokenCount":12}}
                                                        """;

    internal static Func<Client> Factory(ScriptedHttpHandler handler, List<TrackingHttpClient>? clients = null, string apiKey = "test-key") => () => new Client(
        vertexAI: false,
        apiKey: apiKey,
        httpOptions: new HttpOptions { BaseUrl = "https://generativelanguage.googleapis.com", RetryOptions = new HttpRetryOptions { Attempts = 1 } },
        clientOptions: new ClientOptions
        {
            HttpClientFactory = () =>
            {
                TrackingHttpClient client = new(handler);
                clients?.Add(client);
                return client;
            }
        });

    internal static Model Source(string id = "unknown") => new()
    {
        Name = "models/" + id,
        DisplayName = "Cloud model",
        InputTokenLimit = 200000,
        OutputTokenLimit = 8192,
        SupportedActions = ["generateContent", "countTokens"],
        Thinking = true
    };

    internal static Model EmbeddingSource(string id = "gemini-embedding-001") => new()
    {
        Name = "models/" + id,
        DisplayName = "Cloud embedding",
        SupportedActions = ["embedContent"]
    };

    internal static string Page(params Model[] models) => Page(null, models);

    internal static string Page(string? nextPageToken, params Model[] models)
    {
        JsonArray entries = [];
        foreach (Model model in models)
        {
            JsonObject entry = (JsonObject)JsonSerializer.SerializeToNode(model, ModelCatalogCache.JsonOptions)!;

            // The SDK maps the API's supportedGenerationMethods to Model.SupportedActions.
            entry["supportedGenerationMethods"] = entry["supportedActions"]?.DeepClone();
            entry.Remove("supportedActions");
            entries.Add(entry);
        }

        return new JsonObject { ["models"] = entries, ["nextPageToken"] = nextPageToken }.ToJsonString();
    }

    internal static void Seed(ModelCatalogCache cache, params Model[] models)
        => cache.Store(JsonSerializer.SerializeToElement(models, ModelCatalogCache.JsonOptions));

    internal sealed class TrackingHttpClient(ScriptedHttpHandler handler) : HttpClient(handler, disposeHandler: false)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                this.Disposed = true;
            }

            base.Dispose(disposing);
        }
    }
}
