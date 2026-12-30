using System.ClientModel;
using System.ClientModel.Primitives;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.Google.Embeddings;
using Simulacrum.AI.Clients.OpenAI.Embeddings;
using Simulacrum.AI.Core.Tests.Converters;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class CloudEmbeddingRequestTests
{
    [TestMethod]
    [DataRow(false, null)]
    [DataRow(false, 4)]
    [DataRow(true, null)]
    [DataRow(true, 4)]
    public async Task Embeddings_OnlySendRequestedDimensionsAndReturnActualWidths(bool google, int? dimensions)
    {
        string? previous = null;
        foreach (ModelInfo? model in CloudRequestTests.Descriptors())
        {
            float[] first = [0.25f, 0.5f, 0.75f];
            float[] second = [1, 2, 3, 4, 5];
            using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Response(google, first), Response(google, second));
            using IEmbeddingGenerator<string, Embedding<float>> generator = Generator(google, handler, model);
            Assert.AreSame(model, generator.GetService(typeof(ModelInfo)));
            EmbeddingGeneratorMetadata metadata = (EmbeddingGeneratorMetadata)generator.GetService(typeof(EmbeddingGeneratorMetadata))!;
            Assert.AreEqual(CloudRequestTests.ModelId, metadata.DefaultModelId);
            Assert.AreEqual(google ? "Google" : "OpenAI", metadata.ProviderName);
            Assert.IsNotNull(metadata.ProviderUri);

            for (int index = 0; index < 2; index++)
            {
                GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync(["input"], new() { Dimensions = dimensions });
                CollectionAssert.AreEqual(index == 0 ? first : second, result.Single().Vector.ToArray());
                Assert.AreSame(model, generator.GetService(typeof(ModelInfo)));
            }
            Assert.HasCount(2, handler.Requests);
            string body = handler.Requests[0].Body!;
            Assert.AreEqual(body, handler.Requests[1].Body);
            if (previous is not null) Assert.AreEqual(previous, body);
            previous = body;
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            // Google wraps batched inputs in requests; OpenAI sends input directly.
            if (google && root.TryGetProperty("requests", out JsonElement requests)) root = requests[0];
            string name = google ? "outputDimensionality" : "dimensions";
            Assert.AreEqual(dimensions.HasValue, root.TryGetProperty(name, out JsonElement width));
            if (dimensions is not null) Assert.AreEqual(dimensions.Value, width.GetInt32());
        }
    }

    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(false, -1)]
    [DataRow(true, 0)]
    [DataRow(true, -1)]
    public async Task InvalidDimensions_FailWithoutNetworkCalls(bool google, int dimensions)
    {
        using ScriptedHttpHandler handler = CloudRequestTests.Rejection();
        using IEmbeddingGenerator<string, Embedding<float>> generator = Generator(google, handler);
        await Assert.ThrowsAsync<ArgumentException>(() => generator.GenerateAsync(["input"], new() { Dimensions = dimensions }));
        Assert.IsEmpty(handler.Requests);
    }

    private static IEmbeddingGenerator<string, Embedding<float>> Generator(bool google, ScriptedHttpHandler handler, ModelInfo? model = null)
        => google ? new GoogleEmbeddingGenerator(GoogleTestSupport.Factory(handler)(), CloudRequestTests.ModelId, model)
            : new OpenAIEmbeddingGenerator(new OpenAIClient(new ApiKeyCredential("test-key"), new OpenAIClientOptions
            {
                Transport = new HttpClientPipelineTransport(new HttpClient(handler)), RetryPolicy = new ClientRetryPolicy(0)
            }).GetEmbeddingClient(CloudRequestTests.ModelId), CloudRequestTests.ModelId, model);

    private static string Response(bool google, float[] vector) => google
        ? JsonSerializer.Serialize(new { embeddings = new[] { new { values = vector } } })
        : JsonSerializer.Serialize(new
        {
            @object = "list", model = CloudRequestTests.ModelId,
            data = new[] { new { @object = "embedding", index = 0, embedding = Convert.ToBase64String(MemoryMarshal.AsBytes(vector.AsSpan())) } },
            usage = new { prompt_tokens = 7, total_tokens = 7 }
        });
}
