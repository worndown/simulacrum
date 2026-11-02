using System.Net;
using System.Text.Json;
using Simulacrum.AI;
using Simulacrum.AI.Providers;
using Simulacrum.AI.Tests.Utilities;

namespace OpenAI.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIModelCacheTests
{
    private const string Response = """{ "data": [{"id":"gpt-5.4","future_field":{"value":true}}], "future_root":42 }""";

    [TestMethod]
    public void CreationCachesOriginalJsonAndSubsequentCreationWorksOffline()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response);
        using HttpClient http = new(handler);
        using OpenAIProvider first = new("test-key", null, http, cache.Path);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, first.SupportedModels.Single());
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(cache.Path).Single()));
        Assert.AreEqual(Response, file.RootElement.GetProperty("payload").GetProperty("responses")[0].GetString());
        Assert.DoesNotContain("test-key", file.RootElement.GetRawText());

        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using OpenAIProvider second = new("test-key", null, offlineHttp, cache.Path);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, second.SupportedModels.Single());
        Assert.HasCount(1, handler.Requests);
        Assert.IsEmpty(offline.Requests);
    }

    [TestMethod]
    public void EmptyResponseIsCachedAndDoesNotTriggerAnotherRequest()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient http = new(handler);
        using OpenAIProvider first = new("test-key", null, http, cache.Path);
        using OpenAIProvider second = new("test-key", null, http, cache.Path);
        Assert.IsEmpty(second.SupportedModels);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public void CredentialsAndEndpointsAreIsolatedAndCustomEndpointIsUsed()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response, Response, Response);
        using HttpClient http = new(handler);
        using OpenAIProvider first = new("first-key", null, http, cache.Path);
        using OpenAIProvider differentKey = new("second-key", null, http, cache.Path);
        using OpenAIProvider differentEndpoint = new("first-key", new Uri("https://custom.invalid/v1"), http, cache.Path);
        Assert.HasCount(3, handler.Requests);
        Assert.AreEqual(new Uri("https://custom.invalid/v1/models"), handler.Requests[2].Uri);
        Assert.HasCount(3, Directory.GetFiles(cache.Path, "openai-*.models.json"));
        using OpenAIProvider normalizedEndpoint = new("first-key", new Uri("https://custom.invalid/v1/"), http, cache.Path);
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("{\"version\":1,\"provider\":0,\"payload\":{\"responses\":[\"{}\"]}}")]
    [DataRow("{\"version\":1,\"provider\":0,\"payload\":[]}")]
    public void CorruptCacheIsRefreshed(string json)
    {
        using ModelCacheTestDirectory cache = new();
        File.WriteAllText(OpenAIProvider.CreateModelCache("test-key", null, cache.Path).FilePath!, json);
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response);
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", null, http, cache.Path);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, provider.SupportedModels.Single());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public void FailedFirstRequestPropagatesAndDoesNotWriteCacheOrDisposeInjectedClient()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)));
        using HttpClient http = new(handler);
        Assert.ThrowsExactly<HttpRequestException>(() => new OpenAIProvider("test-key", null, http, cache.Path));
        Assert.IsEmpty(Directory.GetFiles(cache.Path));
        Assert.IsFalse(handler.Disposed);
    }

    [TestMethod]
    public async Task FailedOrCancelledRefreshPreservesCacheAndCatalog()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response, "{}");
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", null, http, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        string path = Directory.GetFiles(cache.Path).Single();
        string original = File.ReadAllText(path);
        await Assert.ThrowsAsync<JsonException>(() => provider.RefreshModelsAsync(CancellationToken.None));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.RefreshModelsAsync(cancellation.Token));
        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreEqual(original, File.ReadAllText(path));
        Assert.IsEmpty(Directory.GetFiles(cache.Path, "*.tmp"));
    }

    [TestMethod]
    public async Task CacheWriteFailureStillPublishesSuccessfulRefresh()
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("This check requires Windows file-sharing semantics.");
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response, """{"data":[{"id":"gpt-5.5"}]}""");
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", null, http, cache.Path);
        string path = Directory.GetFiles(cache.Path).Single();
        string previous = File.ReadAllText(path);
        using (FileStream locked = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt55, provider.SupportedModels.Single());
        Assert.AreEqual(previous, File.ReadAllText(path));
    }

    [TestMethod]
    public async Task ConcurrentRefreshesAreSerializedAndPublishInOrder()
    {
        using ModelCacheTestDirectory cache = new();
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
                1 => Response,
                2 => """{"data":[{"id":"gpt-5.5"}]}""",
                _ => """{"data":[{"id":"gpt-6.1-sol"}]}"""
            });
        });
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", null, http, cache.Path);
        Task first = provider.RefreshModelsAsync(CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task second = provider.RefreshModelsAsync(CancellationToken.None);
            Assert.HasCount(2, handler.Requests);
            release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, provider.SupportedModels.Single());
            using OpenAIProvider restored = new("test-key", null, http, cache.Path);
            Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, restored.SupportedModels.Single());
            Assert.HasCount(3, handler.Requests);
        }
        finally { release.TrySetResult(); }
    }
}
