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
    public async Task Models_RefreshCloudMetadataWithoutAliases()
    {
        string apiKey = RequireApiKey(OpenRouterModelProvider.ApiKeyEnvVar);
        using DiscoveryHandler handler = new();
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using OpenRouterModelProvider provider = new(apiKey, http);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token);
        ModelInfo[] chatModels = models.Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        AssertValidCatalog(chatModels);

        OpenRouterModel[] sources = handler.Pages
            .SelectMany(page => page.Deserialize<OpenRouterModelsResponse>(JsonSerializerOptions.Web)!.Data!).ToArray();
        string[] expectedIds = sources.Select(model => model.Id)
            .Where(id => !id.EndsWith(":batch", StringComparison.Ordinal) &&
                         !id.EndsWith(":free", StringComparison.Ordinal) && !id.StartsWith("~", StringComparison.Ordinal)).ToArray();
        CollectionAssert.AreEqual(expectedIds, chatModels.Select(model => model.Id).ToArray());
        foreach (ModelInfo model in chatModels)
        {
            OpenRouterModel source = sources.Single(entry => entry.Id == model.Id);
            Assert.AreEqual(source.Name, model.Name);
            Assert.AreEqual(source.ContextLength, model.ContextLength);
            Assert.AreEqual(source.TopProvider?.MaxCompletionTokens ?? source.ContextLength, model.MaxOutputTokens);
        }
    }
}
