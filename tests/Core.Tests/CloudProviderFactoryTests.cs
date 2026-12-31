using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.Google.Embeddings;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Embeddings;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Converters;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class CloudProviderFactoryTests
{
    public static IEnumerable<object[]> Routes =>
    [
        [Provider.OpenAI, null!, typeof(OpenAIResponsesChatClient), "api.openai.com", "/v1/responses"],
        [Provider.Anthropic, null!, typeof(AnthropicMessagesChatClient), "api.anthropic.com", "/v1/messages"],
        [Provider.Google, null!, typeof(GoogleInteractionsChatClient), "generativelanguage.googleapis.com", "/v1/models/" + CloudRequestTests.ModelId + ":generateContent"],
        [Provider.DeepSeek, null!, typeof(OpenAICompletionsChatClient), "api.deepseek.com", "/chat/completions"],
        [Provider.OpenRouter, null!, typeof(AnthropicMessagesChatClient), "openrouter.ai", "/api/v1/messages"],
        [Provider.Azure, null!, typeof(OpenAIResponsesChatClient), "azure.invalid", "/resource/openai/v1/responses"],
        [Provider.Azure, ChatProtocol.Messages, typeof(AnthropicMessagesChatClient), "azure.invalid", "/resource/anthropic/v1/messages"],
        [Provider.Azure, ChatProtocol.ChatCompletions, typeof(OpenAICompletionsChatClient), "azure.invalid", "/resource/openai/v1/chat/completions"],
        [Provider.OpenAI, ChatProtocol.ChatCompletions, typeof(OpenAICompletionsChatClient), "api.openai.com", "/v1/chat/completions"],
        [Provider.OpenRouter, ChatProtocol.Responses, typeof(OpenAIResponsesChatClient), "openrouter.ai", "/api/v1/responses"],
        [Provider.OpenRouter, ChatProtocol.ChatCompletions, typeof(OpenAICompletionsChatClient), "openrouter.ai", "/api/v1/chat/completions"]
    ];

    public static IEnumerable<object[]> ChatRequests =>
        from route in Routes
        from streaming in new[] { false, true }
        from explicitOptions in new[] { false, true }
        from rejection in new[] { false, true }
        select route.Concat([streaming, explicitOptions, rejection]).ToArray();

    [TestMethod]
    [DynamicData(nameof(ChatRequests))]
    public async Task ChatOverloads_PreserveRouteAndRequestRegardlessOfMetadata(
        Provider type, ChatProtocol? protocol, Type adapter, string host, string path,
        bool streaming, bool explicitOptions, bool rejection)
    {
        RecordedRequest? previous = null;
        foreach (ModelInfo? descriptor in Descriptors())
        {
            int discoveryCalls = 0;
            using ScriptedHttpHandler handler = new((request, _) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    discoveryCalls++;
                    throw new InvalidOperationException("Discovery must not run during execution.");
                }
                return Task.FromResult(rejection
                    ? ScriptedHttpHandler.JsonResponse("""{"error":{"type":"invalid_request_error","message":"rejected","code":400}}""", HttpStatusCode.BadRequest)
                    : CloudRequestTests.Success(adapter == typeof(OpenAIResponsesChatClient) ? "Responses"
                        : adapter == typeof(OpenAICompletionsChatClient) ? "Completions"
                        : type == Provider.Google ? "Google" : "Messages", streaming));
            });
            using HttpClient http = new(handler);
            using IModelProvider provider = CreateProvider(type, protocol, http);
            using IChatClient client = descriptor is null ? provider.GetChatClient(CloudRequestTests.ModelId) : provider.GetChatClient(descriptor);
            Assert.AreEqual(adapter, client.GetType());
            Assert.AreSame(descriptor, client.GetService(typeof(ModelInfo)));
            ChatClientMetadata metadata = (ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!;
            Assert.AreEqual(type.ToString(), metadata.ProviderName);
            Assert.AreEqual(host, metadata.ProviderUri!.Host);
            Assert.AreEqual(CloudRequestTests.ModelId, metadata.DefaultModelId);
            Assert.IsEmpty(handler.Requests);

            ChatOptions? options = explicitOptions ? new()
            {
                Temperature = 0, TopP = 0, MaxOutputTokens = 123,
                Reasoning = new() { Effort = ReasoningEffort.Low },
                Tools = [AIFunctionFactory.Create(() => "ok", "lookup")]
            } : adapter == typeof(AnthropicMessagesChatClient) && type != Provider.OpenRouter
                ? new() { MaxOutputTokens = 123 } : null;
            if (rejection) await Assert.ThrowsAsync<Exception>(() => CloudRequestTests.Send(client, streaming, options));
            else await CloudRequestTests.Send(client, streaming, options);

            Assert.AreEqual(0, discoveryCalls);
            Assert.HasCount(1, handler.Requests, "Failures must not switch protocols or probe another route.");
            RecordedRequest captured = handler.Requests.Single();
            Assert.AreEqual(HttpMethod.Post, captured.Method);
            Assert.AreEqual(host, captured.Uri!.Host);
            string expectedPath = streaming && type == Provider.Google ? path.Replace(":generateContent", ":streamGenerateContent", StringComparison.Ordinal) : path;
            Assert.AreEqual(expectedPath, Uri.UnescapeDataString(captured.Uri.AbsolutePath));
            using JsonDocument body = JsonDocument.Parse(captured.Body!);
            if (type != Provider.Google) Assert.AreEqual(CloudRequestTests.ModelId, body.RootElement.GetProperty("model").GetString());
            if (previous is not null) Assert.AreEqual(previous, captured);
            previous = captured;
        }
    }

    [TestMethod]
    [DataRow(Provider.OpenAI, null)]
    [DataRow(Provider.OpenAI, 4)]
    [DataRow(Provider.Google, null)]
    [DataRow(Provider.Google, 4)]
    [DataRow(Provider.Azure, null)]
    [DataRow(Provider.Azure, 4)]
    public async Task EmbeddingOverloads_PreserveRouteAndRequestRegardlessOfMetadata(Provider type, int? dimensions)
    {
        RecordedRequest? previous = null;
        foreach (ModelInfo? descriptor in Descriptors())
        {
            using ScriptedHttpHandler handler = CloudRequestTests.Rejection();
            using HttpClient http = new(handler);
            using IModelProvider provider = CreateProvider(type, null, http);
            using IEmbeddingGenerator<string, Embedding<float>> generator = descriptor is null
                ? provider.GetEmbeddingGenerator(CloudRequestTests.ModelId) : provider.GetEmbeddingGenerator(descriptor);
            Assert.AreEqual(type == Provider.Google ? typeof(GoogleEmbeddingGenerator) : typeof(OpenAIEmbeddingGenerator), generator.GetType());
            Assert.AreSame(descriptor, generator.GetService(typeof(ModelInfo)));
            EmbeddingGeneratorMetadata metadata = (EmbeddingGeneratorMetadata)generator.GetService(typeof(EmbeddingGeneratorMetadata))!;
            Assert.AreEqual(type.ToString(), metadata.ProviderName);
            Assert.AreEqual(CloudRequestTests.ModelId, metadata.DefaultModelId);
            Assert.IsEmpty(handler.Requests);
            await Assert.ThrowsAsync<Exception>(() => generator.GenerateAsync(["first", "second"], new() { Dimensions = dimensions }));
            Assert.HasCount(1, handler.Requests);
            RecordedRequest captured = handler.Requests.Single();
            Assert.AreEqual(HttpMethod.Post, captured.Method);
            Assert.AreEqual(type switch { Provider.Azure => "azure.invalid", Provider.Google => "generativelanguage.googleapis.com", _ => "api.openai.com" }, captured.Uri!.Host);
            Assert.AreEqual(type switch
            {
                Provider.Azure => "/resource/openai/v1/embeddings",
                Provider.Google => "/v1/models/" + CloudRequestTests.ModelId + ":batchEmbedContents",
                _ => "/v1/embeddings"
            }, Uri.UnescapeDataString(captured.Uri.AbsolutePath));
            if (previous is not null) Assert.AreEqual(previous, captured);
            previous = captured;
        }
    }

    [TestMethod]
    [DataRow(Provider.OpenAI)]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.OpenRouter)]
    [DataRow(Provider.Azure)]
    public async Task ConfiguredCatalog_SnapshotsCallerListAndBypassesDiscoveryEvenOnRefresh(Provider type)
    {
        foreach (bool empty in new[] { false, true })
        {
            List<ModelInfo> models = empty ? [] : [new("production-chat") { Capabilities = new() { Chat = true } }];
            using ScriptedHttpHandler handler = new((request, _) => request.Method == HttpMethod.Get
                ? throw new InvalidOperationException("Remote enumeration must be bypassed.")
                : Task.FromResult(CloudRequestTests.Success(type is Provider.OpenAI or Provider.Azure ? "Responses"
                    : type == Provider.DeepSeek ? "Completions" : type == Provider.Google ? "Google" : "Messages", false)));
            using HttpClient http = new(handler);
            using IModelProvider provider = CreateProvider(type, null, http, models);
            models.Clear();
            models.Add(new("changed"));
            IReadOnlyList<ModelInfo> catalog = await provider.GetModelsAsync();
            Assert.HasCount(empty ? 0 : 1, catalog);
            if (!empty) Assert.AreEqual("production-chat", catalog[0].Id);
            Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ModelInfo>)catalog).Add(new("mutation")));
            Assert.AreSame(catalog, await provider.GetModelsAsync(refresh: true));
            Assert.AreSame(catalog, await provider.GetModelsAsync());
            using IChatClient client = provider.GetChatClient("another-deployment");
            Assert.AreEqual("another-deployment", ((ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!).DefaultModelId);
            await CloudRequestTests.Send(client, false, type == Provider.Anthropic ? new() { MaxOutputTokens = 123 } : null);
            Assert.HasCount(1, handler.Requests);
            Assert.AreEqual(HttpMethod.Post, handler.Requests.Single().Method);
        }
    }

    [TestMethod]
    public async Task AzureWithoutCatalogOrProject_OnlyDiscoveryIsUnsupportedAndArbitraryDeploymentStillExecutes()
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(CloudRequestTests.Success("Responses", false)));
        using HttpClient http = new(handler);
        using IModelProvider provider = CreateProvider(Provider.Azure, null, http);
        foreach (bool refresh in new[] { false, true })
        {
            NotSupportedException error = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => provider.GetModelsAsync(refresh));
            StringAssert.Contains(error.Message, "CloudProviderOptions.Models");
            StringAssert.Contains(error.Message, "CloudProviderOptions.FoundryProjectEndpoint");
        }
        using IChatClient client = provider.GetChatClient("arbitrary-deployment");
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hello")]);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task AzureEmbedding_ExecutesArbitraryDeploymentWithAbsentEmptyOrPopulatedCatalog(int catalogKind)
    {
        using ScriptedHttpHandler handler = CloudRequestTests.Rejection();
        using HttpClient http = new(handler);
        using IModelProvider provider = CreateProvider(Provider.Azure, ChatProtocol.Messages, http,
            catalogKind == 0 ? null : catalogKind == 1 ? [] : [new("listed-deployment")]);
        using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator("another-deployment");
        await Assert.ThrowsAsync<Exception>(() => generator.GenerateAsync(["input"]));
        Assert.HasCount(1, handler.Requests);
        RecordedRequest captured = handler.Requests.Single();
        Assert.AreEqual("/resource/openai/v1/embeddings", captured.Uri!.AbsolutePath);
        using JsonDocument body = JsonDocument.Parse(captured.Body!);
        Assert.AreEqual("another-deployment", body.RootElement.GetProperty("model").GetString());
    }

    [TestMethod]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.OpenRouter)]
    [DataRow(Provider.Azure)]
    public async Task ClientDisposal_DoesNotDisposeProviderOrCallerTransport(Provider type)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(CloudRequestTests.Success(
            type == Provider.Azure ? "Responses" : type == Provider.Google ? "Google" : "Messages", false)));
        using HttpClient http = new(handler);
        using IModelProvider provider = CreateProvider(type, null, http, []);
        ChatOptions? options = type == Provider.Anthropic ? new() { MaxOutputTokens = 123 } : null;
        using (IChatClient first = provider.GetChatClient(CloudRequestTests.ModelId))
        {
            await CloudRequestTests.Send(first, false, options);
        }
        using IChatClient second = provider.GetChatClient(new ModelInfo(CloudRequestTests.ModelId));
        await CloudRequestTests.Send(second, false, options);
        provider.Dispose();
        await CloudRequestTests.Send(second, false, options);
        Assert.HasCount(3, handler.Requests);
        Assert.IsFalse(handler.Disposed);
    }

    [TestMethod]
    [DataRow(Provider.OpenAI, "/gateway/responses")]
    [DataRow(Provider.Anthropic, "/gateway/v1/messages")]
    [DataRow(Provider.Google, "/gateway/v1/models/" + CloudRequestTests.ModelId + ":generateContent")]
    [DataRow(Provider.DeepSeek, "/gateway/chat/completions")]
    [DataRow(Provider.OpenRouter, "/gateway/v1/messages")]
    [DataRow(Provider.Azure, "/gateway/openai/v1/responses")]
    public async Task ConfiguredEndpoint_PreservesBasePathOnBothOverloads(Provider type, string path)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(CloudRequestTests.Success(
            type is Provider.OpenAI or Provider.Azure ? "Responses" : type == Provider.Google ? "Google"
                : type == Provider.DeepSeek ? "Completions" : "Messages", false)));
        using HttpClient http = new(handler);
        using IModelProvider provider = ((ModelProviderFactory)ModelProviderFactory.Default).CreateProvider(type, new CloudProviderOptions
        {
            ApiKey = "test-key", Endpoint = new Uri("https://proxy.invalid/gateway")
        }, http);
        using IChatClient byId = provider.GetChatClient(CloudRequestTests.ModelId);
        using IChatClient byDescriptor = provider.GetChatClient(new ModelInfo(CloudRequestTests.ModelId));
        ChatOptions? options = type == Provider.Anthropic ? new() { MaxOutputTokens = 123 } : null;
        await CloudRequestTests.Send(byId, false, options);
        await CloudRequestTests.Send(byDescriptor, false, options);
        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual(handler.Requests[0], handler.Requests[1]);
        Assert.AreEqual("proxy.invalid", handler.Requests[0].Uri!.Host);
        Assert.AreEqual(path, Uri.UnescapeDataString(handler.Requests[0].Uri!.AbsolutePath));
    }

    [TestMethod]
    [DataRow(Provider.OpenAI, ChatProtocol.Messages)]
    [DataRow(Provider.Anthropic, ChatProtocol.Responses)]
    [DataRow(Provider.Google, ChatProtocol.Interactions)]
    [DataRow(Provider.DeepSeek, ChatProtocol.Messages)]
    [DataRow(Provider.OpenRouter, ChatProtocol.GenerateContent)]
    [DataRow(Provider.Azure, ChatProtocol.GenerateContent)]
    [DataRow(Provider.OpenAI, (ChatProtocol)int.MaxValue)]
    public void UnsupportedProtocols_FailClearlyBeforeRequests(Provider type, ChatProtocol protocol)
    {
        using ScriptedHttpHandler handler = CloudRequestTests.Rejection();
        using HttpClient http = new(handler);
        NotSupportedException error = Assert.ThrowsExactly<NotSupportedException>(() => CreateProvider(type, protocol, http));
        StringAssert.Contains(error.Message, type.ToString());
        StringAssert.Contains(error.Message, protocol.ToString());
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    [DataRow(Provider.OpenAI)]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.OpenRouter)]
    [DataRow(Provider.Azure)]
    public void UnsupportedOperations_FailOnBothOverloadsWithoutRequests(Provider type)
    {
        using ScriptedHttpHandler handler = CloudRequestTests.Rejection();
        using HttpClient http = new(handler);
        using IModelProvider provider = CreateProvider(type, null, http);
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(new ModelInfo("id")));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker("id"));
        if (type is Provider.Anthropic or Provider.DeepSeek or Provider.OpenRouter)
        {
            Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator(new ModelInfo("id")));
            Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator("id"));
        }
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public void LocalIdOverloads_RejectBeforeExecutionFactoriesRun()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"simulacrum-provider-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            int executions = 0;
            using IModelProvider provider = new LLamaModelProvider(new() { ModelsDirectoryPath = directory },
                (_, _, _) => { executions++; throw new InvalidOperationException(); },
                (_, _) => { executions++; throw new InvalidOperationException(); },
                (_, _, _) => { executions++; throw new InvalidOperationException(); });
            Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient("id"));
            Assert.ThrowsExactly<NotSupportedException>(() => provider.GetEmbeddingGenerator("id"));
            Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker("id"));
            Assert.AreEqual(0, executions);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    private static IEnumerable<ModelInfo?> Descriptors() => CloudRequestTests.Descriptors().Select(model => model is null ? null : model with
    {
        Publisher = "conflicting-publisher", ContextLength = 1,
        SupportedChatProtocols = [ChatProtocol.Interactions],
        Capabilities = new() { Chat = false, Embeddings = false, Reranking = false, Functions = false }
    });

    private static IModelProvider CreateProvider(Provider type, ChatProtocol? protocol, HttpClient http, IReadOnlyList<ModelInfo>? models = null)
        => ((ModelProviderFactory)ModelProviderFactory.Default).CreateProvider(type, new CloudProviderOptions
        {
            ApiKey = "test-key", Endpoint = type == Provider.Azure ? new Uri("https://azure.invalid/resource") : null,
            ChatProtocol = protocol, Models = models
        }, http);
}
