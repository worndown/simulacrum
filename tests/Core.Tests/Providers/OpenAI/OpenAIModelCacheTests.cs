using System.Net;
using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.OpenAI;

namespace Simulacrum.AI.Core.Tests.Providers.OpenAI;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIModelCacheTests
{
    private const string Response = """{ "data": [{"id":"gpt-5.4","future_field":{"value":true}},{"id":"text-embedding-3-large"},{"id":"unknown-embedding"},{"id":"text-embedding-ada-002"},{"id":"text-embedding-3-small"}], "future_root":42 }""";

    [TestMethod]
    public void Creation_CachesOriginalJsonAndSubsequentCreationWorksOffline()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response);
        using HttpClient http = new(handler);
        using OpenAIProvider first = new("test-key", http, cache.Path);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, first.SupportedModels.Single());
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(cache.Path).Single()));
        Assert.AreEqual(1, file.RootElement.GetProperty("version").GetInt32());
        Assert.AreEqual(Response, file.RootElement.GetProperty("payload").GetProperty("responses")[0].GetString());
        Assert.DoesNotContain("test-key", file.RootElement.GetRawText());

        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using OpenAIProvider second = new("test-key", offlineHttp, cache.Path);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, second.SupportedModels.Single());
        CollectionAssert.AreEqual(new[] { "text-embedding-3-large", "text-embedding-ada-002", "text-embedding-3-small" },
            first.SupportedEmbeddingModels.Select(model => model.Id).ToArray());
        for (int i = 0; i < first.SupportedEmbeddingModels.Count; i++)
        {
            // Both paths resolve to the same immutable registry metadata.
            Assert.AreSame(first.SupportedEmbeddingModels[i], second.SupportedEmbeddingModels[i]);
        }
        Assert.HasCount(1, handler.Requests);
        Assert.IsEmpty(offline.Requests);
    }

    [TestMethod]
    public void EmptyResponse_IsCachedAndDoesNotTriggerAnotherRequest()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient http = new(handler);
        using OpenAIProvider first = new("test-key", http, cache.Path);
        using OpenAIProvider second = new("test-key", http, cache.Path);
        Assert.IsEmpty(second.SupportedModels);
        Assert.IsEmpty(second.SupportedEmbeddingModels);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public void Version1Cache_ExposesRegisteredEmbeddingsWithoutAnotherRequestOrRewrite()
    {
        using ModelCacheTestDirectory directory = new();
        string path = OpenAIProvider.CreateModelCache("test-key", directory.Path).FilePath!;
        string cached = JsonSerializer.Serialize(new
        {
            version = 1, provider = Provider.OpenAI, payload = new { responses = new[] { Response } }
        });
        File.WriteAllText(path, cached);
        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, marker);
        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient http = new(offline);
        using OpenAIProvider provider = new("test-key", http, directory.Path);

        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, provider.SupportedModels.Single());
        CollectionAssert.AreEqual(new[] { "text-embedding-3-large", "text-embedding-ada-002", "text-embedding-3-small" },
            provider.SupportedEmbeddingModels.Select(model => model.Id).ToArray());
        Assert.IsEmpty(offline.Requests);
        Assert.AreEqual(cached, File.ReadAllText(path));
        Assert.AreEqual(marker, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    public void EmbeddingCache_IsolatesCredentialsAndIncludesOnlyAccountModels()
    {
        using ModelCacheTestDirectory directory = new();
        directory.SeedResponses(OpenAIProvider.CreateModelCache("first-key", directory.Path),
            """{"data":[{"id":"text-embedding-3-small"}]}""");
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[{"id":"text-embedding-3-large"}]}""");
        using HttpClient http = new(handler);
        using OpenAIProvider second = new("second-key", http, directory.Path);
        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using OpenAIProvider first = new("first-key", offlineHttp, directory.Path);

        Assert.IsEmpty(first.SupportedModels);
        Assert.IsEmpty(second.SupportedModels);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Small, first.SupportedEmbeddingModels.Single());
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Large, second.SupportedEmbeddingModels.Single());
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual("Bearer second-key", handler.Requests[0].Authorization);
        Assert.IsEmpty(offline.Requests);
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("{\"version\":1,\"provider\":0,\"payload\":{\"responses\":[\"{}\"]}}")]
    [DataRow("{\"version\":1,\"provider\":0,\"payload\":[]}")]
    public void CorruptCache_IsRefreshed(string json)
    {
        using ModelCacheTestDirectory cache = new();
        File.WriteAllText(OpenAIProvider.CreateModelCache("test-key", cache.Path).FilePath!, json);
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response);
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", http, cache.Path);
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54, provider.SupportedModels.Single());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public void FailedFirstRequest_PropagatesAndDoesNotWriteCacheOrDisposeInjectedClient()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)));
        using HttpClient http = new(handler);
        Assert.ThrowsExactly<HttpRequestException>(() => new OpenAIProvider("test-key", http, cache.Path));
        Assert.IsEmpty(Directory.GetFiles(cache.Path));
        Assert.IsFalse(handler.Disposed);
    }

    [TestMethod]
    public async Task FailedOrCancelledRefresh_PreservesCacheAndCatalog()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response, "{}");
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", http, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        string path = Directory.GetFiles(cache.Path).Single();
        string original = File.ReadAllText(path);
        await Assert.ThrowsAsync<JsonException>(() => provider.RefreshModelsAsync(CancellationToken.None));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.RefreshModelsAsync(cancellation.Token));
        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
        Assert.AreEqual(original, File.ReadAllText(path));
        Assert.IsEmpty(Directory.GetFiles(cache.Path, "*.tmp"));
    }

    [TestMethod]
    public async Task CacheWriteFailure_PreservesCatalogAndCache()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("This check requires Windows file-sharing semantics.");
        }

        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response,
            """{"data":[{"id":"gpt-5.5"},{"id":"text-embedding-3-large"}]}""");
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", http, cache.Path);
        IReadOnlyList<IModelInfo> previousChat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> previousEmbeddings = provider.SupportedEmbeddingModels;
        IReadOnlyList<IRerankingModelInfo> previousRerankers = provider.SupportedRerankingModels;
        string path = Directory.GetFiles(cache.Path).Single();
        string previous = File.ReadAllText(path);
        using (FileStream locked = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception exception = await Assert.ThrowsAsync<Exception>(() => provider.RefreshModelsAsync(CancellationToken.None));
            Assert.IsTrue(exception is IOException or UnauthorizedAccessException);
        }

        Assert.AreSame(previousChat, provider.SupportedModels);
        Assert.AreSame(previousEmbeddings, provider.SupportedEmbeddingModels);
        Assert.AreSame(previousRerankers, provider.SupportedRerankingModels);
        Assert.AreEqual(previous, File.ReadAllText(path));
        Assert.IsEmpty(Directory.GetFiles(cache.Path, "*.tmp"));
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_AreSerializedAndPublishInOrder()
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
                2 => """{"data":[{"id":"gpt-5.5"},{"id":"text-embedding-3-large"}]}""",
                _ => """{"data":[{"id":"gpt-6.1-sol"},{"id":"text-embedding-ada-002"}]}"""
            });
        });
        using HttpClient http = new(handler);
        using OpenAIProvider provider = new("test-key", http, cache.Path);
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
            using OpenAIProvider restored = new("test-key", http, cache.Path);
            Assert.AreSame(ModelRegistry.OpenAI.Gpt61Sol, restored.SupportedModels.Single());
            Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, restored.SupportedEmbeddingModels.Single());
            Assert.HasCount(3, handler.Requests);
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
