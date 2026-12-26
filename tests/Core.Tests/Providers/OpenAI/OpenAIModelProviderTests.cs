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
        await provider.RefreshModelsAsync(CancellationToken.None);

        Assert.HasCount(2, provider.SupportedModels);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54Mini, provider.SupportedModels[0]);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, provider.SupportedModels[1]);
        CollectionAssert.AreEqual(new[] { "text-embedding-3-large", "text-embedding-ada-002", "text-embedding-3-small" },
            provider.SupportedEmbeddingModels.Select(model => model.Id).ToArray());
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Large, provider.SupportedEmbeddingModels[0]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, provider.SupportedEmbeddingModels[1]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Small, provider.SupportedEmbeddingModels[2]);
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
        await provider.RefreshModelsAsync(CancellationToken.None);

        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> originalEmbeddings = provider.SupportedEmbeddingModels;
        Assert.HasCount(1, original);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, original[0]);

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.HasCount(1, provider.SupportedModels);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt55, provider.SupportedModels[0]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Large, provider.SupportedEmbeddingModels.Single());
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, original[0]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Small, originalEmbeddings.Single());

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, provider.SupportedEmbeddingModels.Single());

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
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
        await provider.RefreshModelsAsync(CancellationToken.None);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;

        await Assert.ThrowsAsync<JsonException>(() => provider.RefreshModelsAsync(CancellationToken.None));

        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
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
        await provider.RefreshModelsAsync(CancellationToken.None);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.RefreshModelsAsync(CancellationToken.None));

        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task PreCanceledRefresh_DoesNotSendRequestOrChangeCatalog()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using OpenAIModelProvider provider = new("test-key", httpClient);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.RefreshModelsAsync(cancellation.Token));

        Assert.IsEmpty(handler.Requests);
        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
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
        await provider.RefreshModelsAsync(CancellationToken.None);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        using CancellationTokenSource cancellation = new();
        Task pending = provider.RefreshModelsAsync(cancellation.Token);
        try
        {
            await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(previous, provider.SupportedModels);
            Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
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

        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.RefreshModelsAsync(CancellationToken.None));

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
        await provider.RefreshModelsAsync(CancellationToken.None);
        Task first = provider.RefreshModelsAsync(CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task second = provider.RefreshModelsAsync(CancellationToken.None);
            Assert.HasCount(2, handler.Requests);
            release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, provider.SupportedModels.Single());
            Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, provider.SupportedEmbeddingModels.Single());
            using OpenAIModelProvider other = new("test-key", http);
            Assert.IsEmpty(other.SupportedModels);
            Assert.IsEmpty(other.SupportedEmbeddingModels);
            Assert.HasCount(3, handler.Requests);
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
