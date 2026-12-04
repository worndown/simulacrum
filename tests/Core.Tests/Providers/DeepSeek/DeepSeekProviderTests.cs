using System.ClientModel.Primitives;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.DeepSeek;

namespace Simulacrum.AI.Core.Tests.Providers.DeepSeek;

[TestClass]
[TestCategory("Unit")]
public sealed class DeepSeekProviderTests
{
    private const string OriginalResponse = """{"data":[{"id":"original","context_window":8192,"max_output_tokens":4096}]}""";
    private const string EmptyResponse = """{"data":[]}""";

    [TestMethod]
    public void Fixture_UsesAuthenticatedGetAndMatchesUpdatedRegistry()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Fixture());
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);

        RecordedRequest request = handler.Requests.Single();
        Assert.AreEqual(HttpMethod.Get, request.Method);
        Assert.AreEqual(new Uri("https://api.deepseek.com/models"), request.Uri);
        Assert.AreEqual("Bearer test-key", request.Authorization);
        Assert.AreEqual("application/json", request.Accept);
        Assert.IsNull(request.Body);
        Assert.AreEqual(Provider.DeepSeek, provider.Type);
        CollectionAssert.AreEqual(new[] { "deepseek-flash", "deepseek-v4-pro" },
            provider.SupportedModels.Select(model => model.Id).ToArray());
        CollectionAssert.AreEqual(ModelRegistry.DeepSeek.AllModels.ToArray(), provider.SupportedModels.ToArray());

        IModelInfo flash = provider.SupportedModels[0];
        Assert.AreEqual("DeepSeek-V4.1-Flash", flash.Name);
        Assert.AreEqual(Modalities.Text | Modalities.Image, flash.InputModality);
        Assert.AreEqual("DeepSeek-V4-Pro", provider.SupportedModels[1].Name);
        Assert.AreEqual(Modalities.Text, provider.SupportedModels[1].InputModality);
        foreach (IModelInfo model in provider.SupportedModels)
        {
            Assert.AreEqual(1048576, model.ContextLength);
            Assert.AreEqual(393216, model.MaxTokens);
            Assert.AreEqual(Modalities.Text, model.OutputModality);
            Assert.AreEqual(Features.Functions, model.Features);
            Assert.IsNull(model.Properties);
            Assert.IsTrue(model.Reasoning.IsSupported);
            Assert.IsTrue(model.Reasoning.CanDisable);
            Assert.IsTrue(model.Reasoning.MaxReasoning);
            Assert.IsFalse(model.Reasoning.MinimalReasoning);
            CollectionAssert.AreEqual(new[] { ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.High },
                model.Reasoning.SupportedEfforts);
            IModelInfo registered = ModelRegistry.DeepSeek.AllModels.Single(entry => entry.Id == model.Id);
            Assert.AreEqual(model.Name, registered.Name);
            Assert.AreEqual(model.ContextLength, registered.ContextLength);
            Assert.AreEqual(model.MaxTokens, registered.MaxTokens);
            Assert.AreEqual(model.InputModality, registered.InputModality);
            Assert.AreEqual(model.OutputModality, registered.OutputModality);
            using IChatClient client = provider.GetChatClient(model);
            Assert.IsInstanceOfType<OpenAICompletionsChatClient>(client);
            Assert.AreSame(model, client.ModelInfo);
        }

        Assert.HasCount(1, handler.Requests);
        Assert.Throws<ArgumentException>(() => provider.GetChatClient(ModelRegistry.OpenAI.AllModels[0]));
    }

    [TestMethod]
    public void AdvertisedReasoning_UsesMaxOverrideAndServerDefault()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Fixture());
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        using OpenAICompletionsChatClient client = (OpenAICompletionsChatClient)provider.GetChatClient(provider.SupportedModels[0]);
        JsonElement unspecified = SerializeOptions(client, new ChatOptions());
        Assert.IsFalse(unspecified.TryGetProperty("reasoning_effort", out _));
        Assert.IsFalse(unspecified.TryGetProperty("thinking", out _));
        JsonElement max = SerializeOptions(client, new ChatOptions { ReasoningEffortOverride = "max" });
        Assert.AreEqual("max", max.GetProperty("reasoning_effort").GetString());
        JsonElement disabled = SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        Assert.AreEqual("disabled", disabled.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Throws<SimulacrumException>(() => SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } }));
        Assert.Throws<SimulacrumException>(() => SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Medium } }));
    }

    [TestMethod]
    public void MissingMetadata_PreservesProviderDefaults()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        IModelInfo model = provider.SupportedModels.Single();
        Assert.AreEqual("original", model.Name);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        Assert.AreEqual(Features.Functions, model.Features);
        Assert.AreSame(ReasoningCapabilities.DeepSeek4, model.Reasoning);
    }

    [TestMethod]
    public void Modalities_CombineKnownNamesAndRespectEmptyArrays()
    {
        const string response = """
                                {"data":[{"id":"future-model","name":" ","context_window":8192,"max_output_tokens":4096,
                                  "input_modalities":["text","image","audio","video","pdf","file","future","image",null],
                                  "output_modalities":[],"future":{"nested":true}}]}
                                """;
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        IModelInfo model = provider.SupportedModels.Single();
        Assert.AreEqual("future-model", model.Name);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf | Modalities.File,
            model.InputModality);
        Assert.AreEqual((Modalities)0, model.OutputModality);
    }

    [TestMethod]
    public void Reasoning_MapsDistinctStandardLevelsAndSeparateOverrides()
    {
        const string response = """
                                {"data":[{"id":"future-model","context_window":8192,"max_output_tokens":4096,
                                  "effort":{"supported_levels":["low","max","minimal","medium","high","xhigh","none","low","future"]}}]}
                                """;
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        ReasoningCapabilities reasoning = provider.SupportedModels.Single().Reasoning;
        CollectionAssert.AreEqual(new[]
        {
            ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium,
            ReasoningEffort.High, ReasoningEffort.ExtraHigh
        }, reasoning.SupportedEfforts);
        Assert.IsTrue(reasoning.MinimalReasoning);
        Assert.IsTrue(reasoning.MaxReasoning);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"supported_levels\":[]}")]
    [DataRow("{\"supported_levels\":[\"future\",null]}")]
    public void UnknownReasoningLevels_AllowDefaultsAndDisablement(string effort)
    {
        string response = "{\"data\":[{\"id\":\"future-model\",\"context_window\":8192,\"max_output_tokens\":4096,\"effort\":" + effort + "}]}";
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        IModelInfo model = provider.SupportedModels.Single();
        Assert.IsTrue(model.Reasoning.IsSupported);
        Assert.IsTrue(model.Reasoning.CanDisable);
        Assert.IsNull(model.Reasoning.SupportedEfforts);
        Assert.IsFalse(model.Reasoning.MaxReasoning);
        Assert.IsFalse(model.Reasoning.MinimalReasoning);
        using OpenAICompletionsChatClient client = (OpenAICompletionsChatClient)provider.GetChatClient(model);
        SerializeOptions(client, new ChatOptions());
        SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        Assert.Throws<SimulacrumException>(() => SerializeOptions(client, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High } }));
    }

    [TestMethod]
    [DataRow("max")]
    [DataRow("minimal")]
    public void OverrideOnlyReasoning_RemainsValid(string level)
    {
        string response = "{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":4096,\"effort\":{\"supported_levels\":[\"" + level + "\"]}}]}";
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        using OpenAICompletionsChatClient client = (OpenAICompletionsChatClient)provider.GetChatClient(provider.SupportedModels.Single());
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
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse, replacement, EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        await provider.RefreshModelsAsync();
        CollectionAssert.AreEqual(new[] { "new-model", "original" }, provider.SupportedModels.Select(model => model.Id).ToArray());
        Assert.AreEqual(4096, provider.SupportedModels[1].ContextLength);
        Assert.AreEqual(8192, previous.Single().ContextLength);
        await provider.RefreshModelsAsync();
        Assert.IsEmpty(provider.SupportedModels);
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
    [DataRow("{\"data\":[{\"id\":\"model\",\"max_output_tokens\":4096}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":8192}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":0,\"max_output_tokens\":4096}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":-1}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":2147483648,\"max_output_tokens\":4096}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":2147483648}]}")]
    [DataRow("{\"data\":[{\"id\":\"model\",\"context_window\":8192,\"max_output_tokens\":\"invalid\"}]}")]
    [DataRow("{\"data\":[{\"id\":\"valid\",\"context_window\":8192,\"max_output_tokens\":4096},{\"id\":\"invalid\"}]}")]
    public async Task InvalidRefresh_PreservesCatalogAndCacheAndAllowsNextRefresh(string invalid)
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OriginalResponse, invalid, EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        string file = DeepSeekProvider.CreateModelCache("test-key", directory.Path).FilePath!;
        string original = File.ReadAllText(file);
        await Assert.ThrowsAsync<JsonException>(() => provider.RefreshModelsAsync());
        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreEqual(original, File.ReadAllText(file));
        await provider.RefreshModelsAsync();
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task HttpFailure_PreservesCatalogAndCache(HttpStatusCode status)
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = DeepSeekProvider.CreateModelCache("test-key", directory.Path);
        directory.SeedResponses(cache, OriginalResponse);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse("error", status)));
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        string original = File.ReadAllText(cache.FilePath!);
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => provider.RefreshModelsAsync());
        Assert.AreEqual(status, error.StatusCode);
        Assert.AreSame(previous, provider.SupportedModels);
        Assert.AreEqual(original, File.ReadAllText(cache.FilePath!));
    }

    [TestMethod]
    public async Task Cancellation_BeforeRequestAndDuringResponseReadPreservesCatalog()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = DeepSeekProvider.CreateModelCache("test-key", directory.Path);
        directory.SeedResponses(cache, OriginalResponse);
        using BlockingReadStream stream = new();
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests == 1
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }
            : ScriptedHttpHandler.JsonResponse(EmptyResponse)));
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        IReadOnlyList<IModelInfo> previous = provider.SupportedModels;
        string original = File.ReadAllText(cache.FilePath!);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.RefreshModelsAsync(cancellation.Token));
        Assert.IsEmpty(handler.Requests);
        using CancellationTokenSource reading = new();
        Task refresh = provider.RefreshModelsAsync(reading.Token);
        try
        {
            await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            reading.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(previous, provider.SupportedModels);
            Assert.AreEqual(original, File.ReadAllText(cache.FilePath!));
            Assert.IsTrue(stream.Disposed);
            await provider.RefreshModelsAsync();
            Assert.IsEmpty(provider.SupportedModels);
        }
        finally
        {
            reading.Cancel();
        }
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_AreSerializedAndWaitingRefreshCanBeCancelled()
    {
        using ModelCacheTestDirectory directory = new();
        ModelCatalogCache cache = DeepSeekProvider.CreateModelCache("test-key", directory.Path);
        directory.SeedResponses(cache, EmptyResponse);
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
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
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
            Assert.AreEqual("refresh-2", provider.SupportedModels.Single().Id);
            Assert.HasCount(2, handler.Requests);
            Assert.IsTrue(cache.TryLoad(out IReadOnlyList<IModelInfo> restored));
            Assert.AreEqual("refresh-2", restored.Single().Id);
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
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson();
        using HttpClient http = new(handler);
        ArgumentException error = Assert.Throws<ArgumentException>(() => new DeepSeekProvider(apiKey, directory.Path, http));
        Assert.AreEqual("Missing DeepSeek API key.", error.Message);
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task Disposal_IsIdempotentAndPreservesInjectedHttpClient()
    {
        using ModelCacheTestDirectory directory = new();
        directory.SeedResponses(DeepSeekProvider.CreateModelCache("test-key", directory.Path), EmptyResponse);
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(EmptyResponse);
        using HttpClient http = new(handler);
        using DeepSeekProvider provider = new("test-key", directory.Path, http);
        provider.Dispose();
        provider.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.RefreshModelsAsync());
        Assert.IsEmpty(handler.Requests);
        Assert.IsFalse(handler.Disposed);
        using HttpResponseMessage response = await http.GetAsync("https://api.deepseek.com/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task FailedInitialization_DoesNotCreateCacheOrDisposeInjectedHttpClient()
    {
        using ModelCacheTestDirectory directory = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{", EmptyResponse);
        using HttpClient http = new(handler);
        Assert.Throws<JsonException>(() => new DeepSeekProvider("test-key", directory.Path, http));
        Assert.IsEmpty(Directory.GetFiles(directory.Path));
        Assert.IsFalse(handler.Disposed);
        using HttpResponseMessage response = await http.GetAsync("https://api.deepseek.com/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    private static string Fixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "DeepSeek", "models_response.json"));

    private static JsonElement SerializeOptions(OpenAICompletionsChatClient client, ChatOptions options)
    {
        using JsonDocument document = JsonDocument.Parse(ModelReaderWriter.Write(client.ToOpenAIChatCompletionOptions(options)).ToString());
        return document.RootElement.Clone();
    }
}