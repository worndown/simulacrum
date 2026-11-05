using System.Text.Json;
using Simulacrum.AI.Providers;
using Simulacrum.AI.Tests.Utilities;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelCatalogCacheTests
{
    [TestMethod]
    public void Constructor_LoadsValidEmptyCacheWithoutRefresh()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = RegistryCache(directory.Path);
        cache.Store(ModelCatalogCache.RegistryCatalog([]).Payload);
        CachedProvider provider = new(cache);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsFalse(provider.Refreshed);
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"version\":99,\"provider\":0,\"payload\":[]}")]
    [DataRow("{\"version\":1,\"provider\":6,\"payload\":[]}")]
    [DataRow("{\"version\":1,\"provider\":0,\"payload\":null}")]
    [DataRow("{\"version\":1,\"payload\":[]}")]
    public void UnusableCache_TriggersInitialization(string json)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = RegistryCache(directory.Path);
        File.WriteAllText(cache.FilePath!, json);
        CachedProvider provider = new(cache);
        Assert.IsTrue(provider.Refreshed);
        Assert.IsTrue(cache.TryLoad(out _));
    }

    [TestMethod]
    public void RegistryChanges_InvalidateCache()
    {
        using ModelCacheTestDirectory directory = new();
        IReadOnlyList<IModelInfo> models = ModelRegistry.OpenAI.AllModels;
        ModelCatalogCache cache = ModelCatalogCache.Registry(
            Provider.OpenAI,
            new Uri("https://example.invalid/"),
            "key",
            () => models,
            directory.Path);
        cache.Store(ModelCatalogCache.RegistryCatalog(models).Payload);
        Assert.IsTrue(cache.TryLoad(out IReadOnlyList<IModelInfo> loaded));
        Assert.AreSame(models, loaded);
        models = [];
        Assert.IsFalse(cache.TryLoad(out _));
    }

    [TestMethod]
    public void UnavailableStorage_DoesNotPreventCatalogPublication()
    {
        using ModelCacheTestDirectory directory = new();
        string blocked = Path.Combine(directory.Path, "not-a-directory");
        File.WriteAllText(blocked, "unchanged");
        IModelInfo[] models = ModelRegistry.OpenAI.AllModels.Take(2).ToArray();
        CachedProvider provider = new(RegistryCache(blocked, models), models);
        Assert.IsTrue(provider.Refreshed);
        CollectionAssert.AreEqual(models, provider.SupportedModels.ToArray());
        Assert.AreEqual("unchanged", File.ReadAllText(blocked));
    }

    [TestMethod]
    public void FailedReplacement_PreservesFileAndRemovesTemporaryFile()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("This check requires Windows file-sharing semantics.");
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = RegistryCache(directory.Path);
        cache.Store(ModelCatalogCache.RegistryCatalog([]).Payload);
        string previous = File.ReadAllText(cache.FilePath!);
        using (FileStream locked = new(cache.FilePath!, FileMode.Open, FileAccess.Read, FileShare.Read))
            cache.Store(ModelCatalogCache.RegistryCatalog(ModelRegistry.OpenAI.AllModels).Payload);
        Assert.AreEqual(previous, File.ReadAllText(cache.FilePath!));
        Assert.IsEmpty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [TestMethod]
    public async Task ConcurrentWriters_LeaveOneCompleteCatalog()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = new(Provider.OpenAI, "shared", payload =>
            payload.GetInt32() % 2 == 0 ? [] : ModelRegistry.OpenAI.AllModels, directory.Path);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() => cache.Store(JsonSerializer.SerializeToElement(i)))));
        Assert.IsTrue(cache.TryLoad(out _));
        Assert.IsEmpty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [TestMethod]
    [DataRow(Provider.Azure)]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.Google)]
    public void RegistryProviders_CacheAndRestoreCurrentModels(Provider type)
    {
        using ModelCacheTestDirectory directory = new();
        using IAIProvider first = CreateRegistryProvider(type, directory.Path);
        Assert.IsNotEmpty(first.SupportedModels);
        string file = Directory.GetFiles(directory.Path, "*.models.json").Single();
        Assert.StartsWith(type.ToString().ToLowerInvariant() + "-", Path.GetFileName(file));
        Assert.DoesNotContain("test-key", File.ReadAllText(file));
        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, marker);
        using IAIProvider second = CreateRegistryProvider(type, directory.Path);
        Assert.AreEqual(marker, File.GetLastWriteTimeUtc(file));
        CollectionAssert.AreEqual(first.SupportedModels.ToArray(), second.SupportedModels.ToArray());
        Assert.AreSame(first.SupportedModels[0], second.SupportedModels[0]);
    }

    private static IAIProvider CreateRegistryProvider(Provider type, string directory) => type switch
    {
        Provider.Azure => new AzureProvider("test-key", new Uri("https://azure.invalid/"), directory),
        Provider.Anthropic => new AnthropicProvider("test-key", directory),
        Provider.DeepSeek => new DeepSeekProvider("test-key", directory),
        Provider.Google => new GoogleProvider("test-key", directory),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static ModelCatalogCache RegistryCache(string directory, IReadOnlyList<IModelInfo>? models = null)
        => ModelCatalogCache.Registry(Provider.OpenAI, new Uri("https://example.invalid/"), "key", () => models ?? [], directory);

    private sealed class CachedProvider : AIProvider
    {
        internal CachedProvider(ModelCatalogCache cache, IReadOnlyList<IModelInfo>? models = null) : base(Provider.OpenAI, cache)
        {
            this.InitializeModels(_ =>
            {
                this.Refreshed = true;
                this.RefreshModelCatalog(() => ModelCatalogCache.RegistryCatalog(models ?? []), CancellationToken.None);
                return Task.CompletedTask;
            });
        }

        internal bool Refreshed { get; private set; }
    }
}
