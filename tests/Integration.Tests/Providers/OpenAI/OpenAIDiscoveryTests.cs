using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.OpenAI;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.OpenAI;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class OpenAIDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshCloudIdsWithRegistryCapabilitiesAndRestoreOffline()
    {
        string apiKey = RequireApiKey("OPENAI_API_KEY");
        using ModelCacheTestDirectory directory = new();
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
        using OpenAIProvider provider = new(apiKey, http, directory.Path);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        await provider.RefreshModelsAsync(cancellation.Token);
        AssertValidCatalog(provider);

        JsonElement responses = ReadCachePayload(directory).GetProperty("responses");
        Assert.AreEqual(1, responses.GetArrayLength());
        using JsonDocument raw = JsonDocument.Parse(responses[0].GetString()!);
        HashSet<string> registeredIds = Core.ModelRegistry.OpenAI.AllModels.Select(model => model.Id)
            .ToHashSet(StringComparer.Ordinal);
        string[] expectedIds = raw.RootElement.GetProperty("data").EnumerateArray()
            .Select(model => model.GetProperty("id").GetString()!)
            .Where(registeredIds.Contains).ToArray();
        CollectionAssert.AreEqual(expectedIds, provider.SupportedModels.Select(model => model.Id).ToArray());
        foreach (IModelInfo model in provider.SupportedModels)
        {
            Assert.AreSame(Core.ModelRegistry.OpenAI.AllModels.Single(entry => entry.Id == model.Id), model);
        }

        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using OpenAIProvider restored = new(apiKey, offlineHttp, directory.Path);
        AssertRestoredCatalog(provider, restored);
        Assert.IsEmpty(offline.Requests);
    }
}