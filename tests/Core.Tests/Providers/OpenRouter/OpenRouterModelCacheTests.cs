using System.Net;
using System.Text.Json;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.OpenRouter;

namespace Simulacrum.AI.Core.Tests.Providers.OpenRouter;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenRouterModelCacheTests
{
    [TestMethod]
    public void CachedPages_AreConvertedOfflineInOriginalOrder()
    {
        const string first = """{"data":[{"id":"provider/model","context_length":8192},{"id":"provider/model:batch"}],"links":{"next":"models?offset=2"},"future":true}""";
        const string second = """{"data":[{"id":"second/model","context_length":4096}],"future":42}""";
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(first, second);
        using HttpClient http = new(handler);
        using OpenRouterProvider provider = new("test-key", http, cache.Path);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(cache.Path).Single()));
        string[] responses = document.RootElement.GetProperty("payload").GetProperty("responses")
            .EnumerateArray().Select(page => page.GetString()!).ToArray();
        CollectionAssert.AreEqual(new[] { first, second }, responses);

        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using HttpClient offlineHttp = new(offline);
        using OpenRouterProvider restored = new("test-key", offlineHttp, cache.Path);
        CollectionAssert.AreEqual(new[] { "provider/model", "second/model" }, restored.SupportedModels.Select(model => model.Id).ToArray());
        Assert.AreEqual(8192, restored.SupportedModels[0].ContextLength);
        Assert.IsEmpty(offline.Requests);
    }

    [TestMethod]
    public void IncompleteCachedPagination_TriggersRefresh()
    {
        using ModelCacheTestDirectory cache = new();
        cache.SeedResponses(OpenRouterProvider.CreateModelCache("test-key", cache.Path),
            """{"data":[],"links":{"next":"models?offset=100"}}""");
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient http = new(handler);
        using OpenRouterProvider provider = new("test-key", http, cache.Path);
        Assert.HasCount(1, handler.Requests);
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    public async Task FailedLaterPage_PreservesCache()
    {
        using ModelCacheTestDirectory cache = new();
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests switch
        {
            1 => ScriptedHttpHandler.JsonResponse("""{"data":[{"id":"original/model","context_length":8192}]}"""),
            2 => ScriptedHttpHandler.JsonResponse("""{"data":[],"links":{"next":"models?offset=100"}}"""),
            _ => ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)
        }));
        using HttpClient http = new(handler);
        using OpenRouterProvider provider = new("test-key", http, cache.Path);
        string file = Directory.GetFiles(cache.Path).Single();
        string original = File.ReadAllText(file);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.RefreshModelsAsync());
        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreEqual(original, File.ReadAllText(file));
    }

    [TestMethod]
    public void InvalidModelConversion_DoesNotCreateFirstRunCache()
    {
        using ModelCacheTestDirectory cache = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[{"id":"model","context_length":0}]}""");
        using HttpClient http = new(handler);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OpenRouterProvider("test-key", http, cache.Path));
        Assert.IsEmpty(Directory.GetFiles(cache.Path));
    }
}