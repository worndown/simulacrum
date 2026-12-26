using System.Text.Json;
using Simulacrum.AI.Providers.DeepSeek;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.DeepSeek;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class DeepSeekDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshAndMatchCloudResponseMetadata()
    {
        string apiKey = RequireApiKey(DeepSeekModelProvider.ApiKeyEnvVar);

        using DiscoveryHandler handler = new();
        using HttpClient http = new(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using DeepSeekModelProvider provider = new(apiKey, http);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        await provider.RefreshModelsAsync(cancellation.Token);
        AssertValidCatalog(provider);

        JsonElement raw = handler.Pages.Single();
        JsonElement data = raw.GetProperty("data");
        Assert.HasCount(data.GetArrayLength(), provider.SupportedModels);
        for (int i = 0; i < data.GetArrayLength(); i++)
        {
            IModelInfo model = provider.SupportedModels[i];
            Assert.AreEqual(data[i].GetProperty("id").GetString(), model.Id);
            string? name = data[i].TryGetProperty("name", out JsonElement displayName) ? displayName.GetString() : null;
            Assert.AreEqual(string.IsNullOrWhiteSpace(name) ? model.Id : name, model.Name);
            Assert.AreEqual(data[i].GetProperty("context_window").GetInt32(), model.ContextLength);
            Assert.AreEqual(data[i].GetProperty("max_output_tokens").GetInt32(), model.MaxTokens);
        }
    }
}
