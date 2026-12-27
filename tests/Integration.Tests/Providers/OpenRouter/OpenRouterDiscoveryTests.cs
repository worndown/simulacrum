using System.Text.Json;
using Simulacrum.AI.Providers.OpenRouter;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.OpenRouter;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class OpenRouterDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshEveryVariantAndAdvertisedMetadata()
    {
        string apiKey = RequireApiKey(OpenRouterModelProvider.ApiKeyEnvVar);
        using DiscoveryHandler handler = new();
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using OpenRouterModelProvider provider = new(apiKey, http);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token);
        AssertValidCatalog(models);

        OpenRouterModel[] sources = handler.Pages
            .SelectMany(page => page.Deserialize<OpenRouterModelsResponse>(JsonSerializerOptions.Web)!.Data!).ToArray();
        CollectionAssert.AreEqual(sources.Select(model => model.Id).ToArray(), models.Select(model => model.Id).ToArray());
        for (int i = 0; i < sources.Length; i++)
        {
            OpenRouterModel source = sources[i];
            ModelInfo model = models[i];
            Assert.AreEqual(string.IsNullOrWhiteSpace(source.Name) ? source.Id : source.Name, model.Name);
            Assert.AreEqual(source.ContextLength, model.ContextLength);
            Assert.AreEqual(source.TopProvider?.MaxCompletionTokens, model.MaxOutputTokens);
        }
    }
}
