using Simulacrum.AI;
using ModelRegistry = Simulacrum.AI.Core.ModelRegistry;

namespace Chat;

internal static class ChatModelCatalog
{
    private static readonly IReadOnlyDictionary<Provider, IReadOnlyList<IModelInfo>> ModelsByProvider =
        new Dictionary<Provider, IReadOnlyList<IModelInfo>>
        {
            [Provider.OpenAI] = ModelRegistry.OpenAI.AllModels,
            [Provider.Azure] = ModelRegistry.OpenAI.AllModels,
            [Provider.Anthropic] = ModelRegistry.Anthropic.AllModels,
            [Provider.Google] = ModelRegistry.Google.AllModels,
            [Provider.DeepSeek] = ModelRegistry.DeepSeek.AllModels
        };

    public static IReadOnlyList<IModelInfo> GetModels(Provider provider)
    {
        return ModelsByProvider.GetValueOrDefault(provider) ?? [];
    }

    public static string GetSuggestedModelId(Provider provider)
    {
        return provider switch
        {
            Provider.OpenAI => ModelRegistry.OpenAI.Gpt54Mini.Id,
            Provider.Azure => ModelRegistry.OpenAI.Gpt54Mini.Id,
            Provider.Anthropic => ModelRegistry.Anthropic.ClaudeSonnet55.Id,
            Provider.Google => ModelRegistry.Google.Gemini38Flash.Id,
            Provider.DeepSeek => ModelRegistry.DeepSeek.DeepSeek4Flash.Id,
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown provider.")
        };
    }

    public static bool TryGetModel(Provider provider, string? modelId, out IModelInfo? modelInfo)
    {
        modelInfo = null;
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return false;
        }

        modelInfo = GetModels(provider)
            .FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));

        return modelInfo is not null;
    }

    public static bool TryParseProvider(string? value, out Provider provider)
    {
        provider = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string normalized = value
            .Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

        return normalized switch
        {
            "openai" => SetProvider(Provider.OpenAI, out provider),
            "azure" or "azureopenai" => SetProvider(Provider.Azure, out provider),
            "anthropic" => SetProvider(Provider.Anthropic, out provider),
            "google" or "gemini" => SetProvider(Provider.Google, out provider),
            "deepseek" => SetProvider(Provider.DeepSeek, out provider),
            "llama" => SetProvider(Provider.LLama, out provider),
            _ => false
        };
    }

    public static string GetProviderList()
    {
        return "openai, azure, anthropic, google, deepseek, llama";
    }

    private static bool SetProvider(Provider value, out Provider provider)
    {
        provider = value;
        return true;
    }
}