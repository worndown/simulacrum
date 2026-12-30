using Simulacrum.AI;

namespace Chat;

internal static class ChatModelCatalog
{
    public static ModelInfo[] GetCandidates(IReadOnlyList<ModelInfo> models) => models
        .Where(model => model.Supports(ModelOperations.Chat) != false).ToArray();

    public static string Describe(ModelInfo model) =>
        $"{model.Id}: {model.Name} (chat support {(model.Supports(ModelOperations.Chat) == true ? "confirmed" : "unknown")})";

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
            "openrouter" => SetProvider(Provider.OpenRouter, out provider),
            "llama" => SetProvider(Provider.LLama, out provider),
            _ => false
        };
    }

    public static string GetProviderList()
    {
        return "openai, azure, anthropic, google, deepseek, openrouter, llama";
    }

    private static bool SetProvider(Provider value, out Provider provider)
    {
        provider = value;
        return true;
    }
}
