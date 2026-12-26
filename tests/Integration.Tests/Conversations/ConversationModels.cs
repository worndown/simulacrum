using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Integration.Tests.Conversations;

public static class ConversationModels
{
    public static IEnumerable<object[]> Cloud =>
    [
        [Provider.Azure, "gpt-5.4-mini"],
        [Provider.OpenAI, "gpt-6.1-terra"],
        [Provider.Anthropic, "claude-haiku-5-5"],
        [Provider.Google, "gemini-3.8-flash"],
        [Provider.DeepSeek, "deepseek-flash"],
        [Provider.OpenRouter, "qwen/qwen3.8-27b"]
    ];

    public static IEnumerable<object[]> Native =>
    [
        [Provider.LLama, "Llama-3.2-3B-Instruct-bf16"],
        [Provider.LLama, "Qwen3.5-4B-Q4_K_M"]
    ];

    public static IEnumerable<object[]> CloudAutomatic => WithFlags(Cloud, 1);
    public static IEnumerable<object[]> NativeAutomatic => WithFlags(Native, 1);
    public static IEnumerable<object[]> CloudCancellation => WithFlags([[Provider.OpenAI, "gpt-6.1-terra"]], 2);
    public static IEnumerable<object[]> NativeCancellation => WithFlags(Native, 2);
    public static IEnumerable<object[]> CloudStreams => WithFlags([[Provider.OpenAI, "gpt-6.1-terra"]], 1);
    public static IEnumerable<object[]> NativeStreams => WithFlags(Native, 1);

    internal static async Task<IChatClient> CreateAsync(Provider provider, string modelId)
    {
        string guidance = provider == Provider.LLama
            ? "Set LLAMA_MODELS_PATH to the directory containing the pinned GGUF files; see tests/Integration.Tests/README.md."
            : "Configure the provider credentials in the repository .env (or SIMULACRUM_TEST_ENV_FILE), and enable the selected model; see tests/Integration.Tests/README.md.";
        try
        {
            using IModelProvider catalog = ModelProviderFactory.Default.CreateProvider(provider);
            IReadOnlyList<IModelInfo> catalogModels = await catalog.GetModelsAsync();
            IModelInfo? descriptor = catalogModels.Where(model => (model.Operations & ModelOperations.Chat) != 0).SingleOrDefault(m => string.Equals(m.Id, modelId,
                provider == Provider.LLama ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            Assert.IsNotNull(descriptor, $"Missing {provider}/{modelId}. {guidance}");
            if (provider != Provider.LLama)
            {
                return catalog.GetChatClient(descriptor);
            }

            string profile = modelId == "Llama-3.2-3B-Instruct-bf16" ? "llama3-json" : "qwen-xml";
            string path = (string)descriptor.Properties!["path"];
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "tool-profiles", "models.json")));
            JsonElement fixture = manifest.RootElement.EnumerateArray().Single(f => f.GetProperty("profile").GetString() == profile);
            Assert.AreEqual(fixture.GetProperty("bytes").GetInt64(), new FileInfo(path).Length, guidance);
            using (FileStream stream = File.OpenRead(path))
            {
                Assert.AreEqual(fixture.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(stream)), $"Pinned fixture SHA-256 mismatch. {guidance}");
            }

            using IModelProvider native = ModelProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions
            {
                ModelsDirectoryPath = Path.GetDirectoryName(path),
                ModelOverrides = new Dictionary<string, LLamaModelOptions> { [path] = new() { ToolProfile = profile, EnableVision = false } }
            });
            IReadOnlyList<IModelInfo> nativeModels = await native.GetModelsAsync();
            IModelInfo selected = nativeModels.Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Properties?.GetValueOrDefault("path") is string modelPath
                                                                     && Path.GetFullPath(modelPath).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            IChatClient client = native.GetChatClient(selected, 8192, -1);
            try
            {
                LLamaCapabilityReport? report = client.GetService(typeof(LLamaCapabilityReport)) as LLamaCapabilityReport;
                Assert.IsNotNull(report, guidance);
                Assert.IsTrue(report.Functions.IsSupported, guidance);
                Assert.AreEqual(LLamaVerificationStatus.Verified, report.Functions.Verification, guidance);
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        catch (Exception error)
        {
            throw new AssertFailedException($"Cannot set up {provider}/{modelId}: {error.Message} {guidance}", error);
        }
    }

    private static IEnumerable<object[]> WithFlags(IEnumerable<object[]> models, int count)
        => models.SelectMany(model => Enumerable.Range(0, 1 << count)
            .Select(flags => model.Concat(Enumerable.Range(0, count).Select(bit => (object)((flags & (1 << bit)) != 0))).ToArray()));
}