using System.Text.Json;
using Simulacrum.AI.Providers.OpenAI;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.OpenAI;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class OpenAIDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshEveryCloudIdWithoutRegistryEnrichment()
    {
        string apiKey = RequireApiKey("OPENAI_API_KEY");
        using DiscoveryHandler handler = new();
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using OpenAIModelProvider provider = new(apiKey, http);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token);
        AssertValidCatalog(models);
        JsonElement raw = handler.Pages.Single();
        string[] expectedIds = raw.GetProperty("data").EnumerateArray().Select(model => model.GetProperty("id").GetString()!).ToArray();
        CollectionAssert.AreEqual(expectedIds, models.Select(model => model.Id).ToArray());
        foreach (ModelInfo model in models)
        {
            Assert.IsNull(model.Capabilities.Chat);
            Assert.IsNull(model.Capabilities.Embeddings);
            Assert.IsNull(model.ContextLength);
            Assert.IsNull(model.MaxOutputTokens);
            Assert.IsNull(model.Reasoning.IsSupported);
        }
    }
}
