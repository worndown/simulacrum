using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.OpenAI.Embeddings;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIEmbeddingGeneratorTests
{
    private static readonly string[] Inputs = ["first input", "second input"];

    public static IEnumerable<object?[]> AcceptedDimensions()
    {
        foreach (ModelInfo model in ModelRegistry.OpenAI.AllEmbeddingModels)
        {
            yield return [model, null, false];
            yield return [model, null, true];
            yield return [model, model.Embedding?.DefaultDimensions, true];
            if (model.Embedding?.SupportsDimensionReduction == true)
            {
                yield return [model, 1, true];
                yield return [model, 512, true];
            }
        }
    }

    public static IEnumerable<object[]> RejectedDimensions()
    {
        foreach (ModelInfo model in ModelRegistry.OpenAI.AllEmbeddingModels)
        {
            yield return [model, model.Embedding!.DefaultDimensions!.Value + 1];
            if (model.Embedding?.SupportsDimensionReduction == false)
            {
                yield return [model, 1];
                yield return [model, 512];
                yield return [model, model.Embedding!.DefaultDimensions!.Value - 1];
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(AcceptedDimensions))]
    public async Task AcceptedDimensions_SendExpectedRequestAndReturnOrderedEmbeddings(
        ModelInfo model, int? dimensions, bool supplyOptions)
    {
        int width = dimensions ?? model.Embedding!.DefaultDimensions!.Value;
        float[] first = new float[width];
        float[] second = new float[width];
        first[0] = 0.25f;
        second[0] = -0.75f;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response(model, first, second));
        using HttpClient http = new(handler);
        using OpenAIEmbeddingGenerator generator = Generator(http, model);
        EmbeddingGenerationOptions? options = supplyOptions ? new() { Dimensions = dimensions } : null;

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(Inputs, options);

        RecordedRequest request = handler.Requests.Single();
        Assert.AreEqual(HttpMethod.Post, request.Method);
        Assert.AreEqual("/v1/embeddings", request.Uri!.AbsolutePath);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.AreEqual(model.Id, body.RootElement.GetProperty("model").GetString());
        CollectionAssert.AreEqual(Inputs,
            body.RootElement.GetProperty("input").EnumerateArray().Select(value => value.GetString()).ToArray());
        bool hasDimensions = body.RootElement.TryGetProperty("dimensions", out JsonElement requestedDimensions);
        Assert.AreEqual(model.Embedding?.SupportsDimensionReduction == true && dimensions.HasValue, hasDimensions);
        if (hasDimensions)
        {
            Assert.AreEqual(dimensions!.Value, requestedDimensions.GetInt32());
        }

        Assert.HasCount(2, result);
        CollectionAssert.AreEqual(first, result[0].Vector.ToArray());
        CollectionAssert.AreEqual(second, result[1].Vector.ToArray());
        Assert.IsNotNull(result.Usage);
        Assert.AreEqual(7L, result.Usage.InputTokenCount);
        Assert.AreEqual(11L, result.Usage.TotalTokenCount);
    }

    [TestMethod]
    [DynamicData(nameof(RejectedDimensions))]
    public async Task UnsupportedDimensions_ThrowBeforeSendingRequest(ModelInfo model, int dimensions)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson();
        using HttpClient http = new(handler);
        using OpenAIEmbeddingGenerator generator = Generator(http, model);
        EmbeddingGenerationOptions options = new() { Dimensions = dimensions };

        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => generator.GenerateAsync(Inputs, options));

        Assert.AreEqual("options", exception.ParamName);
        StringAssert.Contains(exception.Message, dimensions.ToString());
        StringAssert.Contains(exception.Message, model.Id);
        StringAssert.Contains(exception.Message, model.Embedding?.DefaultDimensions.ToString());
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task RejectedDimensions_DoNotPreventSubsequentValidRequest()
    {
        ModelInfo model = ModelRegistry.OpenAI.TextEmbeddingAda002;
        float[] vector = new float[model.Embedding!.DefaultDimensions!.Value];
        vector[0] = 0.25f;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response(model, vector));
        using HttpClient http = new(handler);
        using OpenAIEmbeddingGenerator generator = Generator(http, model);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() => generator.GenerateAsync(
            [Inputs[0]], new() { Dimensions = 512 }));
        Assert.IsEmpty(handler.Requests);

        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(
            [Inputs[0]], new() { Dimensions = model.Embedding?.DefaultDimensions });

        Assert.HasCount(1, handler.Requests);
        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.IsFalse(body.RootElement.TryGetProperty("dimensions", out _));
        Assert.HasCount(1, result);
        CollectionAssert.AreEqual(vector, result[0].Vector.ToArray());
    }

    [TestMethod]
    [DataRow(400)]
    [DataRow(503)]
    public async Task HttpFailure_PropagatesSdkExceptionWithoutRetry(int statusCode)
    {
        const string error = """{"error":{"message":"embedding request failed","type":"server_error","code":"test_error"}}""";
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            ScriptedHttpHandler.JsonResponse(error, (HttpStatusCode)statusCode)));
        using HttpClient http = new(handler);
        using OpenAIEmbeddingGenerator generator = Generator(http, ModelRegistry.OpenAI.TextEmbedding3Small);

        ClientResultException failure = await Assert.ThrowsExactlyAsync<ClientResultException>(
            () => generator.GenerateAsync(Inputs));

        Assert.AreEqual(statusCode, failure.Status);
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
        using HttpClient http = new(handler);
        using OpenAIEmbeddingGenerator generator = Generator(http, ModelRegistry.OpenAI.TextEmbedding3Small);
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

    private static OpenAIEmbeddingGenerator Generator(HttpClient http, ModelInfo model)
        => new(new OpenAIClient(new ApiKeyCredential("test-key"),
                new OpenAIClientOptions
                {
                    Transport = new HttpClientPipelineTransport(http),
                    RetryPolicy = new ClientRetryPolicy(0)
                })
            .GetEmbeddingClient(model.Id), model);

    private static string Response(ModelInfo model, params float[][] vectors)
        => JsonSerializer.Serialize(new
        {
            @object = "list",
            model = model.Id,
            data = vectors.Select((vector, index) => new
            {
                @object = "embedding",
                index,
                embedding = Convert.ToBase64String(MemoryMarshal.AsBytes(vector.AsSpan()))
            }),
            usage = new { prompt_tokens = 7, total_tokens = 11 }
        });
}
