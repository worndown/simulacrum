using System.Net;
using System.Text.Json;
using Google.GenAI;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Embeddings;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleEmbeddingGeneratorTests
{
    private static readonly string[] Inputs = ["first input", "second input"];

    [TestMethod]
    [DataRow(null, false, true)]
    [DataRow(null, true, false)]
    [DataRow(1, true, true)]
    [DataRow(512, true, true)]
    [DataRow(3072, true, true)]
    public async Task Generation_ForwardsModelInputsAndDimensionsAndReturnsOrderedEmbeddings(
        int? dimensions, bool supplyOptions, bool includeUsage)
    {
        ModelInfo model = ModelRegistry.Google.GeminiEmbedding001;
        int width = dimensions ?? model.Embedding!.DefaultDimensions!.Value;
        float[] first = new float[width];
        float[] second = new float[width];
        first[0] = 0.25f;
        second[0] = -0.75f;
        string response = JsonSerializer.Serialize(new
        {
            embeddings = new[]
            {
                new { values = first, statistics = includeUsage ? new { tokenCount = 3 } : null },
                new { values = second, statistics = includeUsage ? new { tokenCount = 4 } : null }
            }
        });
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(response);
        using GoogleEmbeddingGenerator generator = new(GoogleTestSupport.Factory(handler)(), model);
        EmbeddingGenerationOptions? options = supplyOptions ? new() { Dimensions = dimensions } : null;

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(Inputs, options);

        RecordedRequest request = handler.Requests.Single();
        Assert.AreEqual(HttpMethod.Post, request.Method);
        Assert.AreEqual($"/v1/models/{model.Id}:batchEmbedContents", request.Uri!.AbsolutePath);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        JsonElement[] requests = body.RootElement.GetProperty("requests").EnumerateArray().ToArray();
        CollectionAssert.AreEqual(Inputs, requests.Select(item => item.GetProperty("content")
            .GetProperty("parts")[0].GetProperty("text").GetString()).ToArray());
        foreach (JsonElement item in requests)
        {
            Assert.AreEqual($"models/{model.Id}", item.GetProperty("model").GetString());
            bool hasDimensions = item.TryGetProperty("outputDimensionality", out JsonElement requestedDimensions);
            Assert.AreEqual(dimensions.HasValue, hasDimensions);
            if (hasDimensions)
            {
                Assert.AreEqual(dimensions!.Value, requestedDimensions.GetInt32());
            }
        }

        Assert.HasCount(2, result);
        CollectionAssert.AreEqual(first, result[0].Vector.ToArray());
        CollectionAssert.AreEqual(second, result[1].Vector.ToArray());
        Assert.IsTrue(result.All(embedding => embedding.ModelId == model.Id));
        if (includeUsage)
        {
            Assert.IsNotNull(result.Usage);
            Assert.AreEqual(7L, result.Usage.InputTokenCount);
            Assert.AreEqual(7L, result.Usage.TotalTokenCount);
        }
        else
        {
            Assert.IsNull(result.Usage);
        }
    }

    [TestMethod]
    [DataRow(400)]
    [DataRow(503)]
    public async Task HttpFailure_PropagatesSdkExceptionWithoutRetry(int statusCode)
    {
        string error = JsonSerializer.Serialize(new
        {
            error = new { code = statusCode, message = "embedding request failed", status = statusCode == 400 ? "INVALID_ARGUMENT" : "UNAVAILABLE" }
        });
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            ScriptedHttpHandler.JsonResponse(error, (HttpStatusCode)statusCode)));
        using GoogleEmbeddingGenerator generator = new(
            GoogleTestSupport.Factory(handler)(), ModelRegistry.Google.GeminiEmbedding001);

        Exception failure = statusCode == 400
            ? await Assert.ThrowsExactlyAsync<ClientError>(() => generator.GenerateAsync(Inputs))
            : await Assert.ThrowsExactlyAsync<ServerError>(() => generator.GenerateAsync(Inputs));

        StringAssert.Contains(failure.Message, "embedding request failed");
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task Cancellation_StopsBlockedSdkRequest()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse("{}");
        });
        using GoogleEmbeddingGenerator generator = new(
            GoogleTestSupport.Factory(handler)(), ModelRegistry.Google.GeminiEmbedding001);
        using CancellationTokenSource cancellation = new();
        Task pending = generator.GenerateAsync(Inputs, cancellationToken: cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.HasCount(1, handler.Requests);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [TestMethod]
    public async Task Disposal_DisposesInjectedClientTransport()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"embeddings":[{"values":[0.25]}]}""");
        List<GoogleTestSupport.TrackingHttpClient> clients = [];
        using GoogleEmbeddingGenerator generator = new(
            GoogleTestSupport.Factory(handler, clients)(), ModelRegistry.Google.GeminiEmbedding001);
        await generator.GenerateAsync([Inputs[0]]);
        Assert.IsNotEmpty(clients);
        Assert.IsTrue(clients.All(client => !client.Disposed));

        generator.Dispose();

        Assert.IsTrue(clients.All(client => client.Disposed));
        Assert.IsFalse(handler.Disposed);
    }
}
