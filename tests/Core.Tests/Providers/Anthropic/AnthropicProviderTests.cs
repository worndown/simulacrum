using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Anthropic;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;
using AnthropicModelInfo = Anthropic.Models.Models.ModelInfo;
using Effort = Anthropic.Models.Messages.Effort;

namespace Simulacrum.AI.Core.Tests.Providers.Anthropic;

[TestClass]
[TestCategory("Unit")]
public sealed class AnthropicProviderTests
{
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, true, false)]
    public void Conversion_MapsLimitsModalitiesAndIndependentEfforts(bool xhigh, bool max, bool canDisable)
    {
        JsonObject source = Source();
        source["capabilities"]!["effort"]!["xhigh"] = Support(xhigh);
        source["capabilities"]!["effort"]!["max"] = Support(max);
        source["capabilities"]!["thinking"]!["types"]!["disabled"] = Support(canDisable);
        IModelInfo model = Convert(source);
        Assert.AreEqual(ModelPublishers.Anthropic, model.Publisher);
        Assert.AreEqual("new-model", model.Id);
        Assert.AreEqual("Cloud model", model.Name);
        Assert.AreEqual(65536, model.MaxTokens);
        Assert.AreEqual(200000, model.ContextLength);
        Assert.AreEqual(Features.Functions, model.Features);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Pdf, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        Assert.IsNull(model.Properties);
        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.AreEqual(canDisable, model.Reasoning.CanDisable);
        Assert.AreEqual(max, model.Reasoning.MaxReasoning);
        Assert.IsFalse(model.Reasoning.MinimalReasoning);
        List<ReasoningEffort> expected = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High];
        if (canDisable)
        {
            expected.Insert(0, ReasoningEffort.None);
        }

        if (xhigh)
        {
            expected.Add(ReasoningEffort.ExtraHigh);
        }

        CollectionAssert.AreEqual(expected.ToArray(), model.Reasoning.SupportedEfforts);
        if (xhigh)
        {
            Assert.AreEqual(Effort.Xhigh, AnthropicConverter.ToMessageCreateParams([], model,
                new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } }).OutputConfig!.Effort!.Value());
        }
        else
        {
            Assert.ThrowsExactly<SimulacrumException>(() => ReasoningValidation.ResolveOptions(model,
                new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } }));
        }

        if (max)
        {
            Assert.AreEqual(Effort.Max, AnthropicConverter.ToMessageCreateParams([], model,
                new ChatOptions { ReasoningEffortOverride = "max" }).OutputConfig!.Effort!.Value());
        }
        else
        {
            Assert.ThrowsExactly<SimulacrumException>(() => ReasoningValidation.ResolveOptions(model,
                new ChatOptions { ReasoningEffortOverride = "max" }));
        }
    }

    [TestMethod]
    public void Conversion_UsesExplicitCloudFlagsAndNullableXhigh()
    {
        JsonObject source = Source(ModelRegistry.Anthropic.ClaudeHaiku55.Id);
        source["capabilities"]!["image_input"] = Support(false);
        source["capabilities"]!["pdf_input"] = Support(false);
        source["capabilities"]!["effort"]!["xhigh"] = null;
        source["capabilities"]!["thinking"]!["types"]!["disabled"] = Support(false);
        IModelInfo model = Convert(source);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(200000, model.ContextLength);
        Assert.AreEqual(65536, model.MaxTokens);
        Assert.IsFalse(model.Reasoning.CanDisable);
        Assert.DoesNotContain(ReasoningEffort.ExtraHigh, model.Reasoning.SupportedEfforts!);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Conversion_ThinkingWithoutStandardEffortsAllowsDefaults(bool effortSupported, bool max)
    {
        JsonObject source = Source();
        JsonNode effort = source["capabilities"]!["effort"]!;
        effort["supported"] = effortSupported;
        foreach (string level in new[] { "low", "medium", "high", "xhigh" })
        {
            effort[level] = Support(false);
        }

        effort["max"] = Support(max);
        IModelInfo model = Convert(source);
        Assert.IsNull(model.Reasoning.SupportedEfforts);
        Assert.IsTrue(model.Reasoning.CanDisable);
        Assert.AreEqual(effortSupported && max, model.Reasoning.MaxReasoning);
        ReasoningValidation.ResolveOptions(model, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        ReasoningValidation.ResolveOptions(model, new ChatOptions { Reasoning = new ReasoningOptions { Output = ReasoningOutput.Summary } });
        Assert.ThrowsExactly<SimulacrumException>(() => ReasoningValidation.ResolveOptions(model,
            new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low } }));
    }

    [TestMethod]
    public void Conversion_UnsupportedThinkingDoesNotAdvertiseReasoningControls()
    {
        JsonObject source = Source();
        source["capabilities"]!["thinking"]!["supported"] = false;
        Assert.AreSame(ReasoningCapabilities.None, Convert(source).Reasoning);
    }

    [TestMethod]
    [DataRow("capabilities")]
    [DataRow("max_input_tokens")]
    [DataRow("max_tokens")]
    public void Conversion_FillsOnlyMissingMetadataFromExactRegistryMatch(string missing)
    {
        IModelInfo registered = ModelRegistry.Anthropic.ClaudeHaiku55;
        JsonObject source = Source(registered.Id);
        source[missing] = null;
        IModelInfo model = Convert(source);
        Assert.AreEqual("Cloud model", model.Name);
        Assert.AreEqual(missing == "max_input_tokens" ? registered.ContextLength : 200000, model.ContextLength);
        Assert.AreEqual(missing == "max_tokens" ? registered.MaxTokens : 65536, model.MaxTokens);
        if (missing == "capabilities")
        {
            Assert.AreSame(registered.Reasoning, model.Reasoning);
        }

        source["id"] = registered.Id.ToUpperInvariant();
        Assert.IsNull(AnthropicProvider.ConvertModelInfo(Sdk(source)));
    }

    [TestMethod]
    [DataRow("capabilities")]
    [DataRow("max_input_tokens")]
    [DataRow("max_tokens")]
    public void Conversion_SkipsUnknownModelsWithMissingMetadata(string missing)
    {
        JsonObject source = Source();
        source.Remove(missing);
        Assert.IsNull(AnthropicProvider.ConvertModelInfo(Sdk(source)));
    }

    [TestMethod]
    [DataRow("max_input_tokens", 0L)]
    [DataRow("max_input_tokens", -1L)]
    [DataRow("max_tokens", 0L)]
    [DataRow("max_tokens", -1L)]
    [DataRow("max_input_tokens", 4294967297L)]
    [DataRow("max_tokens", 4294967297L)]
    public async Task InvalidLimits_PreserveCatalogAndCache(string field, long value)
    {
        JsonObject invalid = Source(ModelRegistry.Anthropic.ClaudeHaiku55.Id);
        invalid[field] = value;
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("original")), Page(Source(), invalid));
        using AnthropicProvider provider = new("test-key", directory.Path, Client(handler));
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        string file = Directory.GetFiles(directory.Path).Single();
        string previous = File.ReadAllText(file);
        if (value > int.MaxValue)
        {
            await Assert.ThrowsAsync<OverflowException>(() => provider.RefreshModelsAsync());
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider.RefreshModelsAsync());
        }

        Assert.AreSame(original, provider.SupportedModels);
        Assert.AreEqual(previous, File.ReadAllText(file));
    }

    [TestMethod]
    [DataRow("id")]
    [DataRow("display_name")]
    public void InvalidIdentity_PreventsInitialCachePublicationAndDisposesClient(string field)
    {
        JsonObject source = Source();
        source[field] = " ";
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(source));
        Assert.ThrowsExactly<ArgumentException>(() => new AnthropicProvider("test-key", directory.Path, Client(handler)));
        Assert.IsEmpty(Directory.GetFiles(directory.Path));
        Assert.IsTrue(handler.Disposed);
    }

    [TestMethod]
    public async Task Refresh_FiltersModelsPreservesPageOrderAndReplacesCatalog()
    {
        JsonObject deprecated = Source("deprecated");
        deprecated["lifecycle"] = "deprecated";
        JsonObject retired = Source("retired");
        retired["lifecycle"] = "retired";
        JsonObject old = Source(ModelRegistry.Anthropic.ClaudeHaiku55.Id);
        old["capabilities"]!["thinking"]!["types"]!["adaptive"] = Support(false);
        JsonObject noThinking = Source("no-thinking");
        noThinking["capabilities"]!["thinking"]!["supported"] = false;
        JsonObject unknown = Source("unknown");
        unknown["capabilities"] = null;
        JsonObject known = Source(ModelRegistry.Anthropic.ClaudeSonnet55.Id);
        known["capabilities"] = null;
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            Page(true, Source("first"), deprecated, retired, old),
            Page(noThinking, unknown, known, Source("last")), Page(Source("replacement")), Page());
        using AnthropicProvider provider = new("test-key", directory.Path, Client(handler));
        CollectionAssert.AreEqual(new[] { "first", known["id"]!.GetValue<string>(), "last" },
            provider.SupportedModels.Select(model => model.Id).ToArray());
        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
        Assert.AreEqual("/v1/models", handler.Requests[0].Uri!.AbsolutePath);
        StringAssert.Contains(Uri.UnescapeDataString(handler.Requests[0].Uri!.Query), "limit=1000");
        StringAssert.Contains(Uri.UnescapeDataString(handler.Requests[0].Uri!.Query), "active");
        StringAssert.Contains(Uri.UnescapeDataString(handler.Requests[1].Uri!.Query), "after_id=" + old["id"]!.GetValue<string>());
        IReadOnlyList<IModelInfo> first = provider.SupportedModels;
        await provider.RefreshModelsAsync();
        Assert.AreEqual("replacement", provider.SupportedModels.Single().Id);
        Assert.HasCount(3, first);
        await provider.RefreshModelsAsync();
        Assert.IsEmpty(provider.SupportedModels);
        using ScriptedHttpHandler offline = ScriptedHttpHandler.ForJson();
        using AnthropicProvider restored = new("test-key", directory.Path, Client(offline));
        Assert.IsEmpty(restored.SupportedModels);
        Assert.IsEmpty(offline.Requests);
    }

    [TestMethod]
    public async Task LaterPageFailure_PreservesCatalogAndCache()
    {
        int requests = 0;
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests switch
        {
            1 => ScriptedHttpHandler.JsonResponse(Page(Source("original"))),
            2 => ScriptedHttpHandler.JsonResponse(Page(true, Source("partial"))),
            _ => ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)
        }));
        using AnthropicProvider provider = new("test-key", directory.Path, Client(handler));
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        string file = Directory.GetFiles(directory.Path).Single();
        string previous = File.ReadAllText(file);
        await Assert.ThrowsAsync<AnthropicServiceUnavailableException>(() => provider.RefreshModelsAsync());
        Assert.AreSame(original, provider.SupportedModels);
        Assert.AreEqual(previous, File.ReadAllText(file));
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    public async Task LaterPageCancellation_PreservesCatalogAndCache()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1)
            {
                return ScriptedHttpHandler.JsonResponse(Page(Source("original")));
            }

            if (requests == 2)
            {
                return ScriptedHttpHandler.JsonResponse(Page(true, Source("partial")));
            }

            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse(Page());
        });
        using AnthropicProvider provider = new("test-key", directory.Path, Client(handler));
        IReadOnlyList<IModelInfo> original = provider.SupportedModels;
        string file = Directory.GetFiles(directory.Path).Single();
        string previous = File.ReadAllText(file);
        using CancellationTokenSource cancellation = new();
        Task refresh = provider.RefreshModelsAsync(cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(original, provider.SupportedModels);
            Assert.AreEqual(previous, File.ReadAllText(file));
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
        ModelCatalogCache cache = AnthropicProvider.CreateModelCache("test-key", directory.Path, Endpoint);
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
        using AnthropicProvider provider = new("test-key", directory.Path, Client(handler));
        Task first = provider.RefreshModelsAsync();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using CancellationTokenSource cancellation = new();
            Task cancelled = provider.RefreshModelsAsync(cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Task second = provider.RefreshModelsAsync();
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
    public void ColdStartFailure_PropagatesWithoutCachingRegistryAndDisposesClient()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)));
        Assert.ThrowsExactly<AnthropicServiceUnavailableException>(() => new AnthropicProvider("test-key", directory.Path, Client(handler)));
        Assert.IsEmpty(Directory.GetFiles(directory.Path));
        Assert.IsTrue(handler.Disposed);
    }

    private static IModelInfo Convert(JsonObject source)
    {
        IModelInfo? model = AnthropicProvider.ConvertModelInfo(Sdk(source));
        Assert.IsNotNull(model);
        return model;
    }

    private static AnthropicModelInfo Sdk(JsonObject source) => source.Deserialize<AnthropicModelInfo>()!;
}