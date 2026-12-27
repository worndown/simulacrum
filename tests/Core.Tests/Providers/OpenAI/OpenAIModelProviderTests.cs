using System.Net;
using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.OpenAI;

namespace Simulacrum.AI.Core.Tests.Providers.OpenAI;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIModelProviderTests
{
    private const string OriginalResponse = """{"data":[{"id":"gpt-5.4"},{"id":"text-embedding-3-small"}]}""";

    [TestMethod]
    public async Task Refresh_UsesAuthenticatedModelsEndpointAndRegistryCapabilities()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""
                                                                        {
                                                                          "object":"list",
                                                                          "data":[
                                                                            {"id":"gpt-5.4-mini","object":"model","created":1773763200,
                                                                             "owned_by":"system","shutdown_date":null},
                                                                            {"id":"unregistered-model"},
                                                                            {"id":"GPT-5.4"},
                                                                            {"id":"gpt-5.4-2026-03-05"},
                                                                            {"id":"text-embedding-3-large","display_name":"Another request ID"},
                                                                            {"id":"unknown-embedding"},
                                                                            {"id":"TEXT-EMBEDDING-3-SMALL"},
                                                                            {"id":"text-embedding-3-small-2026-01-01"},
                                                                            {"id":" text-embedding-ada-002"},
                                                                            {"id":"text-embedding-ada-002"},
                                                                            {"id":"gpt-6.1-sol","object":"model","created":1790812800,
                                                                             "owned_by":"system","shutdown_date":null,"future_property":true},
                                                                            {"id":"text-embedding-3-small"}
                                                                          ]
                                                                        }
                                                                        """);
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync();

        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54Mini, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0]);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[1]);
        CollectionAssert.AreEqual(new[] { "text-embedding-3-large", "text-embedding-ada-002", "text-embedding-3-small" },
            (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Select(model => model.Id).ToArray());
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Large, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray()[0]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray()[1]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Small, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray()[2]);
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(new Uri("https://api.openai.com/v1/models"), handler.Requests[0].Uri);
        Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
        Assert.AreEqual("Bearer test-key", handler.Requests[0].Authorization);
        Assert.AreEqual("application/json", handler.Requests[0].Accept);
        Assert.IsNull(handler.Requests[0].Body);
    }

    [TestMethod]
    public async Task RepeatedRefresh_ReplacesCatalogAndAcceptsEmptyResults()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            OriginalResponse, """{"data":[{"id":"gpt-5.5"},{"id":"text-embedding-3-large"}]}""", """{"data":[]}""",
            """{"data":[{"id":"text-embedding-ada-002"}]}""", """{"data":[{"id":"unregistered-model"}]}""");
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);

        IReadOnlyList<ModelInfo> original = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> originalEmbeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();
        Assert.HasCount(1, original);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, original[0]);

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreSame(ModelRegistry.OpenAI.Gpt55, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Large, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single());
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, original[0]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Small, originalEmbeddings.Single());

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single());

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"data\":null}")]
    [DataRow("{\"data\":{}}")]
    [DataRow("{\"data\":[{\"id\":\"gpt-5.5\"},null]}")]
    [DataRow("{\"data\":[{\"id\":\"text-embedding-3-large\"},null]}")]
    [DataRow("{\"data\":[{}]}")]
    [DataRow("{\"data\":[{\"id\":null}]}")]
    [DataRow("{\"data\":[{\"id\":\" \"}]}")]
    public async Task InvalidResponse_PreservesPreviousCatalog(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse, json);
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> previousEmbeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previousEmbeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();

        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));

        Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
        Assert.AreSame(previousEmbeddingsSnapshot, (await provider.GetModelsAsync()));
    }

    [TestMethod]
    public async Task HttpFailure_PreservesPreviousCatalog()
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse(OriginalResponse)
            : ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)));
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> previousEmbeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previousEmbeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));

        Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
        Assert.AreSame(previousEmbeddingsSnapshot, (await provider.GetModelsAsync()));
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task PreCanceledRefresh_DoesNotSendRequestAndLeavesFirstDiscoveryUninitialized()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(cancellationToken: cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token));
        Assert.IsEmpty(handler.Requests);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        Assert.IsEmpty(models);
        Assert.AreSame(models, await provider.GetModelsAsync());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task CancellationDuringRequest_PreservesPreviousCatalog()
    {
        TaskCompletionSource requestStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1)
            {
                return ScriptedHttpHandler.JsonResponse(OriginalResponse);
            }

            requestStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse("""{"data":[]}""");
        });
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> previousEmbeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previousEmbeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();
        using CancellationTokenSource cancellation = new();
        Task pending = provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token);
        try
        {
            await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
            Assert.AreSame(previousEmbeddingsSnapshot, (await provider.GetModelsAsync()));
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [TestMethod]
    public async Task Disposal_PreventsRefreshAndPreservesInjectedHttpClient()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{}");
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        provider.Dispose();
        provider.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));

        Assert.IsFalse(handler.Disposed);
        using HttpResponseMessage response = await httpClient.GetAsync("https://api.openai.com/v1/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_AreSerializedAndPublishInOrder()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            int number = ++requests;
            if (number == 2)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }

            return ScriptedHttpHandler.JsonResponse(number switch
            {
                1 => OriginalResponse,
                2 => """{"data":[{"id":"gpt-5.5"},{"id":"text-embedding-3-large"}]}""",
                _ => """{"data":[{"id":"gpt-6.1-sol"},{"id":"text-embedding-ada-002"}]}"""
            });
        });
        using HttpClient http = new(handler);
        using OpenAIModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Task first = provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task second = provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
            Assert.HasCount(2, handler.Requests);
            release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single());
            Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single());
            using OpenAIModelProvider other = new("test-key", http);
            Assert.HasCount(3, handler.Requests);
            IReadOnlyList<ModelInfo> otherModels = await other.GetModelsAsync();
            Assert.AreNotSame(otherModels, await provider.GetModelsAsync());
            Assert.HasCount(4, handler.Requests);
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
