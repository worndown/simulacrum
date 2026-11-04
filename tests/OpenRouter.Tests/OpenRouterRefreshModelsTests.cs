using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Providers;
using Simulacrum.AI.Tests.Utilities;

namespace OpenRouter.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenRouterRefreshModelsTests
{
    private const string OriginalPage = """{"data":[{"id":"original/model","context_length":8192}]}""";

    [TestMethod]
    public void FullFixtureConvertsMetadataAndExcludesModelAliases()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OpenRouterFixture.Read(), """{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);

        Assert.HasCount(71, provider.SupportedModels);
        Assert.HasCount(2, handler.Requests);
        Assert.IsTrue(provider.SupportedModels.All(model => model is ModelInfo && model.Provider == Provider.OpenRouter));
        Assert.IsTrue(provider.SupportedModels.All(model => !model.Id.EndsWith(":batch", StringComparison.Ordinal)));
        Assert.IsTrue(provider.SupportedModels.All(model => !model.Id.EndsWith(":free", StringComparison.Ordinal)));
        Assert.IsTrue(provider.SupportedModels.All(model => !model.Id.StartsWith("~", StringComparison.Ordinal)));
        Assert.IsTrue(provider.SupportedModels.All(model => model.Properties is null));

        IModelInfo first = provider.SupportedModels[0];
        Assert.AreEqual("particle-ai/particle-1", first.Id);
        Assert.AreEqual("Particle AI: Particle-1", first.Name);
        Assert.AreEqual(1048576, first.ContextLength);
        Assert.AreEqual(131072, first.MaxTokens);
        Assert.AreEqual("Other", first.Tokenizer);
        Assert.AreEqual(Modalities.Text | Modalities.Image, first.InputModality);
        Assert.AreEqual(Modalities.Text, first.OutputModality);
        Assert.AreEqual(Features.Functions, first.Features);
        Assert.AreEqual(0.05f, first.Pricing!.Input);
        Assert.AreEqual(0.5f, first.Pricing.Output);
        Assert.AreEqual(0.003f, first.Pricing.InputCacheRead);
        Assert.IsTrue(first.Reasoning.CanDisable);
        Assert.IsTrue(first.Reasoning.MaxReasoning);
        Assert.IsTrue(first.Reasoning.MinimalReasoning);

        IModelInfo differingContext = provider.SupportedModels.Single(model => model.Id == "nvidia/nemotron-3.5-super-vl");
        Assert.AreEqual(1048576, differingContext.ContextLength);
        Assert.AreEqual(235929, differingContext.MaxTokens);

        IModelInfo priced = provider.SupportedModels.Single(model => model.Id == "openai/gpt-6.1-terra-pro");
        Assert.AreEqual(1f, priced.Pricing!.Input);
        Assert.AreEqual(5f, priced.Pricing.Output);
        Assert.AreEqual(1.25f, priced.Pricing.InputCacheWrite);
        Assert.AreEqual(0.01f, priced.Pricing.WebSearch);
        Assert.IsFalse(priced.Reasoning.CanDisable);
    }

    [TestMethod]
    public void FullFixtureModelsCanConstructClientsIncludingUnknownEfforts()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OpenRouterFixture.Read(), """{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);

