namespace Simulacrum.AI.Tests.Chat;

internal static class FakeModelInfo
{
    internal static ModelInfo Create() => new("gpt-4o-mini") { Publisher = ModelPublishers.OpenAI, Name = "GPT-4o mini" };
}
