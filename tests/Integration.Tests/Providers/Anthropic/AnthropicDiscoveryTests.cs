using System.Text.Json;
using Anthropic;
using Anthropic.Models.Models;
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
    public async Task Models_RefreshSupportedCloudMetadata()
    {
        string apiKey = RequireApiKey(AnthropicModelProvider.ApiKeyEnvVar);
        using DiscoveryHandler handler = new();
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        AnthropicClient client = new() { ApiKey = apiKey, HttpClient = http, MaxRetries = 0 };
        using AnthropicModelProvider provider = new(apiKey, client);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token);
        ModelInfo[] chatModels = models.Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        AssertValidCatalog(chatModels);

        AnthropicModelInfo[] sources = handler.Pages
            .SelectMany(page => page.GetProperty("data").Deserialize<AnthropicModelInfo[]>()!).ToArray();
        foreach (ModelInfo model in chatModels)
        {
            AnthropicModelInfo source = sources.Single(entry => entry.ID == model.Id);
            ModelInfo? registered = Core.ModelRegistry.Anthropic.AllModels.FirstOrDefault(entry => entry.Id == model.Id);
            Assert.IsTrue(source.Lifecycle == ModelInfoLifecycle.Active);
            if (source.Capabilities is { } capabilities)
            {
                Assert.IsTrue(capabilities.Thinking.Supported);
                Assert.IsTrue(capabilities.Thinking.Types.Adaptive.Supported);
            }

            Assert.AreEqual(source.DisplayName, model.Name);
            Assert.AreEqual(source.MaxInputTokens ?? registered!.ContextLength, (long?)model.ContextLength);
            Assert.AreEqual(source.MaxTokens ?? registered!.MaxOutputTokens, (long?)model.MaxOutputTokens);
        }
    }
}
