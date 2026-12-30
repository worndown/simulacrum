using System.Text.Json;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.Google;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class GoogleDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshSupportedCloudMetadata()
    {
        string apiKey = RequireApiKey("GEMINI_API_KEY");
        using DiscoveryHandler handler = new();
        using HttpClient http = new(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        using GoogleModelProvider provider = new(apiKey, http);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token);
        AssertValidCatalog(models);
        JsonElement[] sources = handler.Pages.SelectMany(page => page.GetProperty("models").EnumerateArray()).ToArray();
        Assert.HasCount(sources.Length, models);
        for (int i = 0; i < sources.Length; i++)
        {
            JsonElement source = sources[i];
            ModelInfo model = models[i];
            string id = source.GetProperty("name").GetString()!;
            Assert.AreEqual(id.StartsWith("models/", StringComparison.Ordinal) ? id[7..] : id, model.Id);
            string? name = source.TryGetProperty("displayName", out JsonElement displayName) ? displayName.GetString() : null;
            Assert.AreEqual(string.IsNullOrWhiteSpace(name) ? model.Id : name, model.Name);
            Assert.AreEqual(source.TryGetProperty("inputTokenLimit", out JsonElement input) ? input.GetInt32() : (int?)null, model.ContextLength);
            Assert.AreEqual(source.TryGetProperty("outputTokenLimit", out JsonElement output) ? output.GetInt32() : (int?)null, model.MaxOutputTokens);
            Assert.IsNull(model.Embedding);
        }
    }
}
