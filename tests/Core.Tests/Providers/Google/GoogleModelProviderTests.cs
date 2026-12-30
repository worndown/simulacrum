using System.Net;
using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Core.Tests.Providers.Google.GoogleTestSupport;

namespace Simulacrum.AI.Core.Tests.Providers.Google;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleModelProviderTests
{
    [TestMethod]
    [DataRow("gemini-4-hydrogen")]
    [DataRow("gemini-embedding-001")]
    [DataRow("unknown-preview")]
    public void Conversion_KeepsMissingMetadataUnknownEvenForRegisteredIds(string id)
    {
        ModelInfo model = GoogleModelProvider.ConvertModelInfo(new Model { Name = "models/" + id });
        Assert.AreEqual(id, model.Id);
        Assert.AreEqual(id, model.Name);
        Assert.IsNull(model.Capabilities.Chat);
        Assert.IsNull(model.Capabilities.Embeddings);
        Assert.IsNull(model.Capabilities.Functions);
        Assert.IsNull(model.ContextLength);
        Assert.IsNull(model.MaxOutputTokens);
        Assert.IsNull(model.Embedding);
        Assert.IsNull(model.InputModality);
        Assert.IsNull(model.OutputModality);
        Assert.IsNull(model.Reasoning.IsSupported);
    }

    [TestMethod]
    [DataRow("generateContent", true, false)]
    [DataRow("embedContent", false, true)]
    [DataRow("EmbedContent", false, false)]
    [DataRow("countTokens", false, false)]
    public void Conversion_MapsActionsIndependentlyAndExactly(string action, bool chat, bool embeddings)
    {
        ModelInfo model = GoogleModelProvider.ConvertModelInfo(new Model
        {
            Name = "models/models/embedding-preview ", SupportedActions = [action]
        });
        Assert.AreEqual("models/embedding-preview ", model.Id);
        Assert.AreEqual(chat, model.Capabilities.Chat);
        Assert.AreEqual(embeddings, model.Capabilities.Embeddings);
        Assert.IsNull(model.Embedding);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    [DataRow(null)]
    public void Conversion_MapsOnlySuppliedLimitsAndThinking(bool? thinking)
    {
        ModelInfo model = GoogleModelProvider.ConvertModelInfo(Source("gemini-4-hydrogen") with { Thinking = thinking });
        Assert.AreEqual(200000, model.ContextLength);
        Assert.AreEqual(8192, model.MaxOutputTokens);
        Assert.AreEqual(thinking, model.Reasoning.IsSupported);
        Assert.IsNull(model.Capabilities.Functions);
        if (thinking == false) Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);
        else
        {
            Assert.IsNull(model.Reasoning.CanDisable);
            Assert.IsNull(model.Reasoning.MinimalReasoning);
            Assert.IsNull(model.Reasoning.MaxReasoning);
            Assert.IsNull(model.Reasoning.SupportedEfforts);
        }
    }

