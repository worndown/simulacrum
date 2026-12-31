using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
public sealed class ModelConsumerTests
{
    [TestMethod]
    public void ChatException_PreservesDiagnosticsWithStandardBase()
    {
        const string id = "exact-deployment-id";
        Uri endpoint = new("https://azure.invalid/");
        ModelInfo model = new(id);
        InvalidOperationException cause = new("provider failure");
        SimulacrumChatException failure = Assert.ThrowsExactly<SimulacrumChatException>(() =>
            throw new SimulacrumChatException(id, "chat failed", cause, Provider.Azure, endpoint, model));

        Assert.AreEqual(typeof(Exception), failure.GetType().BaseType);
        Assert.AreEqual(id, failure.ModelId);
        Assert.AreSame(model, failure.Model);
        Assert.AreEqual(Provider.Azure, failure.Provider);
        Assert.AreEqual(endpoint, failure.ProviderUri);
        Assert.AreEqual("chat failed", failure.Message);
        Assert.AreSame(cause, failure.InnerException);
    }

    [TestMethod]
    public async Task DualOperationRecord_UsesBothFactoriesAndSendsExactDeploymentId()
    {
        const string id = "new-dual-deployment";
        ModelInfo model = new(id) { Capabilities = new() { Chat = true, Embeddings = true } };
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            """{"id":"chat1","object":"chat.completion","created":1,"model":"new-dual-deployment","choices":[{"index":0,"message":{"role":"assistant","content":"Hello"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""",
            """{"object":"list","model":"new-dual-deployment","data":[{"object":"embedding","index":0,"embedding":"AACAPwAAAEA="}],"usage":{"prompt_tokens":1,"total_tokens":1}}""");
        using HttpClient http = new(handler);
        using IModelProvider provider = ((ModelProviderFactory)ModelProviderFactory.Default).CreateProvider(Provider.Azure,
            new CloudProviderOptions
            {
                ApiKey = "test-key", Endpoint = new Uri("https://azure.invalid/"),
                ChatProtocol = ChatProtocol.ChatCompletions, Models = [model]
            }, http);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        ModelInfo selected = models[0];
        using IChatClient client = provider.GetChatClient(selected);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(selected);
        Assert.AreSame(selected, client.GetService(typeof(ModelInfo)));
        Assert.AreSame(selected, generator.GetService(typeof(ModelInfo)));
        Assert.IsNull(selected.Embedding);
        Assert.IsNull(selected.ContextLength);
        Assert.AreEqual("Hello", (await client.GetResponseAsync([new(ChatRole.User, "Hello")])).Text);
        GeneratedEmbeddings<Embedding<float>> vectors = await generator.GenerateAsync(["Hello"]);
        CollectionAssert.AreEqual(new float[] { 1, 2 }, vectors[0].Vector.ToArray());
        Assert.HasCount(2, handler.Requests);
        foreach (RecordedRequest request in handler.Requests)
        {
            using JsonDocument body = JsonDocument.Parse(request.Body!);
            Assert.AreEqual(id, body.RootElement.GetProperty("model").GetString());
            Assert.IsFalse(body.RootElement.TryGetProperty("max_tokens", out _));
            Assert.IsFalse(body.RootElement.TryGetProperty("dimensions", out _));
        }
    }

    [TestMethod]
    public async Task FoundryDiscoveryOnly_WithConfiguredEmptyCatalogRequiresNoApiKeyOrCli()
    {
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.Azure, new CloudProviderOptions
        {
            ApiKey = "", FoundryProjectEndpoint = new Uri("https://foundry.invalid/api/projects/project"), Models = []
        });
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        Assert.IsEmpty(models);
        Assert.AreSame(models, await provider.GetModelsAsync(refresh: true));
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetChatClient("id"));
        StringAssert.Contains(error.Message, "API key and resource endpoint");
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetEmbeddingGenerator("id"));
    }

    [TestMethod]
    public async Task ManualAzure_RequiresNoCatalogAndReturnsOptionalMetadata()
    {
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.Azure, new CloudProviderOptions
        {
            ApiKey = "test-key", Endpoint = new Uri("https://azure.invalid/"), ChatProtocol = ChatProtocol.Messages
        });
        using IChatClient client = provider.GetChatClient("arbitrary-deployment");
        Assert.IsNull(client.GetService(typeof(ModelInfo)));
        ChatClientMetadata metadata = (ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!;
        Assert.AreEqual("arbitrary-deployment", metadata.DefaultModelId);
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => provider.GetModelsAsync());
        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(() => client.GetResponseAsync([new(ChatRole.User, "Hello")]));
        StringAssert.Contains(error.Message, "MaxOutputTokens");
    }
}
