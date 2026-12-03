namespace Simulacrum.AI.Core.Tests.Providers.OpenRouter;

internal static class OpenRouterFixture
{
    public static string Read() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "OpenRouter", "models_response.json"));
}
