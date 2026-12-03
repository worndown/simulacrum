using Simulacrum.Samples.LLamaAcceptance;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class NativeCombinedAcceptanceTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ImagePdfAndFunctionRoundTrip_ContinuesConversation(bool streaming)
    {
        Util.ConfigureLogging();
        string? root = Environment.GetEnvironmentVariable("LLAMA_VISION_FIXTURE_PATH") ?? Environment.GetEnvironmentVariable("LLAMA_MODELS_PATH");
        Assert.IsFalse(string.IsNullOrWhiteSpace(root), "Set LLAMA_MODELS_PATH or LLAMA_VISION_FIXTURE_PATH to the pinned vision fixtures.");
        string model = Directory.EnumerateFiles(root!, "Qwen3.5-4B-Q4_K_M.gguf", SearchOption.AllDirectories).Single();
        await AcceptanceScenario.RunAsync(Path.GetDirectoryName(model)!, Path.Combine(AppContext.BaseDirectory, "Fixtures"), streaming);
    }
}
