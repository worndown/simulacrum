using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Core.Tests.Providers.Google.GoogleTestSupport;
using Model = Google.GenAI.Types.Model;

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
            Source(ModelRegistry.Google.Gemini38Flash.Id), Source(), Source("model-preview"),
            EmbeddingSource() with { InputTokenLimit = 1024, SupportedActions = ["generateContent", "embedContent"] },
            EmbeddingSource() with { Name = "gemini-embedding-001", DisplayName = null },
            EmbeddingSource("unknown-embedding"), EmbeddingSource() with { InputTokenLimit = 0 }));
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        string file = Directory.GetFiles(directory.Path).Single();
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement payload = document.RootElement.GetProperty("payload");
        Assert.AreEqual(1, document.RootElement.GetProperty("version").GetInt32());
        Assert.AreEqual(JsonValueKind.Array, payload.ValueKind);
        Assert.AreEqual(7, payload.GetArrayLength());
        Assert.AreEqual("models/model-preview", payload[2].GetProperty("name").GetString());
        Assert.AreEqual("generateContent", payload[0].GetProperty("supportedActions")[0].GetString());
        Assert.AreEqual("embedContent", payload[3].GetProperty("supportedActions")[1].GetString());
        Assert.AreEqual("models/unknown-embedding", payload[5].GetProperty("name").GetString());
        Assert.DoesNotContain("test-key", File.ReadAllText(file));
        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, marker);
        using GoogleProvider restored = new("test-key", directory.Path, OfflineFactory);
        CollectionAssert.AreEqual(provider.SupportedModels.Select(model => model.Id).ToArray(),
            restored.SupportedModels.Select(model => model.Id).ToArray());
        IModelInfo[] originalModels = [.. provider.SupportedModels, .. provider.SupportedEmbeddingModels];
        IModelInfo[] restoredModels = [.. restored.SupportedModels, .. restored.SupportedEmbeddingModels];
        Assert.HasCount(originalModels.Length, restoredModels);
        for (int i = 0; i < originalModels.Length; i++)
        {
            IModelInfo original = originalModels[i];
            IModelInfo model = restoredModels[i];
            Assert.AreEqual(original.Publisher, model.Publisher);
            Assert.AreEqual(original.Id, model.Id);
            Assert.AreEqual(original.Operations, model.Operations);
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

        Assert.HasCount(2, restored.SupportedEmbeddingModels);
        for (int i = 0; i < provider.SupportedEmbeddingModels.Count; i++)
        {
            IEmbeddingModelInfo original = provider.SupportedEmbeddingModels[i];
            IEmbeddingModelInfo model = restored.SupportedEmbeddingModels[i];
            Assert.AreEqual(original.DefaultDimensions, model.DefaultDimensions);
            Assert.AreEqual(original.SupportsDimensionReduction, model.SupportsDimensionReduction);
        }

        Assert.AreEqual(1024, restored.SupportedEmbeddingModels[0].ContextLength);
        Assert.AreEqual(2048, restored.SupportedEmbeddingModels[1].ContextLength);
        Assert.AreEqual("gemini-embedding-001", restored.SupportedEmbeddingModels[1].Name);
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(marker, File.GetLastWriteTimeUtc(file));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(1024)]
    public void Version1Cache_ExposesRegisteredEmbeddingsWithoutAnSdkClientOrRewrite(int? inputTokenLimit)
    {
        using ModelCacheTestDirectory directory = new();
        string path = GoogleProvider.CreateModelCache("test-key", directory.Path).FilePath!;
        Model[] models = [EmbeddingSource() with { InputTokenLimit = inputTokenLimit }];
        string cached = JsonSerializer.Serialize(new
        {
            version = 1, provider = Provider.Google, payload = models
        }, ModelCatalogCache.JsonOptions);
        File.WriteAllText(path, cached);
        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, marker);
        using GoogleProvider provider = new("test-key", directory.Path, OfflineFactory);

        Assert.IsEmpty(provider.SupportedModels);
        IEmbeddingModelInfo embedding = provider.SupportedEmbeddingModels.Single();
        Assert.AreEqual("gemini-embedding-001", embedding.Id);
        Assert.AreEqual(3072, embedding.DefaultDimensions);
        Assert.IsTrue(embedding.SupportsDimensionReduction);
        Assert.AreEqual(inputTokenLimit ?? 2048, embedding.ContextLength);
        Assert.AreEqual(cached, File.ReadAllText(path));
        Assert.AreEqual(marker, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    public void Cache_IsolatesCredentials()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache original = GoogleProvider.CreateModelCache("first-key", directory.Path);
        Seed(original, Source(), EmbeddingSource());
        ModelCatalogCache other = GoogleProvider.CreateModelCache("second-key", directory.Path);
        Assert.AreNotEqual(original.FilePath, other.FilePath);
        Assert.IsFalse(other.TryLoad(out _));
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("second-account")));
        using GoogleProvider provider = new("second-key", directory.Path, Factory(handler, apiKey: "second-key"));
        Assert.AreEqual("second-account", provider.SupportedModels.Single().Id);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        Assert.HasCount(1, handler.Requests);
        Assert.IsTrue(original.TryLoad(out IReadOnlyList<IModelInfo> restored));
        CollectionAssert.AreEqual(new[] { "unknown", "gemini-embedding-001" }, restored.Select(model => model.Id).ToArray());
        Assert.IsInstanceOfType<IEmbeddingModelInfo>(restored[1]);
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
