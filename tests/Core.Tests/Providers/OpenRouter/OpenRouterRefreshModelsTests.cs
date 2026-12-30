using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.OpenRouter;

namespace Simulacrum.AI.Core.Tests.Providers.OpenRouter;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenRouterRefreshModelsTests
{
    private const string OriginalPage = """{"data":[{"id":"original/model","context_length":8192}]}""";

    [TestMethod]
    public async Task FullFixture_ConvertsMetadataAndPreservesVariantsAndUnsupportedEndpoints()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OpenRouterFixture.Read(), """{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);

        Assert.HasCount(100, (await provider.GetModelsAsync()).ToArray());
        Assert.HasCount(2, handler.Requests);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        Assert.AreEqual(82, models.Count(model => model.Capabilities.Chat == true));
        Assert.IsTrue(models.Any(model => model.Id.EndsWith(":batch", StringComparison.Ordinal)));
        Assert.IsTrue(models.Any(model => model.Id.EndsWith(":free", StringComparison.Ordinal)));
        Assert.IsTrue(models.Any(model => model.Id.StartsWith("~", StringComparison.Ordinal)));
        ModelInfo unsupported = models.First(model => model.Capabilities.Chat == false);
        Assert.IsEmpty(unsupported.SupportedChatProtocols!);

        ModelInfo first = (await provider.GetModelsAsync()).ToArray()[0];
        Assert.AreEqual("particle-ai/particle-1", first.Id);
        Assert.AreEqual("Particle AI: Particle-1", first.Name);
        Assert.AreEqual(1048576, first.ContextLength);
        Assert.AreEqual(131072, first.MaxOutputTokens);
        Assert.AreEqual(Modalities.Text | Modalities.Image, first.InputModality);
        Assert.AreEqual(Modalities.Text, first.OutputModality);
        Assert.IsTrue(first.Capabilities.Functions == true);
        Assert.IsTrue(first.Reasoning.CanDisable);
        Assert.IsTrue(first.Reasoning.MaxReasoning);
        Assert.IsTrue(first.Reasoning.MinimalReasoning);

        ModelInfo differingContext = (await provider.GetModelsAsync()).Single(model => model.Id == "nvidia/nemotron-3.5-super-vl");
        Assert.AreEqual(1048576, differingContext.ContextLength);
        Assert.AreEqual(235929, differingContext.MaxOutputTokens);

        ModelInfo priced = (await provider.GetModelsAsync()).Single(model => model.Id == "openai/gpt-6.1-terra-pro");
        Assert.IsFalse(priced.Reasoning.CanDisable);
    }

    [TestMethod]
    public async Task FullFixtureModels_CreateClientsIncludingUnknownEfforts()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OpenRouterFixture.Read(), """{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);

        Assert.AreEqual(17, (await provider.GetModelsAsync()).ToArray().Count(model => model.Reasoning.IsSupported == true && model.Reasoning.SupportedEfforts is null));
        foreach (ModelInfo model in (await provider.GetModelsAsync()).ToArray())
        {
            using IChatClient client = provider.GetChatClient(model);
            Assert.IsNotNull(client);
        }

