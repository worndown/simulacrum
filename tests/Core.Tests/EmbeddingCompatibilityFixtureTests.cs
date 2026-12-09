using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingCompatibilityFixtureTests
{
    private static readonly string FixtureDirectory =
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "EmbeddingCompatibility");

    private static Assembly LoadFixture()
    {
        // Load only the legacy implementation DLL. Its dependencies must resolve
        // to the current test host's abstractions, never a frozen copy of them.
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(
            Path.Combine(FixtureDirectory, "Simulacrum.AI.EmbeddingCompatibilityFixture.dll"));
    }

    [TestMethod]
    public void FrozenBinary_MatchesRecordedPreChangeArtifact()
    {
        using JsonDocument baseline = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(FixtureDirectory, "baseline.json")));
        string fixturePath = Path.Combine(FixtureDirectory, "Simulacrum.AI.EmbeddingCompatibilityFixture.dll");
        string actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fixturePath)));

        Assert.AreEqual(baseline.RootElement.GetProperty("fixtureSha256").GetString(), actualHash);
        Assembly assembly = LoadFixture();
        Type providerType = assembly.GetType("Simulacrum.AI.EmbeddingCompatibilityFixture.LegacyProvider", throwOnError: true)!;
        Type modelType = assembly.GetType("Simulacrum.AI.EmbeddingCompatibilityFixture.LegacyModelInfo", throwOnError: true)!;
        Assert.IsNull(providerType.GetProperty("SupportedEmbeddingModels"));
        Assert.IsFalse(providerType.GetMethods().Any(method => method.Name == "GetEmbeddingGenerator"));
        Assert.IsNull(providerType.GetProperty("SupportedRerankingModels"));
        Assert.IsFalse(providerType.GetMethods().Any(method => method.Name == "GetReranker"));
        Assert.IsNull(modelType.GetProperty("Operations"));
    }

    [TestMethod]
    public void FrozenImplementations_DispatchNewDefaultEmbeddingMembers()
    {
        Assembly assembly = LoadFixture();
        Type providerType = assembly.GetType("Simulacrum.AI.EmbeddingCompatibilityFixture.LegacyProvider", throwOnError: true)!;
        using IAIProvider provider = (IAIProvider)Activator.CreateInstance(providerType)!;
        IModelInfo legacyModel = provider.SupportedModels[0];
        IEmbeddingModelInfo embeddingModel = new EmbeddingModelInfo("Compatibility", "embedding", "Embedding", 8192, 1536);

        Assert.AreEqual(ModelOperations.Chat, legacyModel.Operations);
        Assert.HasCount(0, provider.SupportedEmbeddingModels);
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(embeddingModel));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(embeddingModel, new LLamaEmbeddingOptions()));
    }

    [TestMethod]
    public void FrozenImplementations_DispatchNewDefaultRerankingMembers()
    {
        Assembly assembly = LoadFixture();
        Type providerType = assembly.GetType("Simulacrum.AI.EmbeddingCompatibilityFixture.LegacyProvider", throwOnError: true)!;
        using IAIProvider provider = (IAIProvider)Activator.CreateInstance(providerType)!;
        IRerankingModelInfo rerankingModel = new RerankingModelInfoTests.ExternalRerankingModelInfo();

        Assert.AreEqual(ModelOperations.Chat, provider.SupportedModels[0].Operations);
        Assert.HasCount(0, provider.SupportedRerankingModels);
        // Bind the shipped public signatures on the frozen binary, not rebuilt legacy source.
        Func<IRerankingModelInfo, IReranker> factory = provider.GetReranker;
        Func<IRerankingModelInfo, LLamaRerankingOptions, IReranker> optionsFactory = provider.GetReranker;
        Assert.ThrowsExactly<NotSupportedException>(() => factory(rerankingModel));
        Assert.ThrowsExactly<NotSupportedException>(() => optionsFactory(rerankingModel, new LLamaRerankingOptions()));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(null!));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(null!, null!));
    }

    [TestMethod]
    public async Task FrozenImplementations_LoadWithCurrentAbstractionsAndDispatchLegacyMembers()
    {
        Assembly assembly = LoadFixture();
        Type providerType = assembly.GetType("Simulacrum.AI.EmbeddingCompatibilityFixture.LegacyProvider", throwOnError: true)!;
        using IAIProvider provider = (IAIProvider)Activator.CreateInstance(providerType)!;
        Assert.AreSame(typeof(IAIProvider), providerType.GetInterfaces().Single(type => type.Name == nameof(IAIProvider)));
        Assert.AreEqual(Provider.OpenAI, provider.Type);
        Assert.HasCount(1, provider.SupportedModels);

        IModelInfo model = provider.SupportedModels[0];
        Assert.AreSame(typeof(IModelInfo), model.GetType().GetInterfaces().Single(type => type.Name == nameof(IModelInfo)));
        Assert.AreEqual("Compatibility", model.Publisher);
        Assert.AreEqual("legacy-chat", model.Id);
        Assert.AreEqual("Legacy model", model.Name);
        Assert.AreEqual(4096, model.MaxTokens);
        Assert.AreEqual(8192, model.ContextLength);
        Assert.AreEqual(Features.None, model.Features);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        Assert.IsNull(model.Properties);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);
        Assert.IsTrue(model.Equals(provider.SupportedModels[0]));
        Assert.IsTrue(model.Equals(new ModelInfo("compatibility", "legacy-chat", "Current model", 1, 1,
            Features.None, Modalities.Text, Modalities.Text)));
        Assert.AreEqual(ModelInfoEqualityComparer.Instance.GetHashCode(model), model.GetHashCode());

        await provider.RefreshModelsAsync();
        Assert.AreEqual(1, providerType.GetProperty("RefreshCount")!.GetValue(provider));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model));
        // Existing default interface members also dispatch on the frozen provider.
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model, 1024));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model, 1024, 0));

        provider.Dispose();
        Assert.AreEqual(true, providerType.GetProperty("IsDisposed")!.GetValue(provider));
    }
}
