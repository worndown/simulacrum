using System.Text.Json;
using Anthropic;
using Anthropic.Models.Models;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Anthropic;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;
using AnthropicModelInfo = Anthropic.Models.Models.ModelInfo;

namespace Simulacrum.AI.Integration.Tests.Providers.Anthropic;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class AnthropicDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshSupportedCloudMetadataAndRestoreOffline()
    {
        string apiKey = RequireApiKey(AnthropicProvider.ApiKeyEnvVar);
        using ModelCacheTestDirectory directory = new();
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
        AnthropicClient client = new() { ApiKey = apiKey, HttpClient = http, MaxRetries = 0 };
        using AnthropicProvider provider = new(apiKey, directory.Path, client);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        await provider.RefreshModelsAsync(cancellation.Token);
        AssertValidCatalog(provider);

        AnthropicModelInfo[] sources = ReadCachePayload(directory)
            .Deserialize<AnthropicModelInfo[]>(ModelCatalogCache.JsonOptions)!;
        foreach (IModelInfo model in provider.SupportedModels)
        {
            AnthropicModelInfo source = sources.Single(entry => entry.ID == model.Id);
            IModelInfo? registered = Core.ModelRegistry.Anthropic.AllModels.FirstOrDefault(entry => entry.Id == model.Id);
            Assert.IsTrue(source.Lifecycle == ModelInfoLifecycle.Active);
            if (source.Capabilities is { } capabilities)
            {
                Assert.IsTrue(capabilities.Thinking.Supported);
                Assert.IsTrue(capabilities.Thinking.Types.Adaptive.Supported);
            }

            Assert.AreEqual(source.DisplayName, model.Name);
            Assert.AreEqual(source.MaxInputTokens ?? registered!.ContextLength, (long)model.ContextLength);
            Assert.AreEqual(source.MaxTokens ?? registered!.MaxTokens, (long)model.MaxTokens);
        }

        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using AnthropicProvider restored = new(apiKey, directory.Path, new AnthropicClient
        {
            ApiKey = apiKey, BaseUrl = client.BaseUrl, HttpClient = offlineHttp, MaxRetries = 0
        });
        AssertRestoredCatalog(provider, restored);
        Assert.IsEmpty(offline.Requests);
    }
}