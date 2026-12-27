using Microsoft.Extensions.AI;
using Simulacrum.AI.EmbeddingCompatibilityFixture;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelProviderSourceContractTests
{
    [TestMethod]
    public async Task MinimalSourceModel_PreservesSharedRecordMetadata()
    {
        using IModelProvider provider = new LegacyModelProvider();
        Assert.AreEqual(Provider.OpenAI, provider.Type);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());

        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0];
        Assert.AreEqual("Compatibility", model.Publisher);
        Assert.AreEqual("legacy-chat", model.Id);
        Assert.AreEqual("Legacy model", model.Name);
        Assert.AreEqual(4096, model.MaxOutputTokens);
        Assert.AreEqual(8192, model.ContextLength);
        Assert.IsTrue(model.Capabilities.Functions == false);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        Assert.IsNull(model.Properties);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);
        Assert.IsTrue(model.Supports(ModelOperations.Chat) == true);
        Assert.IsTrue(model.Equals((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0]));
        ModelInfo annotated = model with { Publisher = "compatibility", Name = "Current model" };
        Assert.AreNotEqual(model, annotated);
        Assert.IsTrue(ModelInfoEqualityComparer.Instance.Equals(model, annotated));
        Assert.AreEqual(ModelInfoEqualityComparer.Instance.GetHashCode(model), ModelInfoEqualityComparer.Instance.GetHashCode(annotated));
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
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0];
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model.Id));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model, 1024));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(model, 1024, 0));
    }

    [TestMethod]
    public async Task MinimalSourceProvider_DispatchesDefaultEmbeddingMembers()
    {
        using IModelProvider provider = new LegacyModelProvider();
        ModelInfo model = new ModelInfo("embedding")
        {
            Publisher = "Compatibility",
            Name = "Embedding",
            ContextLength = 8192,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1536, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };

        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Func<ModelInfo, IEmbeddingGenerator<string, Embedding<float>>> factory = provider.GetEmbeddingGenerator;
        Func<ModelInfo, LLamaEmbeddingOptions, IEmbeddingGenerator<string, Embedding<float>>> optionsFactory =
            provider.GetEmbeddingGenerator;
        Assert.ThrowsExactly<NotSupportedException>(() => factory(model));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model.Id));
        Assert.ThrowsExactly<NotSupportedException>(() => optionsFactory(model, new LLamaEmbeddingOptions()));
    }

    [TestMethod]
    public async Task MinimalSourceProvider_DispatchesDefaultRerankingMembers()
    {
        using IModelProvider provider = new LegacyModelProvider();
        ModelInfo model = RerankingModelInfoTests.Model;

        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        Func<ModelInfo, IReranker> factory = provider.GetReranker;
        Func<ModelInfo, LLamaRerankingOptions, IReranker> optionsFactory = provider.GetReranker;
        Assert.ThrowsExactly<NotSupportedException>(() => factory(model));
        Assert.ThrowsExactly<NotSupportedException>(() => optionsFactory(model, new LLamaRerankingOptions()));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker((ModelInfo)null!));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(model.Id));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(null!, null!));
    }
}
