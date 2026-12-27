using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.OpenAI;

namespace Simulacrum.AI.Core.Tests.Providers.OpenAI;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIModelProviderTests
{
    private const string OriginalResponse = """{"data":[{"id":"gpt-5.4"},{"id":"text-embedding-3-small"}]}""";

    [TestMethod]
    public async Task Discovery_PreservesEveryIdAndSuppliedMetadataWithoutRegistryEnrichment()
    {
        const string json = """
                            {"data":[{"id":"gpt-5.4","object":"model","created":1773763200,"owned_by":"system",
                              "shutdown_date":"2027-01-01"},{"id":"unregistered-model"},{"id":"text-embedding-3-small"},
                              {"id":"GPT-5.4"},{"id":" gpt-5.4 "},{"id":"gpt-5.4","owned_by":"other"}]}
                            """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient http = new(handler);
        using OpenAIModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new[] { "gpt-5.4", "unregistered-model", "text-embedding-3-small", "GPT-5.4", " gpt-5.4 ", "gpt-5.4" },
            models.Select(model => model.Id).ToArray());
        foreach (ModelInfo model in models)
        {
            Assert.IsNull(model.Capabilities.Chat);
            Assert.IsNull(model.Capabilities.Embeddings);
            Assert.IsNull(model.Capabilities.Reranking);
            Assert.IsNull(model.Capabilities.Functions);
            Assert.IsNull(model.ContextLength);
            Assert.IsNull(model.MaxOutputTokens);
            Assert.IsNull(model.Embedding);
            Assert.IsNull(model.InputModality);
            Assert.IsNull(model.OutputModality);
            Assert.IsNull(model.Reasoning.IsSupported);
            Assert.IsNull(model.SupportedChatProtocols);
        }
        Assert.AreEqual("system", models[0].Publisher);
        Assert.AreEqual(1773763200L, models[0].Properties!["created"]);
        Assert.AreEqual("2027-01-01", models[0].Properties!["shutdown_date"]);
        Assert.IsNull(models[1].Publisher);
        Assert.IsNull(models[1].Properties);
        Assert.AreEqual("other", models[^1].Publisher);
        Assert.AreNotSame(models[0], models[^1]);
        Assert.AreSame(models, await provider.GetModelsAsync());
        RecordedRequest request = handler.Requests.Single();
        Assert.AreEqual(new Uri("https://api.openai.com/v1/models"), request.Uri);
        Assert.AreEqual(HttpMethod.Get, request.Method);
        Assert.AreEqual("Bearer test-key", request.Authorization);
        Assert.AreEqual("application/json", request.Accept);
        Assert.IsNull(request.Body);
    }

    [TestMethod]
    public async Task DiscoveredUnknownId_CreatesWorkingClientWithoutConfirmingAnOperation()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            """{"data":[{"id":"new-model-id"}]}""", OpenAIResponsesTestSupport.Envelope());
        using HttpClient http = new(handler);
        using OpenAIModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        ModelInfo model = models.Single();
        using IChatClient client = provider.GetChatClient(model);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hello")]);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.AreEqual(model.Id, request.RootElement.GetProperty("model").GetString());
        Assert.AreEqual("/v1/responses", handler.Requests[1].Uri!.AbsolutePath);
        Assert.IsNull(model.Capabilities.Chat);
        Assert.AreSame(models, await provider.GetModelsAsync());
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task RepeatedRefresh_ReplacesCatalogAndAcceptsEmptyResults()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            OriginalResponse, """{"data":[{"id":"replacement"}]}""", """{"data":[]}""");
        using HttpClient http = new(handler);
        using OpenAIModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo> original = await provider.GetModelsAsync();
        IReadOnlyList<ModelInfo> replacement = await provider.GetModelsAsync(refresh: true);
        Assert.AreEqual("replacement", replacement.Single().Id);
        CollectionAssert.AreEqual(new[] { "gpt-5.4", "text-embedding-3-small" }, original.Select(model => model.Id).ToArray());
        Assert.IsEmpty(await provider.GetModelsAsync(refresh: true));
        Assert.IsEmpty(await provider.GetModelsAsync());
        Assert.HasCount(3, handler.Requests);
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
            CollectionAssert.AreEqual(new[] { "gpt-6.1-sol", "text-embedding-ada-002" },
                (await provider.GetModelsAsync()).Select(model => model.Id).ToArray());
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
