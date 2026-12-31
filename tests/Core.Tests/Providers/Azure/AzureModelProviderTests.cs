using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text.Json;
using Azure.AI.Projects;
using global::Azure.Core;
using global::Azure.Identity;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Tests.Converters;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.Azure;

namespace Simulacrum.AI.Core.Tests.Providers.Azure;

[TestClass]
[TestCategory("Unit")]
public sealed class AzureModelProviderTests
{
    private static readonly Uri Project = new("https://foundry.invalid/api/projects/test-project");
    private static readonly Uri Resource = new("https://inference.invalid/resource/");

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task ConfiguredCatalog_TakesPrecedenceWithoutAuthentication(bool empty, bool withProject)
    {
        TestCredential credential = new() { Failure = new InvalidOperationException("Must not authenticate.") };
        using ScriptedHttpHandler handler = new((_, _) => throw new InvalidOperationException("Must not discover."));
        using HttpClient http = new(handler);
        List<ModelInfo> supplied = empty ? [] : [new("configured")];
        using IModelProvider provider = new AzureModelProvider(new()
        {
            ApiKey = "test-key", Endpoint = Resource, FoundryProjectEndpoint = withProject ? Project : null, Models = supplied
        }, http, credential);
        supplied.Clear();
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        Assert.HasCount(empty ? 0 : 1, models);
        Assert.AreSame(models, await provider.GetModelsAsync(refresh: true));
        using IChatClient chat = provider.GetChatClient("unlisted");
        using IEmbeddingGenerator<string, Embedding<float>> embeddings = provider.GetEmbeddingGenerator("unlisted");
        Assert.AreEqual(0, credential.Calls);
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task DiscoveryOnly_ListsAllPagesAndCachesImmutableRawMetadata()
    {
        TestCredential credential = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            $$"""{"value":[{{Deployment("Exact-Deployment", "Underlying model", "Publisher")}}, {"type":"future","name":"skip"}],"nextLink":"https://foundry.invalid/api/projects/test-project/deployments?next=2"}""",
            $$"""{"value":[{{Deployment("second", " ", " ")}}]}""");
        using HttpClient http = new(handler);
        using IModelProvider provider = new AzureModelProvider(new() { ApiKey = "", FoundryProjectEndpoint = Project },
            credential: credential, discoveryTransport: new HttpClientPipelineTransport(http));
        Assert.AreEqual(0, credential.Calls);
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
        CollectionAssert.AreEqual(new[] { "Exact-Deployment", "second" }, models.Select(model => model.Id).ToArray());
        Assert.AreEqual("Underlying model", models[0].Name);
        Assert.AreEqual("Publisher", models[0].Publisher);
        Assert.AreEqual("second", models[1].Name);
        Assert.IsNull(models[1].Publisher);
        AssertUnknown(models[0]);
        Assert.AreEqual("2026-01", models[0].Properties!["modelVersion"]);
        Assert.AreEqual("connection", models[0].Properties!["connectionName"]);
        IReadOnlyDictionary<string, string> raw = (IReadOnlyDictionary<string, string>)models[0].Properties!["capabilities"];
        Assert.AreEqual("TRUE", raw["chatCompletion"]);
        Assert.AreEqual("8192", raw["maxContextWindowTokens"]);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, string>)raw).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ModelInfo>)models).Clear());
        Assert.AreSame(models, await provider.GetModelsAsync());
        Assert.HasCount(2, handler.Requests);
        Assert.IsTrue(credential.Calls > 0);
        Assert.AreEqual("/api/projects/test-project/deployments", handler.Requests[0].Uri!.AbsolutePath);
        StringAssert.Contains(handler.Requests[1].Uri!.Query, "next=2");
        Assert.IsTrue(handler.Requests.All(request => request.Authorization == "Bearer offline-token"));
        foreach (Action create in new Action[]
        {
            () => provider.GetChatClient("deployment"), () => provider.GetChatClient(models[0]),
            () => provider.GetEmbeddingGenerator("deployment"), () => provider.GetEmbeddingGenerator(models[0])
        })
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(create);
            StringAssert.Contains(error.Message, "API key and resource endpoint");
            StringAssert.Contains(error.Message, "AZURE_OPENAI_API_KEY");
        }
    }

    [TestMethod]
    public void Conversion_CopiesCapabilityDictionaryAndPreservesExactId()
    {
        Dictionary<string, string> capabilities = new() { ["futureFlag"] = "uninterpreted" };
        ModelDeployment deployment = AzureAIProjectsModelFactory.ModelDeployment(
            name: " Exact-ID ", modelName: "", modelPublisher: "", capabilities: capabilities);
        ModelInfo model = AzureModelProvider.ConvertDeployment(deployment);
        capabilities["futureFlag"] = "changed";
        Assert.AreEqual(" Exact-ID ", model.Id);
        Assert.AreEqual(model.Id, model.Name);
        Assert.IsNull(model.Publisher);
        AssertUnknown(model);
        Assert.AreEqual("uninterpreted", ((IReadOnlyDictionary<string, string>)model.Properties!["capabilities"])["futureFlag"]);
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("\"\"")]
    [DataRow("\" \"")]
    public async Task MalformedIdentifiers_FailWithoutCachingPartialResults(string identifier)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            $$"""{"value":[{{Deployment("valid")}}, {"type":"{{AIProjectDeploymentType.ModelDeployment}}","name":{{identifier}}}]}""",
            $$"""{"value":[{{Deployment("recovered")}}]}""");
        using HttpClient http = new(handler);
        using IModelProvider provider = Create(http);
        await Assert.ThrowsExactlyAsync<JsonException>(() => provider.GetModelsAsync());
        Assert.AreEqual("recovered", (await provider.GetModelsAsync()).Single().Id);
    }

    [TestMethod]
    public async Task EmptyResults_AreCachedAndRefreshReusesCredentialAndClient()
    {
        TestCredential credential = new();
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{\"value\":[]}", $$"""{"value":[{{Deployment("new")}}]}""");
        using HttpClient http = new(handler);
        using IModelProvider provider = Create(http, credential);
        IReadOnlyList<ModelInfo> initial = await provider.GetModelsAsync();
        Assert.IsEmpty(initial);
        int authentications = credential.Calls;
        Assert.AreSame(initial, await provider.GetModelsAsync());
        Assert.AreEqual(authentications, credential.Calls);
        Assert.AreEqual("new", (await provider.GetModelsAsync(refresh: true)).Single().Id);
        Assert.IsTrue(credential.Calls > 0);
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    public async Task FailedRefresh_PreservesSnapshotAndCanRecover()
    {
        int calls = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++calls == 2
            ? ScriptedHttpHandler.JsonResponse("{\"error\":{\"message\":\"denied\"}}", HttpStatusCode.Forbidden)
            : ScriptedHttpHandler.JsonResponse($$"""{"value":[{{Deployment(calls == 1 ? "old" : "new")}}]}""")));
        using HttpClient http = new(handler);
        using IModelProvider provider = Create(http);
        IReadOnlyList<ModelInfo> initial = await provider.GetModelsAsync();
        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync(refresh: true));
        Assert.IsInstanceOfType<ClientResultException>(error.InnerException);
        Assert.AreSame(initial, await provider.GetModelsAsync());
        Assert.AreEqual("new", (await provider.GetModelsAsync(refresh: true)).Single().Id);
        Assert.AreEqual("old", initial.Single().Id);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AuthenticationFailure_PreservesCauseAndExplainsCliLogin(bool unavailable)
    {
        AuthenticationFailedException cause = unavailable ? new CredentialUnavailableException("CLI missing") : new AuthenticationFailedException("Expired login");
        TestCredential credential = new() { Failure = cause };
        using ScriptedHttpHandler handler = new((_, _) => throw new InvalidOperationException("No HTTP request expected."));
        using HttpClient http = new(handler);
        using IModelProvider provider = Create(http, credential);
        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync());
        Assert.AreSame(cause, error.InnerException);
        StringAssert.Contains(error.Message, "Install Azure CLI");
        StringAssert.Contains(error.Message, "az login");
        StringAssert.Contains(error.Message, "az account set");
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized, "authentication was rejected")]
    [DataRow(HttpStatusCode.Forbidden, "permission to list deployments")]
    [DataRow(HttpStatusCode.NotFound, null)]
    public async Task ServiceFailures_DistinguishAuthenticationAuthorizationAndOtherErrors(HttpStatusCode status, string? diagnostic)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse("{\"error\":{\"message\":\"failed\"}}", status)));
        using HttpClient http = new(handler);
        using IModelProvider provider = Create(http);
        if (diagnostic is null)
        {
            ClientResultException error = await Assert.ThrowsExactlyAsync<ClientResultException>(() => provider.GetModelsAsync());
            Assert.AreEqual((int)status, error.Status);
        }
        else
        {
            InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync());
            StringAssert.Contains(error.Message, diagnostic);
            Assert.AreEqual((int)status, ((ClientResultException)error.InnerException!).Status);
        }
    }

    [TestMethod]
    public async Task Cancellation_BeforeDiscoveryAndBetweenPagesDoesNotCachePartialResults()
    {
        using CancellationTokenSource cancellation = new();
        TestCredential credential = new();
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) =>
        {
            if (++requests == 1)
            {
                cancellation.Cancel();
                return Task.FromResult(ScriptedHttpHandler.JsonResponse($$"""{"value":[{{Deployment("partial")}}],"nextLink":"https://foundry.invalid/api/projects/test-project/deployments?next=2"}"""));
            }
            return Task.FromResult(ScriptedHttpHandler.JsonResponse($$"""{"value":[{{Deployment("complete")}}]}"""));
        });
        using HttpClient http = new(handler);
        using IModelProvider provider = Create(http, credential);
        using CancellationTokenSource alreadyCancelled = new();
        alreadyCancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(cancellationToken: alreadyCancelled.Token));
        Assert.AreEqual(0, credential.Calls);
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(cancellationToken: cancellation.Token));
        Assert.AreEqual("complete", (await provider.GetModelsAsync()).Single().Id);
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(cancellationToken: cancellation.Token));
    }

    [TestMethod]
    public async Task CredentialCancellation_PropagatesUnchanged()
    {
        using CancellationTokenSource cancellation = new();
        OperationCanceledException cause = new("cancelled by credential", cancellation.Token);
        using ScriptedHttpHandler handler = new((_, _) => throw new InvalidOperationException());
        using HttpClient http = new(handler);
        using IModelProvider provider = Create(http, new TestCredential { Failure = cause, OnGetToken = cancellation.Cancel });
        Assert.AreSame(cause, await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => provider.GetModelsAsync(cancellationToken: cancellation.Token)));
    }

    [TestMethod]
    [DataRow(ChatProtocol.Responses, "/resource/openai/v1/responses", "Responses")]
    [DataRow(ChatProtocol.ChatCompletions, "/resource/openai/v1/chat/completions", "Completions")]
    [DataRow(ChatProtocol.Messages, "/resource/anthropic/v1/messages", "Messages")]
    public async Task DiscoveredIds_UseIndependentInferenceEndpointAndExplicitProtocol(ChatProtocol protocol, string path, string adapter)
    {
        using ScriptedHttpHandler handler = new((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? ScriptedHttpHandler.JsonResponse($$"""{"value":[{{Deployment("Exact-Deployment", "different-model", "conflicting-publisher")}}]}""")
            : request.RequestUri!.AbsolutePath.EndsWith("embeddings", StringComparison.Ordinal)
                ? ScriptedHttpHandler.JsonResponse("{\"error\":{\"message\":\"rejected\"}}", HttpStatusCode.BadRequest)
                : CloudRequestTests.Success(adapter, false)));
        using HttpClient http = new(handler);
        TestCredential credential = new();
        using IModelProvider provider = new AzureModelProvider(new()
        {
            ApiKey = "test-key", Endpoint = Resource, FoundryProjectEndpoint = Project, ChatProtocol = protocol
        }, http, credential);
        ModelInfo discovered = (await provider.GetModelsAsync()).Single();
        using IChatClient chat = provider.GetChatClient(discovered);
        await chat.GetResponseAsync([new(ChatRole.User, "hello")], protocol == ChatProtocol.Messages ? new() { MaxOutputTokens = 32 } : null);
        using IEmbeddingGenerator<string, Embedding<float>> embeddings = provider.GetEmbeddingGenerator(discovered);
        await Assert.ThrowsAsync<Exception>(() => embeddings.GenerateAsync(["hello"]));
        Assert.HasCount(3, handler.Requests);
        Assert.AreEqual("foundry.invalid", handler.Requests[0].Uri!.Host);
        Assert.AreEqual(path, handler.Requests[1].Uri!.AbsolutePath);
        Assert.AreEqual("/resource/openai/v1/embeddings", handler.Requests[2].Uri!.AbsolutePath);
        foreach (RecordedRequest request in handler.Requests.Skip(1))
        {
            Assert.AreEqual("inference.invalid", request.Uri!.Host);
            using JsonDocument body = JsonDocument.Parse(request.Body!);
            Assert.AreEqual(discovered.Id, body.RootElement.GetProperty("model").GetString());
        }
    }

    [TestMethod]
    public async Task InferenceWithProject_NeverAuthenticatesUntilDiscovery()
    {
        TestCredential credential = new() { Failure = new InvalidOperationException("Must not authenticate.") };
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(CloudRequestTests.Success("Responses", false)));
        using HttpClient http = new(handler);
        using IModelProvider provider = new AzureModelProvider(new()
        {
            ApiKey = "test-key", Endpoint = Resource, FoundryProjectEndpoint = Project
        }, http, credential);
        using IChatClient chat = provider.GetChatClient("unlisted");
        await chat.GetResponseAsync([new(ChatRole.User, "hello")]);
        Assert.AreEqual(0, credential.Calls);
        provider.Dispose();
        Assert.IsFalse(handler.Disposed);
    }

    [TestMethod]
    [DataRow("http://foundry.invalid/api/projects/project")]
    [DataRow("/api/projects/project")]
    [DataRow("https://user:password@foundry.invalid/api/projects/project")]
    [DataRow("https://foundry.invalid/api/projects/project?query=value")]
    [DataRow("https://foundry.invalid/api/projects/project#fragment")]
    [DataRow("https://foundry.invalid/")]
    [DataRow("https://foundry.invalid/api/projects/")]
    [DataRow("https://foundry.invalid/api/projects/%20")]
    [DataRow("https://foundry.invalid/api/projects/a%2Fb")]
    [DataRow("https://foundry.invalid/api/projects/project/deployments")]
    public void InvalidProjectEndpoints_AreRejected(string endpoint)
    {
        ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider(Provider.Azure,
            new CloudProviderOptions { ApiKey = "", FoundryProjectEndpoint = new Uri(endpoint, UriKind.RelativeOrAbsolute) }));
        StringAssert.Contains(error.Message, "FoundryProjectEndpoint");
    }

    [TestMethod]
    [DataRow(Provider.OpenAI)]
    [DataRow(Provider.Anthropic)]
    [DataRow(Provider.Google)]
    [DataRow(Provider.DeepSeek)]
    [DataRow(Provider.OpenRouter)]
    [DataRow(Provider.LLama)]
    public void NonAzureProviders_RejectProjectEndpoints(Provider provider)
    {
        ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider(provider,
            new CloudProviderOptions { ApiKey = "key", FoundryProjectEndpoint = Project }));
        StringAssert.Contains(error.Message, "only by Azure");
    }

    private static AzureModelProvider Create(HttpClient http, TestCredential? credential = null) => new(
        new() { ApiKey = "", FoundryProjectEndpoint = Project }, http, credential ?? new TestCredential());

    private static string Deployment(string id, string model = "model", string publisher = "publisher") => JsonSerializer.Serialize(new
    {
        type = AIProjectDeploymentType.ModelDeployment.ToString(), name = id, modelName = model, modelPublisher = publisher,
        modelVersion = "2026-01", connectionName = "connection",
        capabilities = new { chatCompletion = "TRUE", maxContextWindowTokens = "8192" }
    });

    private static void AssertUnknown(ModelInfo model)
    {
        Assert.AreEqual(new ModelCapabilities(), model.Capabilities);
        Assert.IsNull(model.ContextLength);
        Assert.IsNull(model.MaxOutputTokens);
        Assert.IsNull(model.SupportedChatProtocols);
        Assert.IsNull(model.Reasoning.IsSupported);
        Assert.IsNull(model.Embedding);
        Assert.IsNull(model.InputModality);
        Assert.IsNull(model.OutputModality);
    }

    private sealed class TestCredential : TokenCredential
    {
        internal int Calls { get; private set; }
        internal Exception? Failure { get; init; }
        internal Action? OnGetToken { get; init; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            this.Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            this.OnGetToken?.Invoke();
            if (this.Failure is { } failure) throw failure;
            return new AccessToken("offline-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(this.GetToken(requestContext, cancellationToken));
    }
}
