using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Providers;
using Simulacrum.AI.Tests.Utilities;

namespace OpenRouter.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenRouterProviderTests
{
    [TestMethod]
    public async Task ManualTest()
    {
        OpenRouterProvider provider = new OpenRouterProvider();
        IModelInfo? modelInfo = provider.SupportedModels.FirstOrDefault(x => x.Id == "~openai/gpt-terra-latest");
        Assert.IsNotNull(modelInfo);
        IChatClient client = provider.GetChatClient(modelInfo);

        ChatOptions options = new ChatOptions
        {
            Instructions = "You're assistant who speaks like a drunk pirate.",
            Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High }
        };

        var response = await client.GetResponseAsync(
            new ChatMessage(ChatRole.User, "Tell me that story when your ship sank and you had to swim 5 miles to get to the shore."),
            options);
        Console.WriteLine(response.Messages);
    }

    [TestMethod]
    public async Task GetModelListRetrievesFixtureAndFollowsRootRelativeNextLink()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            OpenRouterFixture.Read(), """{"data":[{"id":"additional/model"}]}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<OpenRouterModel> models = await provider.GetModelList();

        Assert.HasCount(101, models);
        Assert.AreEqual("particle-ai/particle-1", models[0].Id);
        Assert.AreEqual("0.00000005", models[0].Pricing!.Prompt);
        Assert.AreEqual("additional/model", models[^1].Id);
        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual(new Uri("https://openrouter.ai/api/v1/models"), handler.Requests[0].Uri);
        Assert.AreEqual(new Uri("https://openrouter.ai/api/v1/models?offset=100&limit=100"), handler.Requests[1].Uri);
        Assert.IsTrue(handler.Requests.All(r => r.Method == HttpMethod.Get && r.Authorization == "Bearer test-key"));
        Assert.AreEqual(Provider.OpenRouter, provider.Type);
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    public async Task GetModelListUsesLinksRatherThanTotalCountAndPreservesAllEntries()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            """
            {"data":[{"id":"provider/model"},{"id":"provider/model:batch"}],
             "total_count":1,"links":{"next":"models?offset=2"}}
            """,
            """{"data":[],"links":{"next":"https://openrouter.ai/api/v1/models?offset=4"}}""",
            """{"data":[{"id":"~provider/latest"},{"id":"provider/model:free"},{"id":"provider/model"}]}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<OpenRouterModel> models = await provider.GetModelList();

        CollectionAssert.AreEqual(new[]
        {
            "provider/model", "provider/model:batch", "~provider/latest", "provider/model:free", "provider/model"
        }, models.Select(m => m.Id).ToArray());
        Assert.HasCount(3, handler.Requests);
        Assert.AreEqual("?offset=2", handler.Requests[1].Uri!.Query);
        Assert.AreEqual("?offset=4", handler.Requests[2].Uri!.Query);
    }

    [TestMethod]
    [DataRow("{\"data\":[]}")]
    [DataRow("{\"data\":[],\"links\":null}")]
    [DataRow("{\"data\":[],\"links\":{}}")]
    [DataRow("{\"data\":[],\"links\":{\"next\":null}}")]
    [DataRow("{\"data\":[],\"links\":{\"next\":\"\"}}")]
    [DataRow("{\"data\":[],\"links\":{\"next\":\" \"}}")]
    public async Task ValidTerminalEmptyPageReturnsEmptyList(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        Assert.IsEmpty(await provider.GetModelList());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"data\":null}")]
    [DataRow("{\"data\":{}}")]
    [DataRow("{\"data\":[null]}")]
    public async Task InvalidDataArrayIsRejected(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelList());
    }

    [TestMethod]
    [DataRow("models")]
    [DataRow("/api/v1/models")]
    [DataRow("https://OPENROUTER.ai/api/v1/models")]
    public async Task RepeatedPaginationUrlIsRejectedBeforeRequest(string next)
    {
        string page = JsonSerializer.Serialize(new { data = Array.Empty<object>(), links = new { next } });
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(page);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelList());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task PaginationCycleAcrossMultiplePagesIsRejected()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            """{"data":[],"links":{"next":"/api/v1/models?offset=100"}}""",
            """{"data":[],"links":{"next":"/api/v1/models?offset=200"}}""",
            """{"data":[],"links":{"next":"/api/v1/models?offset=100"}}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelList());
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    public async Task LaterPageHttpFailureFailsEntireOperation()
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse("""{"data":[{"id":"first/model"}],"links":{"next":"models?offset=100"}}""")
            : ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)));
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetModelList());
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task LaterPageInvalidJsonFailsEntireOperation()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            """{"data":[{"id":"first/model"}],"links":{"next":"models?offset=100"}}""", "{}");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelList());
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task CrossOriginPaginationLinkIsRejectedBeforeSendingCredentials()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            """{"data":[],"links":{"next":"https://other.invalid/models"}}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.GetModelList());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task PreCancelledModelRequestDoesNotReachHttpHandler()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson();
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelList(cancellation.Token));
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task CancellationOnLaterPageFailsOperationAndStopsPagination()
    {
        TaskCompletionSource secondPageStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1)
                return ScriptedHttpHandler.JsonResponse("""{"data":[{"id":"first/model"}],"links":{"next":"models?offset=100"}}""");
            secondPageStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse("""{"data":[],"links":{"next":"models?offset=200"}}""");
        });
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        using CancellationTokenSource cancellation = new();
        Task<List<OpenRouterModel>> pending = provider.GetModelList(cancellation.Token);
        try
        {
            await secondPageStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.HasCount(2, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [TestMethod]
    public async Task ProviderDisposalIsIdempotentAndPreservesInjectedHttpClient()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{}");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path), """{"data":[]}""");
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        provider.Dispose();
        provider.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.GetModelList());
        Assert.IsFalse(handler.Disposed);
        using HttpResponseMessage response = await httpClient.GetAsync("https://openrouter.ai/api/v1/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }
}