        Assert.AreEqual(14, provider.SupportedModels.Count(model => model.Reasoning.IsSupported && model.Reasoning.SupportedEfforts is null));
        foreach (IModelInfo model in provider.SupportedModels)
        {
            using IChatClient client = provider.GetChatClient(model);
            Assert.IsNotNull(client);
        }
        // All requests were model-list requests; constructing clients must not contact an API.
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task ModalitiesAndFeaturesIgnoreUnknownMetadata()
    {
        IModelInfo model = await ReadModelAsync("""
            {"data":[{
              "id":"provider/model", "name":"Model", "context_length":8192,
              "canonical_slug":"ignored", "description":"ignored", "created":123,
              "architecture":{
                "tokenizer":"FutureTokenizer", "modality":"ignored",
                "input_modalities":["text","image","audio","video","pdf","file","hologram","image"],
                "output_modalities":["audio","image","hologram"]
              },
              "supported_parameters":["tools","tool_choice","future_parameter"],
              "future_model":{"value":true}
            }]}
            """);

        Assert.AreEqual("FutureTokenizer", model.Tokenizer);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf | Modalities.File,
            model.InputModality);
        Assert.AreEqual(Modalities.Audio | Modalities.Image, model.OutputModality);
        Assert.AreEqual(Features.Functions, model.Features);
        Assert.IsNull(model.Properties);
    }

    [TestMethod]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"top_provider\":{\"max_completion_tokens\":null},\"supported_parameters\":[\"tool_choice\"]}]}")]
    public async Task MissingMetadataUsesAgreedDefaults(string json)
    {
        IModelInfo model = await ReadModelAsync(json);

        Assert.AreEqual(8192, model.MaxTokens);
        Assert.AreEqual(8192, model.ContextLength);
        Assert.AreEqual(string.Empty, model.Tokenizer);
        Assert.AreEqual((Modalities)0, model.InputModality);
        Assert.AreEqual((Modalities)0, model.OutputModality);
        Assert.AreEqual(Features.None, model.Features);
        Assert.IsNull(model.Pricing);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);
    }

    [TestMethod]
    public async Task PricingUsesInvariantCultureAndCorrectUnits()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            IModelInfo model = await ReadModelAsync("""
                {"data":[{"id":"model","context_length":8192,"pricing":{
                  "prompt":"5e-8", "completion":"0.0000005",
                  "input_cache_read":"3e-9", "input_cache_write":"0.00000125",
                  "web_search":"0.01", "image":"9", "input_cache_write_1h":"9",
                  "overrides":[{"prompt":"9","completion":"9"}]
                }}]}
                """);

            Assert.AreEqual(0.05f, model.Pricing!.Input);
            Assert.AreEqual(0.5f, model.Pricing.Output);
            Assert.AreEqual(0.003f, model.Pricing.InputCacheRead);
            Assert.AreEqual(1.25f, model.Pricing.InputCacheWrite);
            Assert.AreEqual(0.01f, model.Pricing.WebSearch);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("invalid")]
    [DataRow("NaN")]
    [DataRow("Infinity")]
    [DataRow("1e100")]
    public async Task UnavailablePricesStayNullAndFreePricesStayZero(string? value)
    {
        string json = JsonSerializer.Serialize(new
        {
            data = new[] { new { id = "model", context_length = 8192, pricing = new { prompt = value, completion = "0" } } }
        });
        IModelInfo model = await ReadModelAsync(json);

        Assert.IsNull(model.Pricing!.Input);
        Assert.AreEqual(0f, model.Pricing.Output);
        Assert.IsNull(model.Pricing.InputCacheRead);
        Assert.IsNull(model.Pricing.InputCacheWrite);
        Assert.IsNull(model.Pricing.WebSearch);
    }

    [TestMethod]
    [DataRow("none", ReasoningEffort.None)]
    [DataRow("minimal", ReasoningEffort.Low)]
    [DataRow("low", ReasoningEffort.Low)]
    [DataRow("medium", ReasoningEffort.Medium)]
    [DataRow("high", ReasoningEffort.High)]
    [DataRow("xhigh", ReasoningEffort.ExtraHigh)]
    [DataRow("max", ReasoningEffort.ExtraHigh)]
    [DataRow("unknown", ReasoningEffort.Medium)]
    [DataRow(null, ReasoningEffort.Medium)]
    public async Task ReasoningMapsLevelsAndDefaults(string? defaultEffort, ReasoningEffort expectedDefault)
    {
        string json = JsonSerializer.Serialize(new
        {
            data = new[] { new {
                id = "model", context_length = 8192,
                reasoning = new {
                    mandatory = false, default_enabled = false,
                    supported_efforts = new[] { "max", "xhigh", "high", "medium", "low", "minimal", "none", "unknown" },
                    default_effort = defaultEffort
                }
            } }
        });
        IModelInfo model = await ReadModelAsync(json);

        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.IsTrue(model.Reasoning.CanDisable);
        Assert.IsTrue(model.Reasoning.MaxReasoning);
        Assert.IsTrue(model.Reasoning.MinimalReasoning);
        CollectionAssert.AreEqual(new[]
        {
            ReasoningEffort.ExtraHigh, ReasoningEffort.High, ReasoningEffort.Medium, ReasoningEffort.Low, ReasoningEffort.None
        }, model.Reasoning.SupportedEfforts);
    }

    [TestMethod]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"reasoning\":{\"mandatory\":true}}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"reasoning\":{}}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"supported_parameters\":[\"reasoning\"]}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"supported_parameters\":[\"reasoning_effort\"]}]}")]
    public async Task ReasoningWithoutEffortsUsesEffortLevelStrategy(string json)
    {
        IModelInfo model = await ReadModelAsync(json);

        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.IsFalse(model.Reasoning.CanDisable);
        Assert.IsNull(model.Reasoning.SupportedEfforts);
        Assert.IsFalse(model.Reasoning.MaxReasoning);
        Assert.IsFalse(model.Reasoning.MinimalReasoning);
    }

    [TestMethod]
    public async Task RefreshPreservesPageOrderAndReplacesPreviousCatalog()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            """
            {"data":[{"id":"first/model","context_length":8192},{"id":"first/model:batch"}],
             "links":{"next":"models?offset=2"}}
            """,
            """
            {"data":[{"id":"~provider/latest","context_length":8192},
                     {"id":"provider/model:free","context_length":8192},
                     {"id":"first/model","context_length":8192}]}
            """,
            OriginalPage, """{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);

        IReadOnlyList<IModelInfo> firstCatalog = provider.SupportedModels;
        CollectionAssert.AreEqual(
            new[] { "first/model", "first/model" },
            firstCatalog.Select(model => model.Id).ToArray());

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.HasCount(1, provider.SupportedModels);
        Assert.AreEqual("original/model", provider.SupportedModels[0].Id);
        Assert.HasCount(2, firstCatalog);

        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    public async Task LaterPageFailurePreservesPreviousCatalog()
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests switch
        {
            1 => ScriptedHttpHandler.JsonResponse(OriginalPage),
            2 => ScriptedHttpHandler.JsonResponse("""{"data":[{"id":"new/model","context_length":8192}],"links":{"next":"models?offset=1"}}"""),
            _ => ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)
        }));
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.RefreshModelsAsync(CancellationToken.None));

        Assert.AreSame(previous, provider.SupportedModels);
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    [DataRow(0, 4096)]
    [DataRow(-1, 4096)]
    [DataRow(8192, 0)]
    [DataRow(8192, -1)]
    public async Task InvalidTokenLimitsPreservePreviousCatalog(int contextLength, int maxTokens)
    {
        string json = JsonSerializer.Serialize(new
        {
            data = new[] {
                new { id = "valid/model", context_length = 8192, top_provider = new { max_completion_tokens = 4096 } },
                new { id = "invalid/model", context_length = contextLength, top_provider = new { max_completion_tokens = maxTokens } }
            }
        });
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalPage, json);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider.RefreshModelsAsync(CancellationToken.None));

        Assert.AreSame(previous, provider.SupportedModels);
    }

    [TestMethod]
    public async Task CancellationDuringLaterPagePreservesPreviousCatalog()
    {
        TaskCompletionSource laterPageStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1)
                return ScriptedHttpHandler.JsonResponse(OriginalPage);
            if (requests == 2)
                return ScriptedHttpHandler.JsonResponse("""{"data":[{"id":"new/model","context_length":8192}],"links":{"next":"models?offset=1"}}""");
            laterPageStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse("""{"data":[]}""");
        });
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        using CancellationTokenSource cancellation = new();
        Task pending = provider.RefreshModelsAsync(cancellation.Token);
        try
        {
            await laterPageStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(previous, provider.SupportedModels);
            Assert.HasCount(3, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    private static Task<IModelInfo> ReadModelAsync(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient httpClient = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", httpClient, cache.Path);
        Assert.HasCount(1, provider.SupportedModels);
        return Task.FromResult(provider.SupportedModels[0]);
    }
}