        // All requests were model-list requests; constructing clients must not contact an API.
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task ModalitiesAndFeatures_IgnoreUnknownMetadata()
    {
        ModelInfo model = await ReadModelAsync("""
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

        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf | Modalities.File,
            model.InputModality);
        Assert.AreEqual(Modalities.Audio | Modalities.Image, model.OutputModality);
        Assert.IsTrue(model.Capabilities.Functions == true);
        Assert.IsNull(model.Properties);
    }

    [TestMethod]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"top_provider\":{\"max_completion_tokens\":null},\"supported_parameters\":[\"tool_choice\"]}]}")]
    [DataRow("{\"data\":[{\"id\":\"openai/gpt-6.1-terra-pro\"}]}")]
    public async Task MissingMetadata_LeavesLimitsAndCapabilitiesUnknown(string json)
    {
        ModelInfo model = await ReadModelAsync(json);

        Assert.IsNull(model.MaxOutputTokens);
        Assert.AreEqual(json.Contains("context_length", StringComparison.Ordinal) ? 8192 : (int?)null, model.ContextLength);
        Assert.IsNull(model.InputModality);
        Assert.IsNull(model.OutputModality);
        Assert.IsNull(model.Capabilities.Chat);
        Assert.IsNull(model.Capabilities.Embeddings);
        Assert.IsNull(model.SupportedChatProtocols);
        Assert.AreEqual(json.Contains("supported_parameters", StringComparison.Ordinal) ? false : (bool?)null, model.Capabilities.Functions);
        Assert.AreEqual(json.Contains("supported_parameters", StringComparison.Ordinal) ? false : (bool?)null, model.Reasoning.IsSupported);
    }

    [TestMethod]
    public async Task Reasoning_MapsSupportedEffortsAndFlags()
    {
        string json = JsonSerializer.Serialize(new
        {
            data = new[]
            {
                new
                {
                    id = "model", context_length = 8192,
                    reasoning = new
                    {
                        mandatory = false, default_enabled = false,
                        supported_efforts = new[] { "max", "xhigh", "high", "medium", "low", "minimal", "none", "unknown" }
                    }
                }
            }
        });
        ModelInfo model = await ReadModelAsync(json);

        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.IsTrue(model.Reasoning.CanDisable);
        Assert.IsTrue(model.Reasoning.MaxReasoning);
        Assert.IsTrue(model.Reasoning.MinimalReasoning);
        CollectionAssert.AreEqual(new[]
        {
            ReasoningEffort.ExtraHigh, ReasoningEffort.High, ReasoningEffort.Medium, ReasoningEffort.Low, ReasoningEffort.None
        }, model.Reasoning.SupportedEfforts?.ToArray());
    }

    [TestMethod]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"reasoning\":{\"mandatory\":true}}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"reasoning\":{}}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"supported_parameters\":[\"reasoning\"]}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"supported_parameters\":[\"reasoning_effort\"]}]}")]
    public async Task ReasoningWithoutEfforts_UsesEffortLevelStrategy(string json)
    {
        ModelInfo model = await ReadModelAsync(json);

        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.AreEqual(json.Contains("mandatory", StringComparison.Ordinal) ? false : (bool?)null, model.Reasoning.CanDisable);
        Assert.IsNull(model.Reasoning.SupportedEfforts?.ToArray());
        Assert.IsNull(model.Reasoning.MaxReasoning);
        Assert.IsNull(model.Reasoning.MinimalReasoning);
    }

    [TestMethod]
    public async Task OverrideOnlyReasoning_DoesNotAdvertiseStandardEfforts()
    {
        ModelInfo model = await ReadModelAsync("""
                                               {"data":[{"id":"model","reasoning":{"supported_efforts":["minimal","max"]}}]}
                                               """);
        Assert.IsTrue(model.Reasoning.MinimalReasoning);
        Assert.IsTrue(model.Reasoning.MaxReasoning);
        Assert.IsEmpty(model.Reasoning.SupportedEfforts!);
    }

    [TestMethod]
    public async Task Refresh_PreservesPageOrderAndReplacesCatalog()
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
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);

        IReadOnlyList<ModelInfo> firstCatalog = (await provider.GetModelsAsync()).ToArray();
        CollectionAssert.AreEqual(
            new[] { "first/model", "first/model:batch", "~provider/latest", "provider/model:free", "first/model" },
            firstCatalog.Select(model => model.Id).ToArray());

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).ToArray());
        Assert.AreEqual("original/model", (await provider.GetModelsAsync()).ToArray()[0].Id);
        Assert.HasCount(5, firstCatalog);

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).ToArray());
    }

    [TestMethod]
    public async Task LaterPageFailure_PreservesCatalog()
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests switch
        {
            1 => ScriptedHttpHandler.JsonResponse(OriginalPage),
            2 => ScriptedHttpHandler.JsonResponse("""{"data":[{"id":"new/model","context_length":8192}],"links":{"next":"models?offset=1"}}"""),
            _ => ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)
        }));
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).ToArray();

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));

        Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    [DataRow(0, 4096)]
    [DataRow(-1, 4096)]
    [DataRow(8192, 0)]
    [DataRow(8192, -1)]
    public async Task InvalidTokenLimits_PreserveCatalog(int contextLength, int maxTokens)
    {
        string json = JsonSerializer.Serialize(new
        {
            data = new[]
            {
                new { id = "valid/model", context_length = 8192, top_provider = new { max_completion_tokens = 4096 } },
                new { id = "invalid/model", context_length = contextLength, top_provider = new { max_completion_tokens = maxTokens } }
            }
        });
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalPage, json);
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).ToArray();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));

        Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
    }

    [TestMethod]
    public async Task LaterPageCancellation_PreservesCatalog()
    {
        TaskCompletionSource laterPageStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            if (++requests == 1)
            {
                return ScriptedHttpHandler.JsonResponse(OriginalPage);
            }

            if (requests == 2)
            {
                return ScriptedHttpHandler.JsonResponse("""{"data":[{"id":"new/model","context_length":8192}],"links":{"next":"models?offset=1"}}""");
            }

            laterPageStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse("""{"data":[]}""");
        });
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).ToArray();
        using CancellationTokenSource cancellation = new();
        Task pending = provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token);
        try
        {
            await laterPageStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
            Assert.HasCount(3, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [TestMethod]
    public async Task Endpoints_MapIndependentOperationsAndAdvertisedProtocols()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""
                                                                        {"data":[{"id":"image","endpoints":["/api/v1/images"]},
                                                                          {"id":"dual","endpoints":["/api/v1/responses","/api/v1/embeddings","/api/v1/messages","/api/v1/chat/completions"]},
                                                                          {"id":"rerank","endpoints":["/api/v1/rerank"]},
                                                                          {"id":"future","endpoints":["/api/alpha/extractions"]},{"id":"unknown"}]}
                                                                        """);
        using HttpClient http = new(handler);
        using OpenRouterModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        Assert.HasCount(5, models);
        Assert.IsFalse(models[0].Capabilities.Chat);
        Assert.IsEmpty(models[0].SupportedChatProtocols!);
        Assert.IsTrue(models[1].Capabilities.Chat);
        Assert.IsTrue(models[1].Capabilities.Embeddings);
        CollectionAssert.AreEqual(new[] { ChatProtocol.Responses, ChatProtocol.Messages, ChatProtocol.ChatCompletions }, models[1].SupportedChatProtocols!.ToArray());
        Assert.IsTrue(models[2].Capabilities.Reranking);
        Assert.IsFalse(models[2].Capabilities.Chat);
        Assert.IsFalse(models[3].Capabilities.Chat);
        Assert.IsNull(models[4].Capabilities.Chat);
        Assert.IsNull(models[4].ContextLength);
        Assert.IsNull(models[4].MaxOutputTokens);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"data\":null}")]
    [DataRow("{\"data\":[{\"id\":\" \"}]}")]
    [DataRow("{\"data\":[],\"links\":[]}")]
    [DataRow("{\"data\":[],\"links\":{\"next\":17}}")]
    public async Task MalformedLaterPage_PreservesSnapshotAndAllowsRetry(string json)
    {
        foreach (bool initialized in new[] { false, true })
        {
            List<string> pages = [];
            if (initialized) pages.Add(OriginalPage);
            pages.Add("""{"data":[{"id":"partial"}],"links":{"next":"models?offset=1"}}""");
            pages.Add(json);
            pages.Add("""{"data":[{"id":"recovered"}]}""");
            using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(pages.ToArray());
            using HttpClient http = new(handler);
            using OpenRouterModelProvider provider = new("test-key", http);
            IReadOnlyList<ModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
            await Assert.ThrowsAsync<JsonException>(() => provider.GetModelsAsync(refresh: initialized));
            if (initialized) Assert.AreSame(previous, await provider.GetModelsAsync());
            Assert.AreEqual("recovered", (await provider.GetModelsAsync(refresh: initialized)).Single().Id);
            if (initialized) Assert.AreEqual("original/model", previous!.Single().Id);
        }
    }

    private static async Task<ModelInfo> ReadModelAsync(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).ToArray());
        return (await provider.GetModelsAsync()).ToArray()[0];
    }
}
