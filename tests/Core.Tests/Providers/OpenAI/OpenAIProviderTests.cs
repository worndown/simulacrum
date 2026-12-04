using System.Net;
using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.OpenAI;

namespace Simulacrum.AI.Core.Tests.Providers.OpenAI;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIProviderTests
{
    private const string OriginalResponse = """{"data":[{"id":"gpt-5.4"}]}""";

    [TestMethod]
    public void Refresh_UsesAuthenticatedModelsEndpointAndRegistryCapabilities()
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
                                                                            {"id":"gpt-6.1-sol","object":"model","created":1790812800,
                                                                             "owned_by":"system","shutdown_date":null,"future_property":true}
                                                                          ]
                                                                        }
                                                                        """);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenAIProvider provider = new("test-key", httpClient, cache.Path);

        Assert.HasCount(2, provider.SupportedModels);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54Mini, provider.SupportedModels[0]);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, provider.SupportedModels[1]);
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
            OriginalResponse, """{"data":[{"id":"gpt-5.5"}]}""", """{"data":[]}""",
            """{"data":[{"id":"unregistered-model"}]}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenAIProvider provider = new("test-key", httpClient, cache.Path);

        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        Assert.HasCount(1, original);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, original[0]);

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.HasCount(1, provider.SupportedModels);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt55, provider.SupportedModels[0]);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, original[0]);

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"data\":null}")]
    [DataRow("{\"data\":{}}")]
    [DataRow("{\"data\":[{\"id\":\"gpt-5.5\"},null]}")]
    [DataRow("{\"data\":[{}]}")]
    [DataRow("{\"data\":[{\"id\":null}]}")]
    [DataRow("{\"data\":[{\"id\":\" \"}]}")]
    public async Task InvalidResponse_PreservesPreviousCatalog(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse, json);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenAIProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;

        await Assert.ThrowsAsync<JsonException>(() => provider.RefreshModelsAsync(CancellationToken.None));

        Assert.AreSame(previous, provider.SupportedModels);
    }

    [TestMethod]
    public async Task HttpFailure_PreservesPreviousCatalog()
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse(OriginalResponse)
            : ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)));
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenAIProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.RefreshModelsAsync(CancellationToken.None));

        Assert.AreSame(previous, provider.SupportedModels);
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task PreCanceledRefresh_DoesNotSendRequestOrChangeCatalog()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenAIProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenAIProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.RefreshModelsAsync(cancellation.Token));

        Assert.IsEmpty(handler.Requests);
        Assert.AreSame(previous, provider.SupportedModels);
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
        using ModelCacheTestDirectory cache = new();
        using OpenAIProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        using CancellationTokenSource cancellation = new();
        Task pending = provider.RefreshModelsAsync(cancellation.Token);
        try
        {
            await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(previous, provider.SupportedModels);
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
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenAIProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenAIProvider provider = new("test-key", httpClient, cache.Path);
        provider.Dispose();
        provider.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.RefreshModelsAsync(CancellationToken.None));

        Assert.IsFalse(handler.Disposed);
        using HttpResponseMessage response = await httpClient.GetAsync("https://api.openai.com/v1/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }
}