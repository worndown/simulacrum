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
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token);
        ModelInfo[] chatModels = models.Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        AssertValidCatalog(chatModels);

        JsonElement raw = handler.Pages.Single();
        JsonElement data = raw.GetProperty("data");
        Assert.HasCount(data.GetArrayLength(), chatModels);
        for (int i = 0; i < data.GetArrayLength(); i++)
        {
            ModelInfo model = chatModels[i];
            Assert.AreEqual(data[i].GetProperty("id").GetString(), model.Id);
            string? name = data[i].TryGetProperty("name", out JsonElement displayName) ? displayName.GetString() : null;
            Assert.AreEqual(string.IsNullOrWhiteSpace(name) ? model.Id : name, model.Name);
            Assert.AreEqual(data[i].TryGetProperty("context_window", out JsonElement context) && context.ValueKind != JsonValueKind.Null ? context.GetInt32() : (int?)null, model.ContextLength);
            Assert.AreEqual(data[i].TryGetProperty("max_output_tokens", out JsonElement output) && output.ValueKind != JsonValueKind.Null ? output.GetInt32() : (int?)null, model.MaxOutputTokens);
        }
    }
}
