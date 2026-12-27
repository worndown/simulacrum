using System.ClientModel.Primitives;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.DeepSeek;

namespace Simulacrum.AI.Core.Tests.Providers.DeepSeek;

[TestClass]
[TestCategory("Unit")]
public sealed class DeepSeekModelProviderTests
{
    private const string OriginalResponse = """{"data":[{"id":"original","context_window":8192,"max_output_tokens":4096}]}""";
    private const string EmptyResponse = """{"data":[]}""";

    [TestMethod]
    public async Task Fixture_MapsAuthenticatedResponseAndPreservesApiCapabilities()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Fixture());
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync();

        RecordedRequest request = handler.Requests.Single();
        Assert.AreEqual(HttpMethod.Get, request.Method);
        Assert.AreEqual(new Uri("https://api.deepseek.com/models"), request.Uri);
        Assert.AreEqual("Bearer test-key", request.Authorization);
        Assert.AreEqual("application/json", request.Accept);
        Assert.IsNull(request.Body);
        Assert.AreEqual(Provider.DeepSeek, provider.Type);
        CollectionAssert.AreEqual(new[] { "deepseek-flash", "deepseek-v4-pro" },
            (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Select(model => model.Id).ToArray());
        Assert.IsTrue(ModelRegistry.DeepSeek.AllModels.SequenceEqual(await provider.GetModelsAsync(), ModelInfoEqualityComparer.Instance));

        ModelInfo flash = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0];
        Assert.AreEqual("DeepSeek-V4.1-Flash", flash.Name);
        Assert.AreEqual(Modalities.Text | Modalities.Image, flash.InputModality);
        Assert.AreEqual("DeepSeek-V4-Pro", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[1].Name);
        Assert.AreEqual(Modalities.Text, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[1].InputModality);
        foreach (ModelInfo model in (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray())
        {
            Assert.AreEqual(1048576, model.ContextLength);
            Assert.AreEqual(393216, model.MaxOutputTokens);
            Assert.AreEqual(Modalities.Text, model.OutputModality);
            Assert.IsTrue(model.Capabilities.Functions == true);
            JsonElement capabilities = (JsonElement)model.Properties!["api_capabilities"];
            Assert.IsTrue(capabilities.TryGetProperty("anthropic_messages", out _));
            Assert.IsTrue(model.Reasoning.IsSupported);
            Assert.IsTrue(model.Reasoning.CanDisable);
            Assert.IsTrue(model.Reasoning.MaxReasoning);
            Assert.IsFalse(model.Reasoning.MinimalReasoning);
            CollectionAssert.AreEqual(new[] { ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.High },
                model.Reasoning.SupportedEfforts?.ToArray());
            ModelInfo registered = ModelRegistry.DeepSeek.AllModels.Single(entry => entry.Id == model.Id);
            Assert.AreEqual(model.Name, registered.Name);
            Assert.AreEqual(model.ContextLength, registered.ContextLength);
            Assert.AreEqual(model.MaxOutputTokens, registered.MaxOutputTokens);
            Assert.AreEqual(model.InputModality, registered.InputModality);
            Assert.AreEqual(model.OutputModality, registered.OutputModality);
            using IChatClient client = provider.GetChatClient(model);
            Assert.IsInstanceOfType<OpenAICompletionsChatClient>(client);
            Assert.AreSame(model, client.ModelInfo);
        }

        Assert.HasCount(1, handler.Requests);
        using IChatClient conflicting = provider.GetChatClient(ModelRegistry.OpenAI.AllModels[0]);
        Assert.IsInstanceOfType<OpenAICompletionsChatClient>(conflicting);
    }

    [TestMethod]
    public async Task AdvertisedReasoning_UsesMaxOverrideAndServerDefault()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Fixture());
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        using OpenAICompletionsChatClient client = (OpenAICompletionsChatClient)provider.GetChatClient((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0]);
        JsonElement unspecified = SerializeOptions(client, new ChatOptions());
        Assert.IsFalse(unspecified.TryGetProperty("reasoning_effort", out _));
        Assert.IsFalse(unspecified.TryGetProperty("thinking", out _));
        JsonElement max = SerializeOptions(client, new ChatOptions { ReasoningEffortOverride = "max" });
        Assert.AreEqual("max", max.GetProperty("reasoning_effort").GetString());
        JsonElement disabled = SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        Assert.AreEqual("disabled", disabled.GetProperty("thinking").GetProperty("type").GetString());
        Assert.AreEqual("xhigh", SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } })
            .GetProperty("reasoning_effort").GetString());
        Assert.AreEqual("medium", SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Medium } })
            .GetProperty("reasoning_effort").GetString());
    }

    [TestMethod]
    public async Task MissingMetadata_PreservesProviderDefaults()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual("original", model.Name);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        Assert.IsTrue(model.Capabilities.Functions == true);
        Assert.IsNull(model.Reasoning.IsSupported);
        Assert.IsNull(model.Reasoning.CanDisable);
        Assert.IsNull(model.Reasoning.SupportedEfforts);
        Assert.IsNull(model.Reasoning.MaxReasoning);
    }

    [TestMethod]
    public async Task Modalities_CombineKnownNamesAndRespectEmptyArrays()
    {
        const string response = """
                                {"data":[{"id":"future-model","name":" ","context_window":8192,"max_output_tokens":4096,
                                  "input_modalities":["text","image","audio","video","pdf","file","future","image",null],
                                  "output_modalities":[],"future":{"nested":true}}]}
                                """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual("future-model", model.Name);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf | Modalities.File,
            model.InputModality);
        Assert.AreEqual((Modalities)0, model.OutputModality);
    }

    [TestMethod]
    public async Task Reasoning_MapsDistinctStandardLevelsAndSeparateOverrides()
    {
        const string response = """
                                {"data":[{"id":"future-model","context_window":8192,"max_output_tokens":4096,
                                  "effort":{"supported_levels":["low","max","minimal","medium","high","xhigh","none","low","future"]}}]}
                                """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ReasoningCapabilities reasoning = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Reasoning;
        CollectionAssert.AreEqual(new[]
        {
            ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium,
            ReasoningEffort.High, ReasoningEffort.ExtraHigh
        }, reasoning.SupportedEfforts?.ToArray());
        Assert.IsTrue(reasoning.MinimalReasoning);
        Assert.IsTrue(reasoning.MaxReasoning);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"supported_levels\":[]}")]
    [DataRow("{\"supported_levels\":[\"future\",null]}")]
    public async Task UnknownReasoningLevels_AllowDefaultsAndDisablement(string effort)
    {
        string response = "{\"data\":[{\"id\":\"future-model\",\"context_window\":8192,\"max_output_tokens\":4096,\"effort\":" + effort + "}]}";
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.IsTrue(model.Reasoning.CanDisable);
        bool hasLevels = effort != "{}";
        if (hasLevels) CollectionAssert.AreEqual(new[] { ReasoningEffort.None }, model.Reasoning.SupportedEfforts!.ToArray());
        else Assert.IsNull(model.Reasoning.SupportedEfforts);
        Assert.AreEqual(hasLevels ? false : (bool?)null, model.Reasoning.MaxReasoning);
        Assert.AreEqual(hasLevels ? false : (bool?)null, model.Reasoning.MinimalReasoning);
        using OpenAICompletionsChatClient client = (OpenAICompletionsChatClient)provider.GetChatClient(model);
        SerializeOptions(client, new ChatOptions());
        SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        Assert.AreEqual("high", SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High } })
            .GetProperty("reasoning_effort").GetString());
    }

    [TestMethod]
    [DataRow("max")]
    [DataRow("minimal")]
    public async Task OverrideOnlyReasoning_RemainsValid(string level)
    {
        string response = "{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":4096,\"effort\":{\"supported_levels\":[\"" + level + "\"]}}]}";
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        using OpenAICompletionsChatClient client = (OpenAICompletionsChatClient)provider.GetChatClient((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single());
        Assert.AreEqual(level, SerializeOptions(client, new ChatOptions { ReasoningEffortOverride = level })
            .GetProperty("reasoning_effort").GetString());
    }

    [TestMethod]
    public async Task Refresh_ReplacesEntireCatalogAndPreservesSourceOrderAndSnapshots()
    {
        const string replacement = """
                                   {"data":[{"id":"new-model","context_window":2048,"max_output_tokens":1024},
                                     {"id":"original","context_window":4096,"max_output_tokens":2048}]}
                                   """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse, replacement, EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        await provider.GetModelsAsync(refresh: true);
        CollectionAssert.AreEqual(new[] { "new-model", "original" }, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Select(model => model.Id).ToArray());
        Assert.AreEqual(4096, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[1].ContextLength);
        Assert.AreEqual(8192, previous.Single().ContextLength);
        await provider.GetModelsAsync(refresh: true);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"data\":null}")]
    [DataRow("{\"data\":{}}")]
    [DataRow("{\"data\":[null]}")]
    [DataRow("{\"data\":[{\"context_window\":8192,\"max_output_tokens\":4096}]}")]
    [DataRow("{\"data\":[{\"id\":\" \",\"context_window\":8192,\"max_output_tokens\":4096}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":0,\"max_output_tokens\":4096}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":-1}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":2147483648,\"max_output_tokens\":4096}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":2147483648}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":\"invalid\"}]}")]
    public async Task InvalidRefresh_PreservesCatalogAndAllowsNextRefresh(string invalid)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse, invalid, EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelsAsync(refresh: true));
        Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
        await provider.GetModelsAsync(refresh: true);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task HttpFailure_PreservesCatalog(HttpStatusCode status)
    {
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse(OriginalResponse)
            : ScriptedHttpHandler.JsonResponse("error", status)));
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetModelsAsync(refresh: true));
        Assert.AreEqual(status, error.StatusCode);
        Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
    }

    [TestMethod]
    public async Task Cancellation_BeforeRequestAndDuringResponseReadPreservesCatalog()
    {
        using BlockingReadStream stream = new();
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? ScriptedHttpHandler.JsonResponse(OriginalResponse)
            : requests == 2
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }
            : ScriptedHttpHandler.JsonResponse(EmptyResponse)));
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> previousSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token));
        Assert.HasCount(1, handler.Requests);
        using CancellationTokenSource reading = new();
        Task refresh = provider.GetModelsAsync(refresh: true, cancellationToken: reading.Token);
        try
        {
            await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            reading.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(previousSnapshot, (await provider.GetModelsAsync()));
            Assert.IsTrue(stream.Disposed);
            await provider.GetModelsAsync(refresh: true);
            Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        }
        finally
        {
            reading.Cancel();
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

            return ScriptedHttpHandler.JsonResponse("{\"data\":[{\"id\":\"refresh-" + index + "\",\"context_window\":8192,\"max_output_tokens\":4096}]}");
        });
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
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
            Assert.AreEqual("refresh-2", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);
            Assert.HasCount(2, handler.Requests);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" ")]
    public void MissingApiKey_IsRejectedBeforeRequests(string? apiKey)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson();
        using HttpClient http = new(handler);
        ArgumentException error = Assert.Throws<ArgumentException>(() => new DeepSeekModelProvider(apiKey, http));
        Assert.AreEqual("Missing DeepSeek API key.", error.Message);
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task Disposal_IsIdempotentAndPreservesInjectedHttpClient()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        provider.Dispose();
        provider.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.GetModelsAsync(refresh: true));
        Assert.IsEmpty(handler.Requests);
        Assert.IsFalse(handler.Disposed);
        using HttpResponseMessage response = await http.GetAsync("https://api.deepseek.com/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task FailedFirstRefresh_PreservesInjectedHttpClient()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{", EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        await Assert.ThrowsExactlyAsync<JsonException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.HasCount(1, handler.Requests);
        Assert.IsFalse(handler.Disposed);
        using HttpResponseMessage response = await http.GetAsync("https://api.deepseek.com/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task MissingLimitsAndDuplicateIds_RemainVisibleWithoutReasoningPresets()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""
                                                                        {"data":[{"id":"deepseek-flash"},{"id":"deepseek-flash","name":"Other"},
                                                                          {"id":"unknown","max_output_tokens":4096},{"id":"unknown","context_window":8192}]}
                                                                        """);
        using HttpClient http = new(handler);
        using DeepSeekModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new[] { "deepseek-flash", "deepseek-flash", "unknown", "unknown" }, models.Select(model => model.Id).ToArray());
        Assert.AreNotSame(models[0], models[1]);
        Assert.AreEqual("Other", models[1].Name);
        Assert.IsNull(models[0].ContextLength);
        Assert.IsNull(models[0].MaxOutputTokens);
        Assert.IsNull(models[2].ContextLength);
        Assert.IsNull(models[3].MaxOutputTokens);
        Assert.IsTrue(models.All(model => model.Capabilities.Chat == true && model.Reasoning.IsSupported is null));
    }

    private static string Fixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DeepSeek", "models_response.json"));

    private static JsonElement SerializeOptions(OpenAICompletionsChatClient client, ChatOptions options)
    {
        using JsonDocument document = JsonDocument.Parse(ModelReaderWriter.Write(client.ToOpenAIChatCompletionOptions(options)).ToString());
        return document.RootElement.Clone();
    }
}
