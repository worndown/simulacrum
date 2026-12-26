using System.Diagnostics;
using System.Net;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Core.Tests.Providers.Google.GoogleTestSupport;

namespace Simulacrum.AI.Core.Tests.Providers.Google;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleModelProviderTests
{
    [TestMethod]
    [DataRow("models/gemini-embedding-001", 1024)]
    [DataRow("gemini-embedding-001", 4096)]
    [DataRow("models/gemini-embedding-001", null)]
    public void EmbeddingConversion_UsesExactRegistryDimensionsAndApiInputLimit(string name, int? inputTokenLimit)
    {
        IEmbeddingModelInfo registered = ModelRegistry.Google.GeminiEmbedding001;
        Model source = EmbeddingSource() with { Name = name, InputTokenLimit = inputTokenLimit };
        IEmbeddingModelInfo model = (IEmbeddingModelInfo)GoogleModelProvider.ConvertModelInfo(source)!;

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
        IModelInfo model = GoogleModelProvider.ConvertModelInfo(source)!;
        Assert.IsInstanceOfType<IEmbeddingModelInfo>(model);
        Assert.AreEqual(0, model.MaxTokens);
        Assert.AreEqual(Features.None, model.Features);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);

        // An unknown embedding must not fall through to chat when dimensions are absent.
        Assert.IsNull(GoogleModelProvider.ConvertModelInfo(source with { Name = "models/unknown", OutputTokenLimit = 8192 }));
        Assert.IsNull(GoogleModelProvider.ConvertModelInfo(source with { Name = "models/gemini-4-hydrogen", OutputTokenLimit = 8192 }));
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
        Assert.IsNull(GoogleModelProvider.ConvertModelInfo(source));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(" ")]
    public void EmbeddingConversion_MissingDisplayNameFallsBackToRequestId(string? displayName)
    {
        IModelInfo model = GoogleModelProvider.ConvertModelInfo(EmbeddingSource() with { DisplayName = displayName })!;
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
        Assert.IsNull(GoogleModelProvider.ConvertModelInfo(EmbeddingSource() with { Name = name, InputTokenLimit = 2048 }));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void EmbeddingConversion_InvalidApiInputLimitDoesNotUseRegistryFallback(int inputTokenLimit)
    {
        Assert.IsNull(GoogleModelProvider.ConvertModelInfo(EmbeddingSource() with { InputTokenLimit = inputTokenLimit }));
    }

    [TestMethod]
    [DataRow("gemini-3.8-flash")]
    [DataRow("gemini-4-hydrogen")]
    public void Conversion_UsesApiMetadataAndRegistryCapabilities(string id)
    {
        IModelInfo registered = ModelRegistry.Google.AllModels.Single(model => model.Id == id);
        IModelInfo model = GoogleModelProvider.ConvertModelInfo(Source(id))!;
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
        IModelInfo model = GoogleModelProvider.ConvertModelInfo(source)!;
        Assert.AreEqual(registered.ContextLength, model.ContextLength);
        Assert.AreEqual(registered.MaxTokens, model.MaxTokens);
        Assert.AreSame(registered.Reasoning, model.Reasoning);
        Assert.IsNull(GoogleModelProvider.ConvertModelInfo(source with { Name = source.Name!.ToUpperInvariant() }));
        Assert.AreSame(ReasoningCapabilities.None,
            GoogleModelProvider.ConvertModelInfo(source with { Thinking = false })!.Reasoning);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    [DataRow(null)]
    public void Conversion_UnknownModelsAdvertiseOnlyConfirmedThinking(bool? thinking)
    {
        IModelInfo model = GoogleModelProvider.ConvertModelInfo(Source() with { Thinking = thinking })!;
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
        Assert.IsNull(GoogleModelProvider.ConvertModelInfo(source));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(" ")]
    public void Conversion_MissingDisplayNameFallsBackToNormalizedId(string? displayName)
    {
        IModelInfo model = GoogleModelProvider.ConvertModelInfo(Source() with { DisplayName = displayName })!;
        Assert.AreEqual("unknown", model.Name);
        Assert.AreEqual("unknown", GoogleModelProvider.ConvertModelInfo(Source() with { Name = "unknown" })!.Id);
    }

    [TestMethod]
    public async Task Refresh_FiltersModelsPreservesPageOrderAndReplacesCatalog()
    {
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
        using GoogleModelProvider provider = new("test-key", Factory(handler, clients));
        Assert.IsEmpty(handler.Requests);
        Assert.IsEmpty(clients);
        await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new[] { "first", "second" }, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Select(model => model.Id).ToArray());
        CollectionAssert.AreEqual(new[] { "First embedding", "Second embedding" },
            (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().Select(model => model.Name).ToArray());
        Assert.AreEqual(1024, (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray()[0].ContextLength);
        Assert.AreEqual(2048, (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray()[1].ContextLength);
        Assert.HasCount(3, handler.Requests);
        Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
        Assert.AreEqual("/v1/models", handler.Requests[0].Uri!.AbsolutePath);
        StringAssert.Contains(handler.Requests[0].Uri!.Query, "pageSize=50");
        StringAssert.Contains(handler.Requests[1].Uri!.Query, "pageToken=next");
        StringAssert.Contains(handler.Requests[2].Uri!.Query, "pageToken=last");
        IReadOnlyList<IModelInfo> originalSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IModelInfo> original = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();
        IReadOnlyList<IModelInfo> originalEmbeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IEmbeddingModelInfo> originalEmbeddings = (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray();
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.AreEqual("replacement", (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single().Id);
        Assert.HasCount(2, original);
        Assert.IsEmpty((await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray());
        Assert.HasCount(2, originalEmbeddings);
        Assert.AreEqual("First embedding", originalEmbeddings[0].Name);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
        Assert.AreEqual("gemini-embedding-001", (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().Single().Id);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray());
        Assert.HasCount(6, handler.Requests);
        Assert.HasCount(4, clients);
        Assert.IsTrue(clients.All(client => client.Disposed));
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task InvalidEntries_AreTracedAndSkippedWithoutDiscardingValidModels()
    {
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
            using GoogleModelProvider provider = new("test-key", Factory(handler));
            await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "first", "last" }, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Select(model => model.Id).ToArray());
            Assert.AreEqual("gemini-embedding-001", (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().Single().Id);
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
    public async Task LaterPageFailure_PreservesCatalog()
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse(Page(Source("original"), EmbeddingSource()))
            : requests == 2
            ? ScriptedHttpHandler.JsonResponse(Page("next", Source("partial"), EmbeddingSource() with { InputTokenLimit = 512 }))
            : ScriptedHttpHandler.JsonResponse(Error, HttpStatusCode.ServiceUnavailable)));
        using GoogleModelProvider provider = new("test-key", Factory(handler));
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<IModelInfo> originalSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IModelInfo> original = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();
        IReadOnlyList<IModelInfo> originalEmbeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IEmbeddingModelInfo> originalEmbeddings = (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray();
        await Assert.ThrowsAsync<ServerError>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.AreSame(originalSnapshot, (await provider.GetModelsAsync()));
        Assert.AreSame(originalEmbeddingsSnapshot, (await provider.GetModelsAsync()));
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    public async Task LaterPageCancellation_PreservesCatalog()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1)
            {
                return ScriptedHttpHandler.JsonResponse(Page(Source("original"), EmbeddingSource()));
            }

            if (requests == 2)
            {
                return ScriptedHttpHandler.JsonResponse(Page("next", Source("partial"), EmbeddingSource() with { InputTokenLimit = 512 }));
            }

            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse(Page());
        });
        using GoogleModelProvider provider = new("test-key", Factory(handler));
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<IModelInfo> originalSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IModelInfo> original = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();
        IReadOnlyList<IModelInfo> originalEmbeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IEmbeddingModelInfo> originalEmbeddings = (await provider.GetModelsAsync()).OfType<IEmbeddingModelInfo>().ToArray();
        using CancellationTokenSource cancellation = new();
        Task refresh = provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(originalSnapshot, (await provider.GetModelsAsync()));
            Assert.AreSame(originalEmbeddingsSnapshot, (await provider.GetModelsAsync()));
            Assert.HasCount(3, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_AreSerializedAndWaitingRefreshCanBeCancelled()
    {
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
        using GoogleModelProvider provider = new("test-key", Factory(handler));
        Task first = provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using CancellationTokenSource cancellation = new();
            Task cancelled = provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Task second = provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
            Assert.HasCount(1, handler.Requests);
            Task<IReadOnlyList<IModelInfo>> initialRead = provider.GetModelsAsync();
            Assert.IsFalse(initialRead.IsCompleted);
            release.TrySetResult();
            await Task.WhenAll(first, second, initialRead).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.HasCount(2, handler.Requests);
            Assert.AreEqual("refresh-2", (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single().Id);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task FirstRefreshFailure_DisposesClientWithoutPublishingModels()
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            ScriptedHttpHandler.JsonResponse(Error, HttpStatusCode.ServiceUnavailable)));
        List<TrackingHttpClient> clients = [];
        using GoogleModelProvider provider = new("test-key", Factory(handler, clients));
        await Assert.ThrowsExactlyAsync<ServerError>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.HasCount(1, handler.Requests);
        Assert.HasCount(1, clients);
        Assert.IsTrue(clients[0].Disposed);
    }
}
