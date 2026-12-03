using System.Text.Json;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Integration.Tests.Providers;

internal static class DiscoveryTestSupport
{
    internal static string RequireApiKey(string variable)
    {
        string? apiKey = SystemUtil.GetEnvironmentVariableValue(variable);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Assert.Inconclusive($"{variable} is required for live model discovery.");
        }

        return apiKey;
    }

    internal static JsonElement ReadCachePayload(ModelCacheTestDirectory directory)
    {
        string file = Directory.GetFiles(directory.Path, "*.models.json").Single();
        using JsonDocument envelope = JsonDocument.Parse(File.ReadAllText(file));
        return envelope.RootElement.GetProperty("payload").Clone();
    }

    internal static void AssertValidCatalog(IAIProvider provider)
    {
        Assert.IsNotEmpty(provider.SupportedModels);
        foreach (IModelInfo model in provider.SupportedModels)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(model.Publisher));
            Assert.IsFalse(string.IsNullOrWhiteSpace(model.Id));
            Assert.IsFalse(string.IsNullOrWhiteSpace(model.Name));
            Assert.IsTrue(model.ContextLength > 0);
            Assert.IsTrue(model.MaxTokens > 0);
            ReasoningValidation.ValidateModel(model);
        }
    }

    internal static void AssertRestoredCatalog(IAIProvider original, IAIProvider restored)
    {
        // Model equality compares identity only; also check restored metadata and reasoning.
        Assert.AreEqual(
            JsonSerializer.Serialize(original.SupportedModels, ModelCatalogCache.JsonOptions),
            JsonSerializer.Serialize(restored.SupportedModels, ModelCatalogCache.JsonOptions));
    }
}