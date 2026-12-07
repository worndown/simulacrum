using System.Diagnostics;
using System.Net;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Core.Tests.Providers.Google.GoogleTestSupport;
using File = System.IO.File;

namespace Simulacrum.AI.Core.Tests.Providers.Google;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleProviderTests
{
    [TestMethod]
    [DataRow("models/gemini-embedding-001", 1024)]
    [DataRow("gemini-embedding-001", 4096)]
    [DataRow("models/gemini-embedding-001", null)]
    public void EmbeddingConversion_UsesExactRegistryDimensionsAndApiInputLimit(string name, int? inputTokenLimit)
    {
        IEmbeddingModelInfo registered = ModelRegistry.Google.GeminiEmbedding001;
        Model source = EmbeddingSource() with { Name = name, InputTokenLimit = inputTokenLimit };
        IEmbeddingModelInfo model = (IEmbeddingModelInfo)GoogleProvider.ConvertModelInfo(source)!;

        Assert.AreEqual(ModelPublishers.Google, model.Publisher);
        Assert.AreEqual("gemini-embedding-001", model.Id);
        Assert.AreEqual("Cloud embedding", model.Name);
        Assert.AreEqual(inputTokenLimit ?? 2048, model.ContextLength);
        Assert.AreEqual(registered.DefaultDimensions, model.DefaultDimensions);
        Assert.IsTrue(model.SupportsDimensionReduction);
        Assert.AreEqual(ModelOperations.Embeddings, model.Operations);
        Assert.AreEqual(0, model.MaxTokens);
        Assert.AreEqual(Features.None, model.Features);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Vector, model.OutputModality);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);
    }

    [TestMethod]
    public void EmbeddingConversion_TakesPrecedenceOverChatAndIgnoresChatCapabilities()
    {
        Model source = Source("gemini-embedding-001") with
        {
            SupportedActions = ["generateContent", "embedContent", "countTokens"], OutputTokenLimit = 0
        };
        IModelInfo model = GoogleProvider.ConvertModelInfo(source)!;
        Assert.IsInstanceOfType<IEmbeddingModelInfo>(model);
        Assert.AreEqual(0, model.MaxTokens);
        Assert.AreEqual(Features.None, model.Features);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);

        // An unknown embedding must not fall through to chat when dimensions are absent.
        Assert.IsNull(GoogleProvider.ConvertModelInfo(source with { Name = "models/unknown", OutputTokenLimit = 8192 }));
        Assert.IsNull(GoogleProvider.ConvertModelInfo(source with { Name = "models/gemini-4-hydrogen", OutputTokenLimit = 8192 }));
    }

    [TestMethod]
    [DataRow("generateContent")]
    [DataRow("countTokens")]
    [DataRow("EmbedContent")]
    [DataRow("embedcontent")]
    [DataRow(null)]
    public void EmbeddingConversion_RequiresExactAdvertisedAction(string? action)
    {
        Model source = EmbeddingSource() with { SupportedActions = action is null ? null : [action] };
        Assert.IsNull(GoogleProvider.ConvertModelInfo(source));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(" ")]
    public void EmbeddingConversion_MissingDisplayNameFallsBackToRequestId(string? displayName)
    {
        IModelInfo model = GoogleProvider.ConvertModelInfo(EmbeddingSource() with { DisplayName = displayName })!;
        Assert.AreEqual("gemini-embedding-001", model.Id);
        Assert.AreEqual(model.Id, model.Name);
    }

    [TestMethod]
    [DataRow("models/GEMINI-EMBEDDING-001")]
    [DataRow("models/gemini-embedding-001-preview")]
    [DataRow("models/models/gemini-embedding-001")]
    [DataRow("models/unknown-embedding")]
    [DataRow("models/gemini-embedding-001 ")]
    public void EmbeddingConversion_UnknownDimensionsAreSkippedEvenWithValidApiLimits(string name)
    {
        Assert.IsNull(GoogleProvider.ConvertModelInfo(EmbeddingSource() with { Name = name, InputTokenLimit = 2048 }));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void EmbeddingConversion_InvalidApiInputLimitDoesNotUseRegistryFallback(int inputTokenLimit)
    {
        Assert.IsNull(GoogleProvider.ConvertModelInfo(EmbeddingSource() with { InputTokenLimit = inputTokenLimit }));
    }

    [TestMethod]
    [DataRow("gemini-3.8-flash")]
    [DataRow("gemini-4-hydrogen")]
    public void Conversion_UsesApiMetadataAndRegistryCapabilities(string id)
    {
        IModelInfo registered = ModelRegistry.Google.AllModels.Single(model => model.Id == id);
        IModelInfo model = GoogleProvider.ConvertModelInfo(Source(id))!;
        Assert.AreEqual(ModelPublishers.Google, model.Publisher);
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
        ReasoningValidation.ResolveOptions(model, new ChatOptions());
        Assert.ThrowsExactly<SimulacrumException>(() => ReasoningValidation.ResolveOptions(model,
            new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low } }));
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
                Source("no-actions") with { SupportedActions = null },
                EmbeddingSource() with { InputTokenLimit = 1024, DisplayName = "First embedding" }),
            Page("last", EmbeddingSource("unknown-embedding"), Source("unknown-dual-action") with
            {
                SupportedActions = ["embedContent", "generateContent"]
            }),
            Page(Source("second") with { Name = "second" }, EmbeddingSource() with
            {
                Name = "gemini-embedding-001", DisplayName = "Second embedding",
                SupportedActions = ["generateContent", "embedContent"]
            }),
            Page(Source("replacement")), Page(EmbeddingSource()), Page());
        List<TrackingHttpClient> clients = [];
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler, clients));
        CollectionAssert.AreEqual(new[] { "first", "second" }, provider.SupportedModels.Select(model => model.Id).ToArray());
        CollectionAssert.AreEqual(new[] { "First embedding", "Second embedding" },
            provider.SupportedEmbeddingModels.Select(model => model.Name).ToArray());
        Assert.AreEqual(1024, provider.SupportedEmbeddingModels[0].ContextLength);
        Assert.AreEqual(2048, provider.SupportedEmbeddingModels[1].ContextLength);
        Assert.HasCount(3, handler.Requests);
        Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
        Assert.AreEqual("/v1/models", handler.Requests[0].Uri!.AbsolutePath);
        StringAssert.Contains(handler.Requests[0].Uri!.Query, "pageSize=50");
        StringAssert.Contains(handler.Requests[1].Uri!.Query, "pageToken=next");
        StringAssert.Contains(handler.Requests[2].Uri!.Query, "pageToken=last");
        using (GoogleProvider warm = new("test-key", directory.Path, OfflineFactory))
        {
            CollectionAssert.AreEqual(provider.SupportedModels.Select(model => model.Id).ToArray(),
                warm.SupportedModels.Select(model => model.Id).ToArray());
            CollectionAssert.AreEqual(provider.SupportedEmbeddingModels.Select(model => model.Name).ToArray(),
                warm.SupportedEmbeddingModels.Select(model => model.Name).ToArray());
            CollectionAssert.AreEqual(provider.SupportedEmbeddingModels.Select(model => model.ContextLength).ToArray(),
                warm.SupportedEmbeddingModels.Select(model => model.ContextLength).ToArray());
        }

        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> originalEmbeddings = provider.SupportedEmbeddingModels;
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.AreEqual("replacement", provider.SupportedModels.Single().Id);
        Assert.HasCount(2, original);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        Assert.HasCount(2, originalEmbeddings);
        Assert.AreEqual("First embedding", originalEmbeddings[0].Name);
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.AreEqual("gemini-embedding-001", provider.SupportedEmbeddingModels.Single().Id);
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        using GoogleProvider restored = new("test-key", directory.Path, OfflineFactory);
        Assert.IsEmpty(restored.SupportedModels);
        Assert.IsEmpty(restored.SupportedEmbeddingModels);
        Assert.HasCount(6, handler.Requests);
        Assert.HasCount(4, clients);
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
            Source() with { Name = null }, Source("last"),
            EmbeddingSource("unknown-embedding"), EmbeddingSource() with { InputTokenLimit = 0 },
            EmbeddingSource() with { InputTokenLimit = -1 }, EmbeddingSource() with { Name = "models/ " },
            EmbeddingSource() with { Name = null }, EmbeddingSource()));
        using StringWriter warnings = new();
        using TextWriterTraceListener listener = new(warnings);
        Trace.Listeners.Add(listener);
        try
        {
            using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
            CollectionAssert.AreEqual(new[] { "first", "last" }, provider.SupportedModels.Select(model => model.Id).ToArray());
            Assert.AreEqual("gemini-embedding-001", provider.SupportedEmbeddingModels.Single().Id);
            StringAssert.Contains(warnings.ToString(), "Skipping Google model 'models/zero-output'");
            StringAssert.Contains(warnings.ToString(), "Skipping Google model 'models/negative-input'");
            StringAssert.Contains(warnings.ToString(), "Missing model ID.");
            StringAssert.Contains(warnings.ToString(), "Skipping Google embedding model 'unknown-embedding': missing registered dimensions.");
            StringAssert.Contains(warnings.ToString(), "Skipping Google model 'models/gemini-embedding-001'");
            StringAssert.Contains(warnings.ToString(), "contextLength");
            Assert.DoesNotContain("test-key", warnings.ToString());
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    [TestMethod]
    public async Task LaterPageFailure_PreservesCatalogAndCache()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = GoogleProvider.CreateModelCache("test-key", directory.Path);
        Seed(cache, Source("original"), EmbeddingSource());
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse(Page("next", Source("partial"), EmbeddingSource() with { InputTokenLimit = 512 }))
            : ScriptedHttpHandler.JsonResponse(Error, HttpStatusCode.ServiceUnavailable)));
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> originalEmbeddings = provider.SupportedEmbeddingModels;
        string previous = File.ReadAllText(cache.FilePath!);
        await Assert.ThrowsAsync<ServerError>(() => provider.RefreshModelsAsync(CancellationToken.None));
        Assert.AreSame(original, provider.SupportedModels);
        Assert.AreSame(originalEmbeddings, provider.SupportedEmbeddingModels);
        Assert.AreEqual(previous, File.ReadAllText(cache.FilePath!));
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task LaterPageCancellation_PreservesCatalogAndCache()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = GoogleProvider.CreateModelCache("test-key", directory.Path);
        Seed(cache, Source("original"), EmbeddingSource());
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1)
            {
                return ScriptedHttpHandler.JsonResponse(Page("next", Source("partial"), EmbeddingSource() with { InputTokenLimit = 512 }));
            }

            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse(Page());
        });
        using GoogleProvider provider = new("test-key", directory.Path, Factory(handler));
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> originalEmbeddings = provider.SupportedEmbeddingModels;
        string previous = File.ReadAllText(cache.FilePath!);
        using CancellationTokenSource cancellation = new();
        Task refresh = provider.RefreshModelsAsync(cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(original, provider.SupportedModels);
            Assert.AreSame(originalEmbeddings, provider.SupportedEmbeddingModels);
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
}
