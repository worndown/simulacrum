using System.Text.Json;
using Google.GenAI;
using Google.GenAI.Types;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.Google;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class GoogleDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshSupportedCloudMetadata()
    {
        string apiKey = RequireApiKey("GEMINI_API_KEY");
        using DiscoveryHandler handler = new();
        using GoogleModelProvider provider = new(apiKey, () => new Client(
            vertexAI: false,
            apiKey: apiKey,
            httpOptions: new HttpOptions { RetryOptions = new HttpRetryOptions { Attempts = 1 } },
            clientOptions: new ClientOptions
            {
                HttpClientFactory = () => new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) }
            }));
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        IReadOnlyList<IModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token);
        IModelInfo[] chatModels = models.Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();
        AssertValidCatalog(chatModels);

        JsonElement[] sources = handler.Pages.SelectMany(page => page.GetProperty("models").EnumerateArray()).ToArray();
        foreach (IModelInfo model in chatModels)
        {
            JsonElement source = sources.Single(entry =>
            {
                string? id = entry.GetProperty("name").GetString();
                return id == "models/" + model.Id || id == model.Id;
            });
            IModelInfo? registered = Core.ModelRegistry.Google.AllModels.FirstOrDefault(entry => entry.Id == model.Id);
            Assert.IsTrue(source.GetProperty("supportedGenerationMethods").EnumerateArray().Any(action => action.GetString() == "generateContent"));
            Assert.IsFalse(model.Id.Contains("preview", StringComparison.Ordinal));
            Assert.IsFalse(model.Id.Contains("embedding", StringComparison.Ordinal));
            string? name = source.TryGetProperty("displayName", out JsonElement displayName) ? displayName.GetString() : null;
            Assert.AreEqual(string.IsNullOrWhiteSpace(name) ? model.Id : name, model.Name);
            Assert.AreEqual(source.TryGetProperty("inputTokenLimit", out JsonElement input) ? input.GetInt32() : registered!.ContextLength, model.ContextLength);
            Assert.AreEqual(source.TryGetProperty("outputTokenLimit", out JsonElement output) ? output.GetInt32() : registered!.MaxTokens, model.MaxTokens);
        }
    }
}
