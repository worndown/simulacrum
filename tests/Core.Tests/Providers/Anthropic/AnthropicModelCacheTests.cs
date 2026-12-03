using System.Text.Json;
using System.Text.Json.Nodes;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Anthropic;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;

namespace Simulacrum.AI.Core.Tests.Providers.Anthropic;

[TestClass]
[TestCategory("Unit")]
public sealed class AnthropicModelCacheTests
{
    [TestMethod]
    public void Cache_RestoresSDKMetadataOfflineIncludingUnknownFields()
    {
        JsonObject first = Source("first");
        first["future_field"] = new JsonObject { ["value"] = 42 };
        first["capabilities"]!["future_capability"] = Support(true);
        JsonObject filtered = Source("filtered");
        filtered["lifecycle"] = "deprecated";
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(true, first, filtered), Page(Source("second")));
        using AnthropicProvider provider = new("test-key", directory.Path, Client(handler));
        string file = Directory.GetFiles(directory.Path).Single();
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement payload = document.RootElement.GetProperty("payload");
        Assert.AreEqual(JsonValueKind.Array, payload.ValueKind);
        Assert.AreEqual(3, payload.GetArrayLength());
        Assert.AreEqual(42, payload[0].GetProperty("future_field").GetProperty("value").GetInt32());
        Assert.IsTrue(payload[0].GetProperty("capabilities").GetProperty("future_capability").GetProperty("supported").GetBoolean());
        Assert.DoesNotContain("test-key", File.ReadAllText(file));
        DateTime timestamp = File.GetLastWriteTimeUtc(file);
        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using AnthropicProvider restored = new("test-key", directory.Path, Client(offline));
        CollectionAssert.AreEqual(new[] { "first", "second" }, restored.SupportedModels.Select(model => model.Id).ToArray());
        Assert.AreEqual(200000, restored.SupportedModels[0].ContextLength);
        Assert.AreEqual(65536, restored.SupportedModels[0].MaxTokens);
        Assert.AreEqual(provider.SupportedModels[0].InputModality, restored.SupportedModels[0].InputModality);
        CollectionAssert.AreEqual(provider.SupportedModels[0].Reasoning.SupportedEfforts,
            restored.SupportedModels[0].Reasoning.SupportedEfforts);
        Assert.IsEmpty(offline.Requests);
        Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(file));
    }

    [TestMethod]
    [DataRow("legacy")]
    [DataRow("malformed")]
    [DataRow("missing-lifecycle")]
    [DataRow("invalid-capability")]
    [DataRow("overflow")]
    [DataRow("null-entry")]
    public void UnusableCache_RefreshesInsteadOfFailingConstruction(string kind)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = AnthropicProvider.CreateModelCache("test-key", directory.Path, Endpoint);
        JsonObject source = Source();
        switch (kind)
        {
            case "legacy":
                cache.Store(ModelCatalogCache.RegistryCatalog(ModelRegistry.Anthropic.AllModels).Payload);
                break;
            case "malformed":
                File.WriteAllText(cache.FilePath!, "{");
                break;
            case "missing-lifecycle":
                source.Remove("lifecycle");
                Seed(cache, source);
                break;
            case "invalid-capability":
                source["capabilities"]!["image_input"] = null;
                Seed(cache, source);
                break;
            case "overflow":
                source["max_tokens"] = 4294967297L;
                Seed(cache, source);
                break;
            case "null-entry":
                cache.Store(JsonSerializer.SerializeToElement(new object?[] { null }));
                break;
        }

        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("refreshed")));
        using AnthropicProvider provider = new("test-key", directory.Path, Client(handler));
        Assert.AreEqual("refreshed", provider.SupportedModels.Single().Id);
        Assert.HasCount(1, handler.Requests);
        Assert.IsTrue(cache.TryLoad(out IReadOnlyList<IModelInfo> restored));
        Assert.AreEqual("refreshed", restored.Single().Id);
    }

    [TestMethod]
    public void Cache_IsolatesCredentialsAndNormalizesEffectiveEndpoint()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache original = AnthropicProvider.CreateModelCache("test-key", directory.Path, Endpoint.TrimEnd('/'));
        Seed(original, Source());
        Assert.AreEqual(original.FilePath, AnthropicProvider.CreateModelCache("test-key", directory.Path, Endpoint).FilePath);
        Assert.IsFalse(AnthropicProvider.CreateModelCache("other-key", directory.Path, Endpoint).TryLoad(out _));
        Assert.IsFalse(AnthropicProvider.CreateModelCache("test-key", directory.Path, Endpoint + "other/").TryLoad(out _));
        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using AnthropicProvider provider = new("test-key", directory.Path, Client(offline, Endpoint.TrimEnd('/')));
        Assert.AreEqual("new-model", provider.SupportedModels.Single().Id);
        Assert.IsEmpty(offline.Requests);
    }

    [TestMethod]
    public void UnavailableStorage_PublishesCatalogAndProviderDisposesClient()
    {
        using ModelCacheTestDirectory directory = new();
        string blocked = Path.Combine(directory.Path, "not-a-directory");
        File.WriteAllText(blocked, "unchanged");
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source()));
        using (AnthropicProvider provider = new("test-key", blocked, Client(handler)))
        {
            Assert.AreEqual("new-model", provider.SupportedModels.Single().Id);
            Assert.IsFalse(handler.Disposed);
            Assert.AreEqual("unchanged", File.ReadAllText(blocked));
            Assert.ThrowsExactly<ArgumentException>(() => provider.GetChatClient(ModelRegistry.OpenAI.Gpt54));
        }

        Assert.IsTrue(handler.Disposed);
    }
}