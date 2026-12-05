using Simulacrum.AI.Core.Tests.Providers.Anthropic;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.Anthropic;
using Simulacrum.AI.Providers.Azure;
using Simulacrum.AI.Providers.DeepSeek;
using Simulacrum.AI.Providers.Google;
using Simulacrum.AI.Providers.OpenAI;
using Simulacrum.AI.Providers.OpenRouter;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingProviderStubTests
{
    [TestMethod]
    [DataRow(Provider.OpenAI)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.Azure)]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.OpenRouter)]
    public async Task CloudFactories_FollowExceptionMatrixWithoutRequestsOrArgumentValidation(Provider type)
    {
        const string empty = """{"data":[],"models":[],"has_more":false}""";
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(empty, empty);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory directory = new();
        using IAIProvider provider = type switch
        {
            Provider.OpenAI => new OpenAIProvider("test-key", httpClient, directory.Path),
            Provider.Google => new GoogleProvider("test-key", directory.Path, GoogleTestSupport.Factory(handler)),
            Provider.Azure => new AzureProvider("test-key", new Uri("https://azure.invalid/"), directory.Path),
            Provider.Anthropic => new AnthropicProvider("test-key", directory.Path, AnthropicTestSupport.Client(handler)),
            Provider.DeepSeek => new DeepSeekProvider("test-key", directory.Path, httpClient),
            Provider.OpenRouter => new OpenRouterProvider("test-key", httpClient, directory.Path),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        int requests = handler.Requests.Count;
        Assert.HasCount(0, provider.SupportedEmbeddingModels);
        IEmbeddingModelInfo model = new EmbeddingModelInfo("Unrelated publisher", "uncatalogued-id", "Embedding", 1, 1);
        LLamaEmbeddingOptions invalidOptions = new()
        {
            ContextSize = 0, GpuLayerCount = -2, BatchSize = -1, MicroBatchSize = 0,
            Pooling = (LLamaEmbeddingPooling)int.MaxValue, Attention = (LLamaEmbeddingAttention)int.MaxValue
        };
        bool supported = type is Provider.OpenAI or Provider.Google;

        foreach (string? id in new[] { "uncatalogued-id", "", null })
        {
            AssertFactoryException(() => provider.GetEmbeddingGenerator(id!), supported);
        }

        AssertFactoryException(() => provider.GetEmbeddingGenerator(model), supported);
        AssertFactoryException(() => provider.GetEmbeddingGenerator((IEmbeddingModelInfo)null!), supported);
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model, new LLamaEmbeddingOptions()));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model, invalidOptions));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(null!, null!));
        Assert.AreEqual(requests, handler.Requests.Count);

        await provider.RefreshModelsAsync();
        Assert.HasCount(0, provider.SupportedEmbeddingModels);
        Assert.AreEqual(type == Provider.Azure ? 0 : requests + 1, handler.Requests.Count);
    }

    private static void AssertFactoryException(Action factory, bool supported)
    {
        if (supported)
        {
            Assert.ThrowsExactly<NotImplementedException>(factory);
        }
        else
        {
            Assert.ThrowsExactly<NotSupportedException>(factory);
        }
    }
}
