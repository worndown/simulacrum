using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Core.Tests.Providers.Google.GoogleTestSupport;

namespace Simulacrum.AI.Core.Tests.Providers.Google;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleModelCacheTests
{
    [TestMethod]
    public void Cache_RestoresSdkMetadataOfflineIncludingFilteredModels()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(
            Source(ModelRegistry.Google.Gemini38Flash.Id), Source(), Source("model-preview")));
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        string file = Directory.GetFiles(directory.Path).Single();
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement payload = document.RootElement.GetProperty("payload");
        Assert.AreEqual(JsonValueKind.Array, payload.ValueKind);
        Assert.AreEqual(3, payload.GetArrayLength());
        Assert.AreEqual("models/model-preview", payload[2].GetProperty("name").GetString());
        Assert.AreEqual("generateContent", payload[0].GetProperty("supportedActions")[0].GetString());
        Assert.DoesNotContain("test-key", File.ReadAllText(file));
        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, marker);
        using GoogleProvider restored = new("test-key", directory.Path, OfflineFactory);
        CollectionAssert.AreEqual(provider.SupportedModels.Select(model => model.Id).ToArray(),
            restored.SupportedModels.Select(model => model.Id).ToArray());
        for (int i = 0; i < provider.SupportedModels.Count; i++)
        {
            IModelInfo original = provider.SupportedModels[i];
            IModelInfo model = restored.SupportedModels[i];
            Assert.AreEqual(original.Name, model.Name);
            Assert.AreEqual(original.ContextLength, model.ContextLength);
            Assert.AreEqual(original.MaxTokens, model.MaxTokens);
            Assert.AreEqual(original.Features, model.Features);
            Assert.AreEqual(original.InputModality, model.InputModality);
            Assert.AreEqual(original.OutputModality, model.OutputModality);
            Assert.AreEqual(original.Reasoning.IsSupported, model.Reasoning.IsSupported);
            if (original.Reasoning.SupportedEfforts is null)
            {
                Assert.IsNull(model.Reasoning.SupportedEfforts);
            }
            else
            {
                CollectionAssert.AreEqual(original.Reasoning.SupportedEfforts, model.Reasoning.SupportedEfforts);
            }
        }

        Assert.AreEqual(marker, File.GetLastWriteTimeUtc(file));
    }

    [TestMethod]
    public void Cache_IsolatesCredentials()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache original = GoogleProvider.CreateModelCache("first-key", directory.Path);
        Seed(original, Source());
        ModelCatalogCache other = GoogleProvider.CreateModelCache("second-key", directory.Path);
        Assert.AreNotEqual(original.FilePath, other.FilePath);
        Assert.IsFalse(other.TryLoad(out _));
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("second-account")));
        using GoogleProvider provider = new("second-key", directory.Path, Factory(handler, apiKey: "second-key"));
        Assert.AreEqual("second-account", provider.SupportedModels.Single().Id);
        Assert.HasCount(1, handler.Requests);
        Assert.IsTrue(original.TryLoad(out IReadOnlyList<IModelInfo> restored));
        Assert.AreEqual("unknown", restored.Single().Id);
    }

    [TestMethod]
    [DataRow("legacy")]
    [DataRow("malformed")]
    [DataRow("object")]
    [DataRow("invalid-type")]
    public void UnusableCache_IsReplacedByEnumeration(string kind)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = GoogleProvider.CreateModelCache("test-key", directory.Path);
        switch (kind)
        {
            case "legacy":
                cache.Store(ModelCatalogCache.RegistryCatalog(ModelRegistry.Google.AllModels).Payload);
                break;
            case "malformed":
                File.WriteAllText(cache.FilePath!, "{");
                break;
            case "object":
                cache.Store(JsonSerializer.SerializeToElement(new { models = new[] { Source() } }, ModelCatalogCache.JsonOptions));
                break;
            case "invalid-type":
                cache.Store(JsonSerializer.SerializeToElement(new[] { new { inputTokenLimit = "invalid" } }));
                break;
        }

        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("refreshed")));
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual("refreshed", provider.SupportedModels.Single().Id);
        Assert.IsTrue(cache.TryLoad(out IReadOnlyList<IModelInfo> restored));
        Assert.AreEqual("refreshed", restored.Single().Id);
    }
}