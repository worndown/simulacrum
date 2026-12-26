using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Embeddings;
using Simulacrum.AI.Clients.OpenAI.Embeddings;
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
public sealed class EmbeddingProviderFactoryTests
{
    private const string EmptyCatalog = """{"data":[],"models":[],"has_more":false}""";

    [TestMethod]
    [DataRow(Provider.OpenAI, false)]
    [DataRow(Provider.OpenAI, true)]
    [DataRow(Provider.Google, false)]
    [DataRow(Provider.Google, true)]
    [DataRow(Provider.Azure, true)]
    public async Task SupportedFactories_ReturnAdaptersAndSuppliedMetadataWithoutDiscovery(Provider type, bool emptyCatalog)
    {
        string catalog = emptyCatalog ? EmptyCatalog : type == Provider.Google
            ? GoogleTestSupport.Page(GoogleTestSupport.EmbeddingSource())
            : """{"data":[{"id":"text-embedding-3-small"}]}""";
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(catalog, EmptyCatalog);
        using HttpClient httpClient = new(handler);
        using IModelProvider provider = CreateProvider(type, handler, httpClient);
        if (!emptyCatalog)
        {
            await provider.GetModelsAsync(refresh: true);
        }

        int requests = handler.Requests.Count;
        IReadOnlyList<IEmbeddingModelInfo> registered = type == Provider.Google
            ? ModelRegistry.Google.AllEmbeddingModels
            : ModelRegistry.OpenAI.AllEmbeddingModels;
        IEmbeddingModelInfo uncatalogued = new EmbeddingModelInfo(
            registered[0].Publisher, "uncatalogued-id", "Embedding", 8192, 1536);
        IReadOnlyList<IEmbeddingModelInfo> previousCatalog = emptyCatalog ? [] : (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray();

        foreach (IEmbeddingModelInfo model in registered.Append(uncatalogued))
        {
            using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model);
            if (type == Provider.Google)
            {
                Assert.IsInstanceOfType<GoogleEmbeddingGenerator>(generator);
            }
            else
            {
                Assert.IsInstanceOfType<OpenAIEmbeddingGenerator>(generator);
            }

            Assert.AreSame(model, generator.GetService(typeof(IEmbeddingModelInfo)));
            Assert.AreEqual(requests, handler.Requests.Count);
        }

        await provider.GetModelsAsync(refresh: true);
        Assert.HasCount(0, (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray());
        Assert.AreEqual(type == Provider.Azure ? 0 : requests + 1, handler.Requests.Count);
        Assert.HasCount(emptyCatalog ? 0 : 1, previousCatalog);

        int refreshedRequests = handler.Requests.Count;
        foreach (IEmbeddingModelInfo model in previousCatalog.Concat(registered).Append(uncatalogued))
        {
            using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model);
            Assert.AreSame(model, generator.GetService(typeof(IEmbeddingModelInfo)));
            Assert.AreEqual(refreshedRequests, handler.Requests.Count);
        }
    }