    [TestMethod]
    public async Task Discovery_PreservesAllEntriesAcrossPagesAndReplacesSnapshot()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            Page("next +/", Source("first-preview"), EmbeddingSource("unknown-embedding"), new Model { Name = "models/count-only" }),
            Page(Source("duplicate"), Source("duplicate") with { DisplayName = "Other entry" }),
            Page(Source("replacement")), Page());
        using HttpClient http = new(handler);
        using GoogleModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo> original = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new[] { "first-preview", "unknown-embedding", "count-only", "duplicate", "duplicate" },
            original.Select(model => model.Id).ToArray());
        Assert.AreNotSame(original[3], original[4]);
        Assert.AreEqual("Other entry", original[4].Name);
        Assert.IsTrue(original[1].Capabilities.Embeddings);
        Assert.IsNull(original[1].ContextLength);
        Assert.IsNull(original[1].Embedding);
        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual("/v1/models", handler.Requests[0].Uri!.AbsolutePath);
        StringAssert.Contains(handler.Requests[0].Uri!.Query, "pageSize=50");
        StringAssert.Contains(handler.Requests[1].Uri!.Query, "pageToken=next%20%2B%2F");
        Assert.AreSame(original, await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> replacement = await provider.GetModelsAsync(refresh: true);
        Assert.AreEqual("replacement", replacement.Single().Id);
        Assert.HasCount(5, original);
        Assert.IsEmpty(await provider.GetModelsAsync(refresh: true));
        Assert.IsEmpty(await provider.GetModelsAsync());
        Assert.HasCount(4, handler.Requests);
    }

    [TestMethod]
    public async Task DualActionRecord_WorksWithBothFactoriesWithoutChangingUnknownDimensions()
    {
        float[] vector = new float[3072];
        vector[0] = 0.25f;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            Page(new Model { Name = "models/dual-preview", SupportedActions = ["generateContent", "embedContent"] }),
            Response("""[{"text":"ok"}]"""), JsonSerializer.Serialize(new { embeddings = new[] { new { values = vector } } }));
        using HttpClient http = new(handler);
        using GoogleModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo> catalog = await provider.GetModelsAsync();
        ModelInfo model = catalog.Single();
        Assert.IsTrue(model.Capabilities.Chat);
        Assert.IsTrue(model.Capabilities.Embeddings);
        using IChatClient chat = provider.GetChatClient(model);
        Assert.AreEqual("ok", (await chat.GetResponseAsync([new ChatMessage(ChatRole.User, "Hello")])).Text);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(model);
        GeneratedEmbeddings<Embedding<float>> embeddings = await generator.GenerateAsync(["Hello"]);
        CollectionAssert.AreEqual(vector, embeddings.Single().Vector.ToArray());
        using JsonDocument request = JsonDocument.Parse(handler.Requests[2].Body!);
        Assert.IsFalse(request.RootElement.GetProperty("requests")[0].TryGetProperty("outputDimensionality", out _));
        Assert.AreSame(catalog, await provider.GetModelsAsync());
        Assert.AreSame(model, catalog.Single());
        Assert.IsNull(model.Embedding);
        Assert.IsNull(model.ContextLength);
        Assert.HasCount(3, handler.Requests);
    }

    public static IEnumerable<object[]> MalformedPages =>
        from initialized in new[] { false, true }
        from json in new[]
        {
            "{", "null", "{}", "{\"models\":null}", "{\"models\":{}}", "{\"models\":[null]}",
            "{\"models\":[{}]}", "{\"models\":[{\"name\":\"models/ \"}]}",
            "{\"models\":[{\"name\":\"valid\",\"inputTokenLimit\":0}]}",
            "{\"models\":[{\"name\":\"valid\",\"outputTokenLimit\":-1}]}",
            "{\"models\":[{\"name\":\"valid\",\"thinking\":\"invalid\"}]}",
            "{\"models\":[],\"nextPageToken\":17}", "{\"models\":[],\"nextPageToken\":\" \"}"
        }
        select new object[] { initialized, json };

    [TestMethod]
    [DynamicData(nameof(MalformedPages))]
    public async Task MalformedLaterPage_PublishesNothingAndAllowsRetry(bool initialized, string json)
    {
        List<string> pages = [];
        if (initialized) pages.Add(Page(Source("original")));
        pages.Add(Page("next", Source("partial")));
        pages.Add(json);
        pages.Add(Page(Source("recovered")));
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(pages.ToArray());
        using HttpClient http = new(handler);
        using GoogleModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelsAsync(refresh: initialized));
        if (initialized) Assert.AreSame(previous, await provider.GetModelsAsync());
        Assert.AreEqual("recovered", (await provider.GetModelsAsync(refresh: initialized)).Single().Id);
        if (initialized) Assert.AreEqual("original", previous!.Single().Id);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LaterPageCancellation_PreservesSnapshotAndAllowsRetry(bool initialized)
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            int index = ++requests;
            if (initialized && index == 1) return ScriptedHttpHandler.JsonResponse(Page(Source("original")));
            if (index == (initialized ? 2 : 1)) return ScriptedHttpHandler.JsonResponse(Page("next", Source("partial")));
            if (index == (initialized ? 3 : 2))
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return ScriptedHttpHandler.JsonResponse(Page(Source("recovered")));
        });
        using HttpClient http = new(handler);
        using GoogleModelProvider provider = new("test-key", http);
        IReadOnlyList<ModelInfo>? previous = initialized ? await provider.GetModelsAsync() : null;
        using CancellationTokenSource cancellation = new();
        Task pending = provider.GetModelsAsync(refresh: initialized, cancellationToken: cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            if (initialized) Assert.AreSame(previous, await provider.GetModelsAsync());
            Assert.AreEqual("recovered", (await provider.GetModelsAsync(refresh: initialized)).Single().Id);
        }
        finally { cancellation.Cancel(); }
    }

    [TestMethod]
    public async Task Discovery_UsesConfiguredEndpointAndApiKeyHeader()
    {
        bool authenticated = false;
        using ScriptedHttpHandler handler = new((request, _) =>
        {
            authenticated = request.Headers.GetValues("x-goog-api-key").Single() == "test-key";
            return Task.FromResult(ScriptedHttpHandler.JsonResponse(Page()));
        });
        using HttpClient http = new(handler);
        using GoogleModelProvider provider = new(new CloudProviderOptions
        {
            ApiKey = "test-key", Endpoint = new Uri("https://google.invalid/proxy/")
        }, http);
        Assert.IsEmpty(await provider.GetModelsAsync());
        Assert.IsTrue(authenticated);
        Assert.AreEqual("https://google.invalid/proxy/v1/models?pageSize=50", handler.Requests.Single().Uri!.AbsoluteUri);
    }

    [TestMethod]
    public async Task RepeatedPageToken_FailsWithoutPublishingPartialEntries()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Page("next", Source("first")), Page("next", Source("second")), Page());
        using HttpClient http = new(handler);
        using GoogleModelProvider provider = new("test-key", http);
        await Assert.ThrowsAsync<JsonException>(() => provider.GetModelsAsync());
        Assert.HasCount(2, handler.Requests);
        Assert.IsEmpty(await provider.GetModelsAsync());
    }

    [TestMethod]
    public async Task HttpFailureAndDisposal_PreserveInjectedTransport()
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse("error", HttpStatusCode.ServiceUnavailable)));
        using HttpClient http = new(handler);
        using GoogleModelProvider provider = new("test-key", http);
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetModelsAsync());
        provider.Dispose();
        provider.Dispose();
        Assert.IsFalse(handler.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.GetModelsAsync());
        using HttpResponseMessage response = await http.GetAsync("https://google.invalid/models");
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
