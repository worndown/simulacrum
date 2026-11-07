namespace Simulacrum.AI.Tests.Providers;

internal static class OpenRouterFixture
{
    public static string Read() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "OpenRouter", "models_response.json"));
}
