using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Providers;
using Simulacrum.AI.Tests.Utilities;
using Simulacrum.AI.Utilities;
using File = System.IO.File;

namespace Simulacrum.AI.Tests.Providers;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleProviderTests
{
    [TestMethod]
    [DataRow("gemini-3.8-flash")]
    [DataRow("gemini-4-argon")]
    public void Conversion_UsesApiMetadataAndRegistryCapabilities(string id)
    {
        IModelInfo registered = ModelRegistry.Google.AllModels.Single(model => model.Id == id);
        IModelInfo model = GoogleProvider.ConvertModelInfo(Source(id))!;
        Assert.AreEqual(Provider.Google, model.Provider);
        Assert.AreEqual(id, model.Id);
        Assert.AreEqual("Cloud model", model.Name);
        Assert.AreEqual(200000, model.ContextLength);
        Assert.AreEqual(8192, model.MaxTokens);
        Assert.AreEqual(registered.Features, model.Features);
        Assert.AreEqual(registered.InputModality, model.InputModality);
        Assert.AreEqual(registered.OutputModality, model.OutputModality);
        Assert.AreSame(registered.Reasoning, model.Reasoning);
    }

    [TestMethod]
    public void Conversion_FillsMissingMetadataFromExactRegistryMatch()
    {
        IModelInfo registered = ModelRegistry.Google.Gemini38Flash;
        Model source = Source(registered.Id) with { InputTokenLimit = null, OutputTokenLimit = null, Thinking = null };
        IModelInfo model = GoogleProvider.ConvertModelInfo(source)!;
        Assert.AreEqual(registered.ContextLength, model.ContextLength);
        Assert.AreEqual(registered.MaxTokens, model.MaxTokens);
        Assert.AreSame(registered.Reasoning, model.Reasoning);
        Assert.IsNull(GoogleProvider.ConvertModelInfo(source with { Name = source.Name!.ToUpperInvariant() }));
        Assert.AreSame(ReasoningCapabilities.None,
            GoogleProvider.ConvertModelInfo(source with { Thinking = false })!.Reasoning);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    [DataRow(null)]
    public void Conversion_UnknownModelsAdvertiseOnlyConfirmedThinking(bool? thinking)
    {
        IModelInfo model = GoogleProvider.ConvertModelInfo(Source() with { Thinking = thinking })!;
        Assert.AreEqual(Features.None, model.Features);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        Assert.AreEqual(thinking == true, model.Reasoning.IsSupported);
        Assert.IsNull(model.Reasoning.SupportedEfforts);
        Assert.IsFalse(model.Reasoning.CanDisable);
        Assert.IsFalse(model.Reasoning.MinimalReasoning);
        Assert.IsFalse(model.Reasoning.MaxReasoning);
        ReasoningValidation.ResolveOptions(model, new());
        Assert.ThrowsExactly<SimulacrumException>(() => ReasoningValidation.ResolveOptions(model,
            new() { Reasoning = new() { Effort = ReasoningEffort.Low } }));
    }

    [TestMethod]
    [DataRow("input")]
    [DataRow("output")]
    public void Conversion_UnknownModelsWithMissingLimitsAreSkipped(string missing)
    {
        Model source = Source();
        source = missing == "input" ? source with { InputTokenLimit = null } : source with { OutputTokenLimit = null };
        Assert.IsNull(GoogleProvider.ConvertModelInfo(source));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(" ")]
    public void Conversion_MissingDisplayNameFallsBackToNormalizedId(string? displayName)
    {
        IModelInfo model = GoogleProvider.ConvertModelInfo(Source() with { DisplayName = displayName })!;
        Assert.AreEqual("unknown", model.Name);
        Assert.AreEqual("unknown", GoogleProvider.ConvertModelInfo(Source() with { Name = "unknown" })!.Id);
    }

    [TestMethod]
    public async Task Refresh_FiltersModelsPreservesPageOrderAndReplacesCatalog()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            Page("next", Source("first"), Source("model-preview"), Source("model-embedding"),
                Source("count-only") with { SupportedActions = ["countTokens"] },
                Source("no-actions") with { SupportedActions = null }),
            Page("last"), Page(Source("second") with { Name = "second" }),
            Page(Source("replacement")), Page());
        List<TrackingHttpClient> clients = [];
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler, clients));
        CollectionAssert.AreEqual(new[] { "first", "second" }, provider.SupportedModels.Select(model => model.Id).ToArray());
        Assert.HasCount(3, handler.Requests);
        Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
        Assert.AreEqual("/v1/models", handler.Requests[0].Uri!.AbsolutePath);
        StringAssert.Contains(handler.Requests[0].Uri!.Query, "pageSize=50");
        StringAssert.Contains(handler.Requests[1].Uri!.Query, "pageToken=next");
        StringAssert.Contains(handler.Requests[2].Uri!.Query, "pageToken=last");
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.AreEqual("replacement", provider.SupportedModels.Single().Id);
        Assert.HasCount(2, original);
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
        using GoogleProvider restored = new("test-key", directory.Path, OfflineFactory);
        Assert.IsEmpty(restored.SupportedModels);
        Assert.HasCount(5, handler.Requests);
        Assert.HasCount(3, clients);
        Assert.IsTrue(clients.All(client => client.Disposed));
    }

    [TestMethod]
    [DoNotParallelize]
    public void InvalidEntries_AreTracedAndSkippedWithoutDiscardingValidModels()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(
            Source("first"), Source("zero-output") with { OutputTokenLimit = 0 },
            Source("negative-input") with { InputTokenLimit = -1 }, Source() with { Name = "models/ " },
            Source() with { Name = null }, Source("last")));
        using StringWriter warnings = new();
        using TextWriterTraceListener listener = new(warnings);
        Trace.Listeners.Add(listener);
        try
        {
            using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
            CollectionAssert.AreEqual(new[] { "first", "last" }, provider.SupportedModels.Select(model => model.Id).ToArray());
            StringAssert.Contains(warnings.ToString(), "Skipping Google model 'models/zero-output'");
            StringAssert.Contains(warnings.ToString(), "Skipping Google model 'models/negative-input'");
            StringAssert.Contains(warnings.ToString(), "Missing model ID.");
            Assert.DoesNotContain("test-key", warnings.ToString());
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    [TestMethod]
    public void Cache_RestoresSdkMetadataOfflineIncludingFilteredModels()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(
            Source(ModelRegistry.Google.Gemini38Flash.Id), Source(), Source("model-preview")));
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        string file = Directory.GetFiles(directory.Path).Single();
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement payload = document.RootElement.GetProperty("payload");
        Assert.AreEqual(JsonValueKind.Array, payload.ValueKind);
        Assert.AreEqual(3, payload.GetArrayLength());
        Assert.AreEqual("models/model-preview", payload[2].GetProperty("name").GetString());
        Assert.AreEqual("generateContent", payload[0].GetProperty("supportedActions")[0].GetString());
        Assert.DoesNotContain("test-key", File.ReadAllText(file));
        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, marker);
        using GoogleProvider restored = new("test-key", directory.Path, OfflineFactory);
        CollectionAssert.AreEqual(provider.SupportedModels.Select(model => model.Id).ToArray(),
            restored.SupportedModels.Select(model => model.Id).ToArray());
        for (int i = 0; i < provider.SupportedModels.Count; i++)
        {
            IModelInfo original = provider.SupportedModels[i];
            IModelInfo model = restored.SupportedModels[i];
            Assert.AreEqual(original.Name, model.Name);
            Assert.AreEqual(original.ContextLength, model.ContextLength);
            Assert.AreEqual(original.MaxTokens, model.MaxTokens);
            Assert.AreEqual(original.Features, model.Features);
            Assert.AreEqual(original.InputModality, model.InputModality);
            Assert.AreEqual(original.OutputModality, model.OutputModality);
            Assert.AreEqual(original.Reasoning.IsSupported, model.Reasoning.IsSupported);
            if (original.Reasoning.SupportedEfforts is null) Assert.IsNull(model.Reasoning.SupportedEfforts);
            else CollectionAssert.AreEqual(original.Reasoning.SupportedEfforts, model.Reasoning.SupportedEfforts);
        }
        Assert.AreEqual(marker, File.GetLastWriteTimeUtc(file));
    }

    [TestMethod]
    public void Cache_IsolatesCredentials()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache original = GoogleProvider.CreateModelCache("first-key", directory.Path);
        Seed(original, Source());
        ModelCatalogCache other = GoogleProvider.CreateModelCache("second-key", directory.Path);
        Assert.AreNotEqual(original.FilePath, other.FilePath);
        Assert.IsFalse(other.TryLoad(out _));
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("second-account")));
        using GoogleProvider provider = new("second-key", directory.Path, Factory(handler, apiKey: "second-key"));
        Assert.AreEqual("second-account", provider.SupportedModels.Single().Id);
        Assert.HasCount(1, handler.Requests);
        Assert.IsTrue(original.TryLoad(out IReadOnlyList<IModelInfo> restored));
        Assert.AreEqual("unknown", restored.Single().Id);
    }

    [TestMethod]
    [DataRow("legacy")]
    [DataRow("malformed")]
    [DataRow("object")]
    [DataRow("invalid-type")]
    public void UnusableCache_IsReplacedByEnumeration(string kind)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = GoogleProvider.CreateModelCache("test-key", directory.Path);
        switch (kind)
        {
            case "legacy":
                cache.Store(ModelCatalogCache.RegistryCatalog(ModelRegistry.Google.AllModels).Payload);
                break;
            case "malformed":
                File.WriteAllText(cache.FilePath!, "{");
                break;
            case "object":
                cache.Store(JsonSerializer.SerializeToElement(new { models = new[] { Source() } }, ModelCatalogCache.JsonOptions));
                break;
            case "invalid-type":
                cache.Store(JsonSerializer.SerializeToElement(new[] { new { inputTokenLimit = "invalid" } }));
                break;
        }
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("refreshed")));
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual("refreshed", provider.SupportedModels.Single().Id);
        Assert.IsTrue(cache.TryLoad(out IReadOnlyList<IModelInfo> restored));
        Assert.AreEqual("refreshed", restored.Single().Id);
    }

    [TestMethod]
    public async Task LaterPageFailure_PreservesCatalogAndCache()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = GoogleProvider.CreateModelCache("test-key", directory.Path);
        Seed(cache, Source("original"));
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse(Page("next", Source("partial")))
            : ScriptedHttpHandler.JsonResponse(Error, HttpStatusCode.ServiceUnavailable)));
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        string previous = File.ReadAllText(cache.FilePath!);
        await Assert.ThrowsAsync<ServerError>(() => provider.RefreshModelsAsync(CancellationToken.None));
        Assert.AreSame(original, provider.SupportedModels);
        Assert.AreEqual(previous, File.ReadAllText(cache.FilePath!));
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task LaterPageCancellation_PreservesCatalogAndCache()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = GoogleProvider.CreateModelCache("test-key", directory.Path);
        Seed(cache, Source("original"));
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1) return ScriptedHttpHandler.JsonResponse(Page("next", Source("partial")));
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse(Page());
        });
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        string previous = File.ReadAllText(cache.FilePath!);
        using CancellationTokenSource cancellation = new();
        Task refresh = provider.RefreshModelsAsync(cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(original, provider.SupportedModels);
            Assert.AreEqual(previous, File.ReadAllText(cache.FilePath!));
            Assert.HasCount(2, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_AreSerializedAndWaitingRefreshCanBeCancelled()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = GoogleProvider.CreateModelCache("test-key", directory.Path);
        Seed(cache);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            int index = Interlocked.Increment(ref requests);
            if (index == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return ScriptedHttpHandler.JsonResponse(Page(Source("refresh-" + index)));
        });
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        Task first = provider.RefreshModelsAsync(CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using CancellationTokenSource cancellation = new();
            Task cancelled = provider.RefreshModelsAsync(cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Task second = provider.RefreshModelsAsync(CancellationToken.None);
            Assert.HasCount(1, handler.Requests);
            Assert.IsEmpty(provider.SupportedModels);
            release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.HasCount(2, handler.Requests);
            Assert.AreEqual("refresh-2", provider.SupportedModels.Single().Id);
            Assert.IsTrue(cache.TryLoad(out IReadOnlyList<IModelInfo> restored));
            Assert.AreEqual("refresh-2", restored.Single().Id);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public void ColdStartFailure_DisposesClientWithoutPublishingCache()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            ScriptedHttpHandler.JsonResponse(Error, HttpStatusCode.ServiceUnavailable)));
        List<TrackingHttpClient> clients = [];
        Assert.ThrowsExactly<ServerError>(() => new GoogleProvider("test-key", directory.Path, Factory(handler, clients)));
        Assert.HasCount(1, clients);
        Assert.IsTrue(clients[0].Disposed);
        Assert.IsEmpty(Directory.GetFiles(directory.Path));
    }

    private const string Error = """{"error":{"code":503,"message":"unavailable","status":"UNAVAILABLE"}}""";

    private static Client OfflineFactory() => throw new AssertFailedException("A usable cache must not create an SDK client.");

    private static Func<Client> Factory(ScriptedHttpHandler handler, List<TrackingHttpClient>? clients = null, string apiKey = "test-key") => () => new Client(
        vertexAI: false,
        apiKey: apiKey,
        httpOptions: new() { BaseUrl = "https://generativelanguage.googleapis.com", RetryOptions = new() { Attempts = 1 } },
        clientOptions: new()
        {
            HttpClientFactory = () =>
            {
                TrackingHttpClient client = new(handler);
                clients?.Add(client);
                return client;
            }
        });

    private static Model Source(string id = "unknown") => new()
    {
        Name = "models/" + id,
        DisplayName = "Cloud model",
        InputTokenLimit = 200000,
        OutputTokenLimit = 8192,
        SupportedActions = ["generateContent", "countTokens"],
        Thinking = true
    };

    private static string Page(params Model[] models) => Page(null, models);

    private static string Page(string? nextPageToken, params Model[] models)
    {
        JsonArray entries = [];
        foreach (Model model in models)
        {
            JsonObject entry = (JsonObject)JsonSerializer.SerializeToNode(model, ModelCatalogCache.JsonOptions)!;
            // The SDK maps the API's supportedGenerationMethods to Model.SupportedActions.
            entry["supportedGenerationMethods"] = entry["supportedActions"]?.DeepClone();
            entry.Remove("supportedActions");
            entries.Add(entry);
        }
        return new JsonObject { ["models"] = entries, ["nextPageToken"] = nextPageToken }.ToJsonString();
    }

    private static void Seed(ModelCatalogCache cache, params Model[] models)
        => cache.Store(JsonSerializer.SerializeToElement(models, ModelCatalogCache.JsonOptions));

    private sealed class TrackingHttpClient(ScriptedHttpHandler handler) : HttpClient(handler, disposeHandler: false)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing) this.Disposed = true;
            base.Dispose(disposing);
        }
    }
}
