using System.Text.Json;
using Simulacrum.AI.Providers;
using Simulacrum.AI.Tests.Utilities;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Integration.Tests;

[TestClass]
[TestCategory("Integration")]
public sealed class DeepSeekDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshAndMatchCloudResponseMetadata()
    {
        string? apiKey = SystemUtil.GetEnvironmentVariableValue(DeepSeekProvider.ApiKeyEnvVar);
        if (string.IsNullOrWhiteSpace(apiKey)) Assert.Inconclusive("DEEPSEEK_API_KEY is required for live model discovery.");

        using ModelCacheTestDirectory directory = new();
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
        using DeepSeekProvider provider = new(apiKey, directory.Path, http);
        Assert.IsNotEmpty(provider.SupportedModels);
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        await provider.RefreshModelsAsync(cancellation.Token);

        string file = DeepSeekProvider.CreateModelCache(apiKey, directory.Path).FilePath!;
        using JsonDocument envelope = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement responses = envelope.RootElement.GetProperty("payload").GetProperty("responses");
        Assert.AreEqual(1, responses.GetArrayLength());
        using JsonDocument raw = JsonDocument.Parse(responses[0].GetString()!);
        JsonElement data = raw.RootElement.GetProperty("data");
        Assert.HasCount(data.GetArrayLength(), provider.SupportedModels);
        for (int i = 0; i < data.GetArrayLength(); i++)
        {
            IModelInfo model = provider.SupportedModels[i];
            Assert.AreEqual(data[i].GetProperty("id").GetString(), model.Id);
            Assert.AreEqual(data[i].GetProperty("name").GetString(), model.Name);
            Assert.AreEqual(data[i].GetProperty("context_window").GetInt32(), model.ContextLength);
            Assert.AreEqual(data[i].GetProperty("max_output_tokens").GetInt32(), model.MaxTokens);
            ReasoningValidation.ValidateModel(model);
        }

        using HttpClient offline = new();
        using DeepSeekProvider restored = new(apiKey, directory.Path, offline);
        CollectionAssert.AreEqual(provider.SupportedModels.ToArray(), restored.SupportedModels.ToArray());
    }
}
