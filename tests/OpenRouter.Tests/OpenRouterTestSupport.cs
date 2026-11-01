namespace OpenRouter.Tests;

internal static class OpenRouterFixture
{
    public static string Read() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "models_response.json"));
}
