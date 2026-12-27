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
        IReadOnlyList<ModelInfo> registered = type == Provider.Google
            ? ModelRegistry.Google.AllEmbeddingModels
            : ModelRegistry.OpenAI.AllEmbeddingModels;
        ModelInfo uncatalogued = new ModelInfo("uncatalogued-id")
        {
            Publisher = registered[0].Publisher,
            Name = "Embedding",
            ContextLength = 8192,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1536, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };
        IReadOnlyList<ModelInfo> previousCatalog = emptyCatalog ? [] : (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();

        foreach (ModelInfo model in registered.Append(uncatalogued))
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

            Assert.AreSame(model, generator.GetService(typeof(ModelInfo)));
            Assert.AreEqual(requests, handler.Requests.Count);
        }

        await provider.GetModelsAsync(refresh: true);
        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.AreEqual(type == Provider.Azure ? 0 : requests + 1, handler.Requests.Count);
        Assert.HasCount(emptyCatalog ? 0 : 1, previousCatalog);

        int refreshedRequests = handler.Requests.Count;
        foreach (ModelInfo model in previousCatalog.Concat(registered).Append(uncatalogued))
        {
            using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model);
            Assert.AreSame(model, generator.GetService(typeof(ModelInfo)));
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
        ModelInfo model = new ModelInfo("uncatalogued-id")
        {
            Publisher = "Unrelated publisher",
            Name = "Embedding",
            ContextLength = 1,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };

        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(model));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator((ModelInfo)null!));
        Assert.AreEqual(requests, handler.Requests.Count);

        await provider.GetModelsAsync(refresh: true);
        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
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
            () => provider.GetEmbeddingGenerator((ModelInfo)null!));

        Assert.AreEqual("modelInfo", error.ParamName);
        Assert.AreEqual(requests, handler.Requests.Count);
    }

    [TestMethod]
    public void GoogleFactory_AcceptsConflictingPublisherWithoutDiscovery()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyCatalog);
        using HttpClient httpClient = new(handler);
        using IModelProvider provider = CreateProvider(Provider.Google, handler, httpClient);
        int requests = handler.Requests.Count;

        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(ModelRegistry.OpenAI.TextEmbedding3Small);
        Assert.IsInstanceOfType<GoogleEmbeddingGenerator>(generator);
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
        ModelInfo model = type == Provider.Google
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
        IReadOnlyList<ModelInfo> first = await provider.GetModelsAsync();
        Assert.AreSame(first, await provider.GetModelsAsync());
        Assert.HasCount(type == Provider.Azure ? 0 : 1, handler.Requests);
        IReadOnlyList<ModelInfo> refreshed = await provider.GetModelsAsync(refresh: true);
        if (type == Provider.Azure) Assert.AreSame(first, refreshed);
        else Assert.AreNotSame(first, refreshed);
        Assert.AreSame(refreshed, await provider.GetModelsAsync());
        Assert.HasCount(type == Provider.Azure ? 0 : 2, handler.Requests);
    }

    private static IModelProvider CreateProvider(Provider type, ScriptedHttpHandler handler, HttpClient httpClient)
        => type switch
        {
            Provider.OpenAI => new OpenAIModelProvider("test-key", httpClient),
            Provider.Google => new GoogleModelProvider("test-key", GoogleTestSupport.Factory(handler)),
            Provider.Azure => new AzureModelProvider(new CloudProviderOptions
            {
                ApiKey = "test-key", Endpoint = new Uri("https://azure.invalid/"), Models = []
            }),
            Provider.Anthropic => new AnthropicModelProvider("test-key", AnthropicTestSupport.Client(handler)),
            Provider.DeepSeek => new DeepSeekModelProvider("test-key", httpClient),
            Provider.OpenRouter => new OpenRouterModelProvider("test-key", httpClient),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
}
