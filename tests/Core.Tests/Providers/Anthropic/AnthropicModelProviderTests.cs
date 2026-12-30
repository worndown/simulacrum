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
public sealed class AnthropicModelProviderTests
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
        ModelInfo model = Convert(source);
        Assert.AreEqual(ModelPublishers.Anthropic, model.Publisher);
        Assert.AreEqual("new-model", model.Id);
        Assert.AreEqual("Cloud model", model.Name);
        Assert.AreEqual(65536, model.MaxOutputTokens);
        Assert.AreEqual(200000, model.ContextLength);
        Assert.IsTrue(model.Capabilities.Functions == true);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Pdf, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        Assert.IsNull(model.Properties);
        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.AreEqual(canDisable, model.Reasoning.CanDisable);
        Assert.AreEqual(max, model.Reasoning.MaxReasoning);
        Assert.IsNull(model.Reasoning.MinimalReasoning);
        List<ReasoningEffort> expected = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High];
        if (canDisable)
        {
            expected.Insert(0, ReasoningEffort.None);
        }

        if (xhigh)
        {
            expected.Add(ReasoningEffort.ExtraHigh);
        }

        CollectionAssert.AreEqual(expected.ToArray(), model.Reasoning.SupportedEfforts?.ToArray());
        if (xhigh)
        {
            Assert.AreEqual(Effort.Xhigh, AnthropicConverter.ToMessageCreateParams([], model,
                new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } }).OutputConfig!.Effort!.Value());
        }
        else
        {
            Assert.ThrowsExactly<NotSupportedException>(() => ReasoningValidation.ResolveOptions(model,
                new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } }));
        }

        if (max)
        {
            Assert.AreEqual(Effort.Max, AnthropicConverter.ToMessageCreateParams([], model,
                new ChatOptions { MaxOutputTokens = 2048, ReasoningEffortOverride = "max" }).OutputConfig!.Effort!.Value());
        }
        else
        {
            Assert.ThrowsExactly<NotSupportedException>(() => ReasoningValidation.ResolveOptions(model,
                new ChatOptions { MaxOutputTokens = 2048, ReasoningEffortOverride = "max" }));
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
        ModelInfo model = Convert(source);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(200000, model.ContextLength);
        Assert.AreEqual(65536, model.MaxOutputTokens);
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
        ModelInfo model = Convert(source);
        CollectionAssert.AreEqual(new[] { ReasoningEffort.None }, model.Reasoning.SupportedEfforts!.ToArray());
        Assert.IsTrue(model.Reasoning.CanDisable);
        Assert.AreEqual(effortSupported && max, model.Reasoning.MaxReasoning);
        ReasoningValidation.ResolveOptions(model, new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        ReasoningValidation.ResolveOptions(model, new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Output = ReasoningOutput.Summary } });
        Assert.ThrowsExactly<NotSupportedException>(() => ReasoningValidation.ResolveOptions(model,
            new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low } }));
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
    public void Conversion_PreservesMissingMetadataForKnownAndUnknownIds(string missing)
    {
        foreach (string id in new[] { "new-model", ModelRegistry.Anthropic.ClaudeHaiku55.Id })
        {
            JsonObject source = Source(id);
            source.Remove(missing);
            ModelInfo model = Convert(source);
            Assert.AreEqual(id, model.Id);
            Assert.IsTrue(model.Capabilities.Chat);
            Assert.AreEqual(missing == "max_input_tokens" ? null : (int?)200000, model.ContextLength);
            Assert.AreEqual(missing == "max_tokens" ? null : (int?)65536, model.MaxOutputTokens);
            if (missing == "capabilities")
            {
                Assert.IsNull(model.Reasoning.IsSupported);
                Assert.IsNull(model.Reasoning.CanDisable);
                Assert.IsNull(model.Reasoning.SupportedEfforts);
                Assert.AreEqual(Modalities.Text, model.InputModality);
            }
        }
    }

    [TestMethod]
    public void Conversion_PartialCapabilitiesDoNotRequireThinkingOrLimits()
    {
        ModelInfo model = Convert(JsonNode.Parse("""
                                                {"id":"partial","capabilities":{"image_input":{"supported":true}}}
                                                """)!.AsObject());
        Assert.AreEqual("partial", model.Name);
        Assert.AreEqual(Modalities.Text | Modalities.Image, model.InputModality);
        Assert.IsTrue(model.Capabilities.Chat);
        Assert.IsNull(model.Reasoning.IsSupported);
        Assert.IsNull(model.ContextLength);
        Assert.IsNull(model.MaxOutputTokens);
    }

    [TestMethod]
    public void Conversion_PartialEffortEvidenceDoesNotRequireAnOverallSupportFlag()
    {
        ModelInfo model = Convert(JsonNode.Parse("""
                                                {"id":"partial","capabilities":{"thinking":{"supported":true},
                                                  "effort":{"low":{"supported":true},"max":{"supported":true}}}}
                                                """)!.AsObject());
        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.IsTrue(model.Reasoning.MaxReasoning);
        CollectionAssert.AreEqual(new[] { ReasoningEffort.Low }, model.Reasoning.SupportedEfforts!.ToArray());
        Assert.IsNull(model.Reasoning.CanDisable);
    }

    [TestMethod]
    public void Conversion_MalformedEffortMetadataFailsEvenWithoutThinkingSupport()
    {
        JsonObject source = Source();
        source["capabilities"]!["thinking"]!["supported"] = false;
        source["capabilities"]!["effort"] = "invalid";
        Assert.ThrowsExactly<JsonException>(() => Convert(source));
    }

    [TestMethod]
    [DataRow("max_input_tokens", 0L)]
    [DataRow("max_input_tokens", -1L)]
    [DataRow("max_tokens", 0L)]
    [DataRow("max_tokens", -1L)]
    [DataRow("max_input_tokens", 4294967297L)]
    [DataRow("max_tokens", 4294967297L)]
    public async Task InvalidLimits_PreserveCatalog(string field, long value)
    {
        JsonObject invalid = Source(ModelRegistry.Anthropic.ClaudeHaiku55.Id);
        invalid[field] = value;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(Source("original")), Page(Source(), invalid));
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        await provider.GetModelsAsync();
        IReadOnlyList<ModelInfo> originalSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> original = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        if (value > int.MaxValue)
        {
            await Assert.ThrowsAsync<OverflowException>(() => provider.GetModelsAsync(refresh: true));
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider.GetModelsAsync(refresh: true));
        }

        Assert.AreSame(originalSnapshot, (await provider.GetModelsAsync()));
    }

    [TestMethod]
    [DataRow("id")]
    public async Task InvalidIdentity_PreventsInitialPublication(string field)
    {
        JsonObject source = Source();
        source[field] = " ";
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page(source), Page(Source("recovered")));
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.AreEqual("recovered", (await provider.GetModelsAsync()).Single().Id);
        Assert.HasCount(2, handler.Requests);
        Assert.IsFalse(handler.Disposed);
        provider.Dispose();
        Assert.IsTrue(handler.Disposed);
    }

    [TestMethod]
    public async Task Refresh_KeepsActiveModelsRegardlessOfThinkingAndPreservesPageOrder()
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
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            Page(true, Source("first"), deprecated, retired, old),
            Page(noThinking, unknown, known, Source("last")), Page(Source("replacement")), Page());
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "first", old["id"]!.GetValue<string>(), "no-thinking", "unknown", known["id"]!.GetValue<string>(), "last" },
            (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Select(model => model.Id).ToArray());
        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual(HttpMethod.Get, handler.Requests[0].Method);
        Assert.AreEqual("/v1/models", handler.Requests[0].Uri!.AbsolutePath);
        StringAssert.Contains(Uri.UnescapeDataString(handler.Requests[0].Uri!.Query), "limit=1000");
        StringAssert.Contains(Uri.UnescapeDataString(handler.Requests[0].Uri!.Query), "active");
        StringAssert.Contains(Uri.UnescapeDataString(handler.Requests[1].Uri!.Query), "after_id=" + old["id"]!.GetValue<string>());
        IReadOnlyList<ModelInfo> first = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        await provider.GetModelsAsync(refresh: true);
        Assert.AreEqual("replacement", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);
        Assert.HasCount(6, first);
        await provider.GetModelsAsync(refresh: true);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
    }

    [TestMethod]
    public async Task LaterPageFailure_PreservesCatalog()
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests switch
        {
            1 => ScriptedHttpHandler.JsonResponse(Page(Source("original"))),
            2 => ScriptedHttpHandler.JsonResponse(Page(true, Source("partial"))),
            _ => ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)
        }));
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> originalSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> original = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        await Assert.ThrowsAsync<AnthropicServiceUnavailableException>(() => provider.GetModelsAsync(refresh: true));
        Assert.AreSame(originalSnapshot, (await provider.GetModelsAsync()));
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
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> originalSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> original = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        using CancellationTokenSource cancellation = new();
        Task refresh = provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(originalSnapshot, (await provider.GetModelsAsync()));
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
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        Task first = provider.GetModelsAsync(refresh: true);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using CancellationTokenSource cancellation = new();
            Task cancelled = provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Task second = provider.GetModelsAsync(refresh: true);
            Assert.HasCount(1, handler.Requests);
            Task<IReadOnlyList<ModelInfo>> initialRead = provider.GetModelsAsync();
            Assert.IsFalse(initialRead.IsCompleted);
            release.TrySetResult();
            await Task.WhenAll(first, second, initialRead).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.HasCount(2, handler.Requests);
            Assert.AreEqual("refresh-2", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task FirstRefreshFailure_LeavesClientAvailableForRetry()
    {
        JsonObject model = Source("available");
        model["future_field"] = "unknown";
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)
            : ScriptedHttpHandler.JsonResponse(Page(model))));
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        await Assert.ThrowsExactlyAsync<AnthropicServiceUnavailableException>(() => provider.GetModelsAsync(refresh: true));
        Assert.HasCount(1, handler.Requests);
        Assert.IsFalse(handler.Disposed);

        await provider.GetModelsAsync();
        Assert.AreEqual("available", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);
        provider.Dispose();
        Assert.IsTrue(handler.Disposed);
    }

    public static IEnumerable<object[]> MalformedPages =>
        from initialized in new[] { false, true }
        from json in new[]
        {
            "{", "null", "{}", "{\"data\":null,\"has_more\":false}",
            "{\"data\":{},\"has_more\":false}", "{\"data\":[],\"has_more\":\"false\"}",
            "{\"data\":[null],\"has_more\":false}", "{\"data\":[{\"id\":\" \"}],\"has_more\":false}",
            "{\"data\":[],\"has_more\":true}", "{\"data\":[],\"has_more\":true,\"last_id\":\" \"}",
            "{\"data\":[{\"id\":\"model\",\"capabilities\":{\"thinking\":{\"supported\":17}}}],\"has_more\":false}"
        }
        select new object[] { initialized, json };

    [TestMethod]
    [DynamicData(nameof(MalformedPages))]
    public async Task MalformedLaterPage_PreservesSnapshotAndAllowsRetry(bool initialized, string json)
    {
        List<string> pages = [];
        if (initialized) pages.Add(Page(Source("original")));
        pages.Add(Page(true, Source("partial")));
        pages.Add(json);
        pages.Add(Page(Source("recovered")));
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(pages.ToArray());
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        IReadOnlyList<ModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        await Assert.ThrowsAsync<Exception>(() => provider.GetModelsAsync(refresh: initialized));
        if (initialized) Assert.AreSame(previous, await provider.GetModelsAsync());
        Assert.AreEqual("recovered", (await provider.GetModelsAsync(refresh: initialized)).Single().Id);
        if (initialized) Assert.AreEqual("original", previous!.Single().Id);
    }

    [TestMethod]
    public async Task Discovery_PreservesDuplicateIdsAndRejectsRepeatedPaginationIds()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            Page(Source("same"), Source("same")), Page(true, Source("next")), Page(true, Source("next")));
        using AnthropicModelProvider provider = new("test-key", Client(handler));
        IReadOnlyList<ModelInfo> original = await provider.GetModelsAsync();
        Assert.HasCount(2, original);
        Assert.AreNotSame(original[0], original[1]);
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelsAsync(refresh: true));
        Assert.AreSame(original, await provider.GetModelsAsync());
        Assert.HasCount(3, handler.Requests);
    }

    private static ModelInfo Convert(JsonObject source)
    {
        ModelInfo? model = AnthropicModelProvider.ConvertModelInfo(Sdk(source));
        Assert.IsNotNull(model);
        return model;
    }

    private static AnthropicModelInfo Sdk(JsonObject source) => source.Deserialize<AnthropicModelInfo>()!;
}
