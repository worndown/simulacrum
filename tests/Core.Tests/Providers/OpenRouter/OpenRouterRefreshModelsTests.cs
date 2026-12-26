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
    public async Task FullFixture_ConvertsMetadataAndExcludesAliases()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OpenRouterFixture.Read(), """{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);

        Assert.HasCount(71, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
        Assert.HasCount(2, handler.Requests);
        Assert.IsTrue((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).All(model => model is ModelInfo && !string.IsNullOrWhiteSpace(model.Publisher)));
        Assert.IsTrue((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).All(model => !model.Id.EndsWith(":batch", StringComparison.Ordinal)));
        Assert.IsTrue((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).All(model => !model.Id.EndsWith(":free", StringComparison.Ordinal)));
        Assert.IsTrue((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).All(model => !model.Id.StartsWith("~", StringComparison.Ordinal)));
        Assert.IsTrue((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).All(model => model.Properties is null));

        IModelInfo first = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray()[0];
        Assert.AreEqual("particle-ai/particle-1", first.Id);
        Assert.AreEqual("Particle AI: Particle-1", first.Name);
        Assert.AreEqual(1048576, first.ContextLength);
        Assert.AreEqual(131072, first.MaxTokens);
        Assert.AreEqual(Modalities.Text | Modalities.Image, first.InputModality);
        Assert.AreEqual(Modalities.Text, first.OutputModality);
        Assert.AreEqual(Features.Functions, first.Features);
        Assert.IsTrue(first.Reasoning.CanDisable);
        Assert.IsTrue(first.Reasoning.MaxReasoning);
        Assert.IsTrue(first.Reasoning.MinimalReasoning);

        IModelInfo differingContext = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(model => model.Id == "nvidia/nemotron-3.5-super-vl");
        Assert.AreEqual(1048576, differingContext.ContextLength);
        Assert.AreEqual(235929, differingContext.MaxTokens);

        IModelInfo priced = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(model => model.Id == "openai/gpt-6.1-terra-pro");
        Assert.IsFalse(priced.Reasoning.CanDisable);
    }

    [TestMethod]
    public async Task FullFixtureModels_CreateClientsIncludingUnknownEfforts()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OpenRouterFixture.Read(), """{"data":[]}""");
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);

        Assert.AreEqual(14, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray().Count(model => model.Reasoning.IsSupported && model.Reasoning.SupportedEfforts is null));
        foreach (IModelInfo model in (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray())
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

        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf | Modalities.File,
            model.InputModality);
        Assert.AreEqual(Modalities.Audio | Modalities.Image, model.OutputModality);
        Assert.AreEqual(Features.Functions, model.Features);
        Assert.IsNull(model.Properties);
    }

    [TestMethod]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_length\":8192,\"top_provider\":{\"max_completion_tokens\":null},\"supported_parameters\":[\"tool_choice\"]}]}")]
    public async Task MissingMetadata_UsesAgreedDefaults(string json)
    {
        IModelInfo model = await ReadModelAsync(json);

        Assert.AreEqual(8192, model.MaxTokens);
        Assert.AreEqual(8192, model.ContextLength);
        Assert.AreEqual((Modalities)0, model.InputModality);
        Assert.AreEqual((Modalities)0, model.OutputModality);
        Assert.AreEqual(Features.None, model.Features);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);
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
    public async Task ReasoningWithoutEfforts_UsesEffortLevelStrategy(string json)
    {
        IModelInfo model = await ReadModelAsync(json);

        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.IsFalse(model.Reasoning.CanDisable);
        Assert.IsNull(model.Reasoning.SupportedEfforts);
        Assert.IsFalse(model.Reasoning.MaxReasoning);
        Assert.IsFalse(model.Reasoning.MinimalReasoning);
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

        IReadOnlyList<IModelInfo> firstCatalog = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();
        CollectionAssert.AreEqual(
            new[] { "first/model", "first/model" },
            firstCatalog.Select(model => model.Id).ToArray());

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
        Assert.AreEqual("original/model", (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray()[0].Id);
        Assert.HasCount(2, firstCatalog);

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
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
        IReadOnlyList<IModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IModelInfo> previous = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();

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
        IReadOnlyList<IModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IModelInfo> previous = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();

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
        IReadOnlyList<IModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IModelInfo> previous = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();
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

    private static async Task<IModelInfo> ReadModelAsync(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient httpClient = new(handler);
        using OpenRouterModelProvider provider = new("test-key", httpClient);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray());
        return (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray()[0];
    }
}