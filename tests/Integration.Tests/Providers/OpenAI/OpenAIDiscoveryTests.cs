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
    public async Task Models_RefreshCloudIdsWithRegistryCapabilities()
    {
        string apiKey = RequireApiKey("OPENAI_API_KEY");
        using DiscoveryHandler handler = new();
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using OpenAIModelProvider provider = new(apiKey, http);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        await provider.RefreshModelsAsync(cancellation.Token);
        AssertValidCatalog(provider);

        JsonElement raw = handler.Pages.Single();
        HashSet<string> registeredIds = Core.ModelRegistry.OpenAI.AllModels.Select(model => model.Id)
            .ToHashSet(StringComparer.Ordinal);
        string[] expectedIds = raw.GetProperty("data").EnumerateArray()
            .Select(model => model.GetProperty("id").GetString()!)
            .Where(registeredIds.Contains).ToArray();
        CollectionAssert.AreEqual(expectedIds, provider.SupportedModels.Select(model => model.Id).ToArray());
        foreach (IModelInfo model in provider.SupportedModels)
        {
            Assert.AreSame(Core.ModelRegistry.OpenAI.AllModels.Single(entry => entry.Id == model.Id), model);
        }
    }
}