    [TestMethod]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.OpenRouter)]
    public async Task UnsupportedFactories_ThrowWithoutRequestsOrMetadataValidation(Provider type)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyCatalog, EmptyCatalog);
        using HttpClient httpClient = new(handler);
        using IModelProvider provider = CreateProvider(type, handler, httpClient);
        int requests = handler.Requests.Count;
        IEmbeddingModelInfo model = new EmbeddingModelInfo("Unrelated publisher", "uncatalogued-id", "Embedding", 1, 1);

        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator((IEmbeddingModelInfo)null!));
        Assert.AreEqual(requests, handler.Requests.Count);

        await provider.GetModelsAsync(refresh: true);
        Assert.HasCount(0, (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray());
        Assert.AreEqual(requests + 1, handler.Requests.Count);
    }

    [TestMethod]
    [DataRow(Provider.OpenAI)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.Azure)]
    public void SupportedFactories_RejectNullMetadataWithoutDiscovery(Provider type)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyCatalog);
        using HttpClient httpClient = new(handler);
        using IModelProvider provider = CreateProvider(type, handler, httpClient);
        int requests = handler.Requests.Count;

        ArgumentNullException error = Assert.ThrowsExactly<ArgumentNullException>(
            () => provider.GetEmbeddingGenerator((IEmbeddingModelInfo)null!));

        Assert.AreEqual("modelInfo", error.ParamName);
        Assert.AreEqual(requests, handler.Requests.Count);
    }

    [TestMethod]
    public void GoogleFactory_RejectsPublisherMismatchWithoutDiscovery()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyCatalog);
        using HttpClient httpClient = new(handler);
        using IModelProvider provider = CreateProvider(Provider.Google, handler, httpClient);
        int requests = handler.Requests.Count;

        ArgumentException error = Assert.ThrowsExactly<ArgumentException>(
            () => provider.GetEmbeddingGenerator(ModelRegistry.OpenAI.TextEmbedding3Small));

        Assert.AreEqual("modelInfo", error.ParamName);
        StringAssert.Contains(error.Message, "publisher mismatch");
        Assert.AreEqual(requests, handler.Requests.Count);
    }

    [TestMethod]
    [DataRow(Provider.OpenAI)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.Azure)]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.OpenRouter)]
    public void CloudFactories_RejectLocalOptionsWithoutRequestsOrArgumentValidation(Provider type)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyCatalog);
        using HttpClient httpClient = new(handler);
        using IModelProvider provider = CreateProvider(type, handler, httpClient);
        int requests = handler.Requests.Count;
        IEmbeddingModelInfo model = type == Provider.Google
            ? ModelRegistry.Google.GeminiEmbedding001
            : ModelRegistry.OpenAI.TextEmbedding3Small;
        LLamaEmbeddingOptions invalidOptions = new()
        {
            ContextSize = 0, GpuLayerCount = -2, BatchSize = -1, MicroBatchSize = 0
        };

        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model, new LLamaEmbeddingOptions()));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model, invalidOptions));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model, null!));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(null!, new LLamaEmbeddingOptions()));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(null!, invalidOptions));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(null!, null!));
        Assert.AreEqual(requests, handler.Requests.Count);
    }

    [TestMethod]
    [DataRow(Provider.OpenAI)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.Azure)]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.OpenRouter)]
    public async Task ConstructionDoesNotDiscoverAndGetModelsCachesUntilRefresh(Provider type)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyCatalog, EmptyCatalog);
        using HttpClient httpClient = new(handler);
        using IModelProvider provider = CreateProvider(type, handler, httpClient);
        Assert.IsEmpty(handler.Requests);
        IReadOnlyList<IModelInfo> first = await provider.GetModelsAsync();
        Assert.AreSame(first, await provider.GetModelsAsync());
        Assert.HasCount(type == Provider.Azure ? 0 : 1, handler.Requests);
        IReadOnlyList<IModelInfo> refreshed = await provider.GetModelsAsync(refresh: true);
        Assert.AreNotSame(first, refreshed);
        Assert.AreSame(refreshed, await provider.GetModelsAsync());
        Assert.HasCount(type == Provider.Azure ? 0 : 2, handler.Requests);
    }

    private static IModelProvider CreateProvider(Provider type, ScriptedHttpHandler handler, HttpClient httpClient)
        => type switch
        {
            Provider.OpenAI => new OpenAIModelProvider("test-key", httpClient),
            Provider.Google => new GoogleModelProvider("test-key", GoogleTestSupport.Factory(handler)),
            Provider.Azure => new AzureModelProvider("test-key", new Uri("https://azure.invalid/")),
            Provider.Anthropic => new AnthropicModelProvider("test-key", AnthropicTestSupport.Client(handler)),
            Provider.DeepSeek => new DeepSeekModelProvider("test-key", httpClient),
            Provider.OpenRouter => new OpenRouterModelProvider("test-key", httpClient),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
}
