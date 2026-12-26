using Microsoft.Extensions.AI;
using Simulacrum.AI.EmbeddingCompatibilityFixture;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelProviderSourceContractTests
{
    [TestMethod]
    public async Task MinimalSourceModel_PreservesMetadataAndDefaultsToChat()
    {
        using IModelProvider provider = new LegacyModelProvider();
        Assert.AreEqual(Provider.OpenAI, provider.Type);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());

        IModelInfo model = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray()[0];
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
        Assert.AreEqual(ModelOperations.Chat, model.Operations);
        Assert.IsTrue(model.Equals((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray()[0]));
        Assert.IsTrue(model.Equals(new ModelInfo("compatibility", "legacy-chat", "Current model", 1, 1,
            Features.None, Modalities.Text, Modalities.Text)));
        Assert.AreEqual(ModelInfoEqualityComparer.Instance.GetHashCode(model), model.GetHashCode());
    }

    [TestMethod]
    public async Task MinimalSourceProvider_DispatchesRefreshCancellationAndDisposal()
    {
        using LegacyModelProvider implementation = new();
        IModelProvider provider = implementation;
        await provider.GetModelsAsync(refresh: true);
        Assert.AreEqual(1, implementation.RefreshCount);

        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token));
        Assert.AreEqual(1, implementation.RefreshCount);

        provider.Dispose();
        Assert.IsTrue(implementation.IsDisposed);
    }

    [TestMethod]
    public async Task MinimalSourceProvider_DispatchesDefaultChatOverloads()
    {
        using IModelProvider provider = new LegacyModelProvider();
        IModelInfo model = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray()[0];
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model, 1024));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model, 1024, 0));
    }

    [TestMethod]
    public async Task MinimalSourceProvider_DispatchesDefaultEmbeddingMembers()
    {
        using IModelProvider provider = new LegacyModelProvider();
        IEmbeddingModelInfo model = new EmbeddingModelInfo("Compatibility", "embedding", "Embedding", 8192, 1536);

        Assert.HasCount(0, (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray());
        Func<IEmbeddingModelInfo, IEmbeddingGenerator<string, Embedding<float>>> factory = provider.GetEmbeddingGenerator;
        Func<IEmbeddingModelInfo, LLamaEmbeddingOptions, IEmbeddingGenerator<string, Embedding<float>>> optionsFactory =
            provider.GetEmbeddingGenerator;
        Assert.ThrowsExactly<NotSupportedException>(() => factory(model));
        Assert.ThrowsExactly<NotSupportedException>(() => optionsFactory(model, new LLamaEmbeddingOptions()));
    }

    [TestMethod]
    public async Task MinimalSourceProvider_DispatchesDefaultRerankingMembers()
    {
        using IModelProvider provider = new LegacyModelProvider();
        IRerankingModelInfo model = new RerankingModelInfoTests.ExternalRerankingModelInfo();

        Assert.HasCount(0, (await provider.GetModelsAsync()).OfType<IRerankingModelInfo>().ToArray());
        Func<IRerankingModelInfo, IReranker> factory = provider.GetReranker;
        Func<IRerankingModelInfo, LLamaRerankingOptions, IReranker> optionsFactory = provider.GetReranker;
        Assert.ThrowsExactly<NotSupportedException>(() => factory(model));
        Assert.ThrowsExactly<NotSupportedException>(() => optionsFactory(model, new LLamaRerankingOptions()));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(null!));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(null!, null!));
    }
}
