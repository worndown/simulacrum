using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.DeepSeek;

namespace Simulacrum.AI.Core.Tests.Providers.DeepSeek;

[TestClass]
[TestCategory("Unit")]
public sealed class DeepSeekModelCacheTests
{
    private const string EmptyResponse = """{"data":[]}""";

    [TestMethod]
    public void RawResponse_RetainsMetadataAndUnknownFieldsAndRestoresOffline()
    {
        string raw = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DeepSeek", "models_response.json"))
            .Replace("\"object\":\"list\"", "\"object\":\"list\",\"future\":{\"value\":42}", StringComparison.Ordinal);
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(raw);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        ModelCatalogCache cache = DeepSeekProvider.CreateModelCache("test-key", directory.Path);
        using JsonDocument envelope = JsonDocument.Parse(File.ReadAllText(cache.FilePath!));
        JsonElement responses = envelope.RootElement.GetProperty("payload").GetProperty("responses");
        Assert.AreEqual(1, responses.GetArrayLength());
        Assert.AreEqual(raw, responses[0].GetString());
        using JsonDocument response = JsonDocument.Parse(responses[0].GetString()!);
        Assert.AreEqual(42, response.RootElement.GetProperty("future").GetProperty("value").GetInt32());
        JsonElement flash = response.RootElement.GetProperty("data")[0];
        Assert.AreEqual("high", flash.GetProperty("effort").GetProperty("default_level").GetString());
        Assert.AreEqual("addition-only", flash.GetProperty("api_capabilities").GetProperty("anthropic_messages").GetProperty("tool_update").GetString());
        Assert.DoesNotContain("test-key", File.ReadAllText(cache.FilePath!));
        Assert.DoesNotContain("test-key", Path.GetFileName(cache.FilePath!));

        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(cache.FilePath!, marker);
        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using DeepSeekProvider restored = new("test-key", directory.Path, offlineHttp);
        Assert.IsEmpty(offline.Requests);
        Assert.AreEqual(marker, File.GetLastWriteTimeUtc(cache.FilePath!));
        CollectionAssert.AreEqual(provider.SupportedModels.ToArray(), restored.SupportedModels.ToArray());
        Assert.AreEqual(Modalities.Text | Modalities.Image, restored.SupportedModels[0].InputModality);
        Assert.AreEqual(1048576, restored.SupportedModels[0].ContextLength);
        Assert.AreEqual(393216, restored.SupportedModels[0].MaxTokens);
        Assert.IsTrue(restored.SupportedModels.All(model => model.Reasoning.MaxReasoning));
    }

    [TestMethod]
    public void ValidEmptyCache_LoadsWithoutRequests()
    {
        using ModelCacheTestDirectory directory = new();
        directory.SeedResponses(DeepSeekProvider.CreateModelCache("test-key", directory.Path), EmptyResponse);
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson();
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        Assert.IsEmpty(handler.Requests);
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    [DataRow("legacy")]
    [DataRow("malformed-envelope")]
    [DataRow("missing-responses")]
    [DataRow("null-responses")]
    [DataRow("no-responses")]
    [DataRow("multiple-responses")]
    [DataRow("null-page")]
    [DataRow("blank-page")]
    [DataRow("malformed-page")]
    [DataRow("json-null-page")]
    [DataRow("missing-data")]
    [DataRow("missing-limits")]
    [DataRow("overflow")]
    public void UnusableCache_TriggersRefreshAndReplacement(string kind)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = DeepSeekProvider.CreateModelCache("test-key", directory.Path);
        switch (kind)
        {
            case "legacy":
                ModelCatalogCache legacy = ModelCatalogCache.Registry(Provider.DeepSeek, new Uri("https://api.deepseek.com/"),
                    "test-key", () => ModelRegistry.DeepSeek.AllModels, directory.Path);
                Assert.AreEqual(cache.FilePath, legacy.FilePath);
                legacy.Store(ModelCatalogCache.RegistryCatalog(ModelRegistry.DeepSeek.AllModels).Payload);
                break;
            case "malformed-envelope":
                File.WriteAllText(cache.FilePath!, "{");
                break;
            case "missing-responses":
                cache.Store(JsonSerializer.SerializeToElement(new { future = true }));
                break;
            case "null-responses":
                cache.Store(JsonSerializer.SerializeToElement(new { responses = (string[]?)null }));
                break;
            case "no-responses":
                directory.SeedResponses(cache);
                break;
            case "multiple-responses":
                directory.SeedResponses(cache, EmptyResponse, EmptyResponse);
                break;
            case "null-page":
                cache.Store(JsonSerializer.SerializeToElement(new { responses = new string?[] { null } }));
                break;
            case "blank-page":
                directory.SeedResponses(cache, " ");
                break;
            case "malformed-page":
                directory.SeedResponses(cache, "{");
                break;
            case "json-null-page":
                directory.SeedResponses(cache, "null");
                break;
            case "missing-data":
                directory.SeedResponses(cache, "{}");
                break;
            case "missing-limits":
                directory.SeedResponses(cache, """{"data":[{"id":"invalid"}]}""");
                break;
            case "overflow":
                directory.SeedResponses(cache, """{"data":[{"id":"invalid","context_window":2147483648,"max_output_tokens":4096}]}""");
                break;
            default:
                Assert.Fail("Unknown cache scenario.");
                break;
        }

        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        Assert.HasCount(1, handler.Requests);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsTrue(cache.TryLoad(out IReadOnlyList<IModelInfo> restored));
        Assert.IsEmpty(restored);
    }

    [TestMethod]
    public void Credentials_UseSeparateCacheFiles()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache first = DeepSeekProvider.CreateModelCache("first-key", directory.Path);
        ModelCatalogCache second = DeepSeekProvider.CreateModelCache("second-key", directory.Path);
        directory.SeedResponses(first, EmptyResponse);
        Assert.AreNotEqual(first.FilePath, second.FilePath);
        Assert.IsFalse(second.TryLoad(out _));
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("second-key", directory.Path, http);
        Assert.AreEqual("Bearer second-key", handler.Requests.Single().Authorization);
        Assert.HasCount(2, Directory.GetFiles(directory.Path, "*.models.json"));
        foreach (string file in Directory.GetFiles(directory.Path, "*.models.json"))
        {
            Assert.DoesNotContain("first-key", File.ReadAllText(file));
            Assert.DoesNotContain("second-key", File.ReadAllText(file));
        }
    }

    [TestMethod]
    public void UnavailableCacheStorage_DoesNotPreventPublication()
    {
        using ModelCacheTestDirectory directory = new();
        string blocked = Path.Combine(directory.Path, "not-a-directory");
        File.WriteAllText(blocked, "unchanged");
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[{"id":"model","context_window":8192,"max_output_tokens":4096}]}""");
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", blocked, http);
        Assert.AreEqual("model", provider.SupportedModels.Single().Id);
        Assert.AreEqual("unchanged", File.ReadAllText(blocked));
        Assert.HasCount(1, handler.Requests);
    }
}