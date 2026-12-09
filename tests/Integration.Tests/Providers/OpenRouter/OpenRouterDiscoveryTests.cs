using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.OpenRouter;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.OpenRouter;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class OpenRouterDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshCloudMetadataWithoutAliasesAndRestoreOffline()
    {
        string apiKey = RequireApiKey(OpenRouterProvider.ApiKeyEnvVar);
        using ModelCacheTestDirectory directory = new();
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
        using OpenRouterProvider provider = new(apiKey, http, directory.Path);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        await provider.RefreshModelsAsync(cancellation.Token);
        AssertValidCatalog(provider);

        OpenRouterModel[] sources = ReadCachePayload(directory).GetProperty("responses").EnumerateArray()
            .SelectMany(response => JsonSerializer.Deserialize<OpenRouterModelsResponse>(
                response.GetString()!, ModelCatalogCache.JsonOptions)!.Data!).ToArray();
        string[] expectedIds = sources.Select(model => model.Id)
            .Where(id => !id.EndsWith(":batch", StringComparison.Ordinal) &&
                         !id.EndsWith(":free", StringComparison.Ordinal) && !id.StartsWith("~", StringComparison.Ordinal)).ToArray();
        CollectionAssert.AreEqual(expectedIds, provider.SupportedModels.Select(model => model.Id).ToArray());
        foreach (IModelInfo model in provider.SupportedModels)
        {
            OpenRouterModel source = sources.Single(entry => entry.Id == model.Id);
            Assert.AreEqual(source.Name, model.Name);
            Assert.AreEqual(source.ContextLength, model.ContextLength);
            Assert.AreEqual(source.TopProvider?.MaxCompletionTokens ?? source.ContextLength, model.MaxTokens);
        }

        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using OpenRouterProvider restored = new(apiKey, offlineHttp, directory.Path);
        AssertRestoredCatalog(provider, restored);
        Assert.IsEmpty(offline.Requests);
    }
}