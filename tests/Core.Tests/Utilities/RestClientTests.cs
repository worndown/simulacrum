using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests.Utilities;

[TestClass]
[TestCategory("Unit")]
public sealed class RestClientTests
{
    private static readonly Uri BaseUri = new("https://example.invalid/api/v1/");

    [TestMethod]
    [DataRow("models?offset=100&limit=100")]
    [DataRow("/api/v1/models?offset=100&limit=100")]
    [DataRow("https://example.invalid/api/v1/models?offset=100&limit=100")]
    public async Task GetResolvesEndpointAndDeserializesTypedResponse(string endpoint)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[{"id":"provider/model"}]}""");
        using HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://unused.invalid/") };
        using RestClient client = new(BaseUri, "test-key", httpClient);
        TestResponse response = await client.SendAsync<TestResponse>(HttpMethod.Get, endpoint);

        Assert.AreEqual("provider/model", response.Data![0].Id);
        Assert.HasCount(1, handler.Requests);
        RecordedRequest request = handler.Requests[0];
        Assert.AreEqual(HttpMethod.Get, request.Method);
        Assert.AreEqual(new Uri("https://example.invalid/api/v1/models?offset=100&limit=100"), request.Uri);
        Assert.AreEqual("Bearer test-key", request.Authorization);
        Assert.AreEqual("application/json", request.Accept);
        Assert.IsNull(request.Body);
        Assert.AreEqual(new Uri("https://unused.invalid/"), httpClient.BaseAddress);
        Assert.IsNull(httpClient.DefaultRequestHeaders.Authorization);
    }

    [TestMethod]
    public async Task PostSerializesJsonBodyAndReadsAnotherResponseType()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"remaining":12.5,"unknown":true}""");
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        JsonElement response = await client.SendAsync<JsonElement>(
            HttpMethod.Post, "/api/v1/credits", new { Model = "provider/model", max_tokens = 100 });

        Assert.AreEqual(12.5, response.GetProperty("remaining").GetDouble());
        RecordedRequest request = handler.Requests[0];
        Assert.AreEqual(HttpMethod.Post, request.Method);
        Assert.AreEqual(new Uri("https://example.invalid/api/v1/credits"), request.Uri);
        Assert.AreEqual("application/json", request.ContentType);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.AreEqual("provider/model", body.RootElement.GetProperty("model").GetString());
        Assert.AreEqual(100, body.RootElement.GetProperty("max_tokens").GetInt32());
    }

    [TestMethod]
    public async Task ClientsSharingHttpClientUseTheirOwnBaseUriAndAuthentication()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{}", "{}");
        using HttpClient httpClient = new(handler);
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "existing-key");
        using RestClient first = new(BaseUri, "first-key", httpClient);
        using RestClient second = new(new Uri("https://second.invalid/v2/"), "second-key", httpClient);
        await first.SendAsync<JsonElement>(HttpMethod.Get, "models");
        await second.SendAsync<JsonElement>(HttpMethod.Get, "models");

        Assert.AreEqual("Bearer first-key", handler.Requests[0].Authorization);
        Assert.AreEqual("Bearer second-key", handler.Requests[1].Authorization);
        Assert.AreEqual(new Uri("https://example.invalid/api/v1/models"), handler.Requests[0].Uri);
        Assert.AreEqual(new Uri("https://second.invalid/v2/models"), handler.Requests[1].Uri);
        Assert.AreEqual("Bearer existing-key", httpClient.DefaultRequestHeaders.Authorization.ToString());
    }

    [TestMethod]
    [DataRow("https://alternate.invalid/service/v2/", "items", "https://alternate.invalid/service/v2/items")]
    [DataRow("http://localhost:1234/v1/", "items", "http://localhost:1234/v1/items")]
    [DataRow("http://localhost:1234/v1/", "http://localhost:1234/v1/items", "http://localhost:1234/v1/items")]
    [DataRow("https://example.invalid/api/v1", "items", "https://example.invalid/api/items")]
    public async Task RequestUsesConfiguredBaseUri(string baseUri, string endpoint, string expectedUri)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{}");
        using HttpClient httpClient = new(handler);
        using RestClient client = new(new Uri(baseUri), "test-key", httpClient);
        await client.SendAsync<JsonElement>(HttpMethod.Get, endpoint);

        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(new Uri(expectedUri), handler.Requests[0].Uri);
        Assert.AreEqual("Bearer test-key", handler.Requests[0].Authorization);
    }

    [TestMethod]
    [DataRow("https://other.invalid/api/v1/models")]
    [DataRow("//other.invalid/api/v1/models")]
    [DataRow("http://example.invalid/api/v1/models")]
    [DataRow("https://example.invalid:444/api/v1/models")]
    [DataRow("https://user@example.invalid/api/v1/models")]
    [DataRow("")]
    [DataRow(" ")]
    public async Task InvalidEndpointFailsBeforeSendingRequest(string endpoint)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson();
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync<JsonElement>(HttpMethod.Get, endpoint));
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    [DataRow(401)]
    [DataRow(404)]
    [DataRow(429)]
    [DataRow(500)]
    [DataRow(503)]
    public async Task HttpFailurePreservesStatusAndDoesNotRetry(int statusCode)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            ScriptedHttpHandler.JsonResponse("not JSON", (HttpStatusCode)statusCode)));
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendAsync<TestResponse>(HttpMethod.Get, "models"));
        Assert.AreEqual((HttpStatusCode)statusCode, error.StatusCode);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("null")]
    [DataRow("{")]
    [DataRow("[]")]
    [DataRow("{\"data\":\"wrong shape\"}")]
    public async Task InvalidJsonResponseThrows(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        await Assert.ThrowsAsync<JsonException>(
            () => client.SendAsync<TestResponse>(HttpMethod.Get, "models"));
    }

    [TestMethod]
    public async Task JsonNullIsAlsoRejectedForRawJsonResponseTypes()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("null", "null");
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        await Assert.ThrowsAsync<JsonException>(() => client.SendAsync<JsonElement>(HttpMethod.Get, "models"));
        await Assert.ThrowsAsync<JsonException>(() => client.SendAsync<JsonDocument>(HttpMethod.Get, "models"));
    }

    [TestMethod]
    public async Task PreCancelledRequestDoesNotReachHttpHandler()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson();
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.SendAsync<JsonElement>(
            HttpMethod.Get, "models", cancellationToken: cancellation.Token));
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task CancellationReachesPendingHttpRequest()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ScriptedHttpHandler handler = new(async (_, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ScriptedHttpHandler.JsonResponse("{}");
        });
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        using CancellationTokenSource cancellation = new();
        Task<JsonElement> pending = client.SendAsync<JsonElement>(HttpMethod.Get, "models", cancellationToken: cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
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
    public async Task CancellationDuringJsonReadingDisposesResponseStream()
    {
        using BlockingReadStream stream = new();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }));
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        using CancellationTokenSource cancellation = new();
        Task<JsonElement> pending = client.SendAsync<JsonElement>(HttpMethod.Get, "models", cancellationToken: cancellation.Token);
        try
        {
            await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(stream.Disposed);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    [TestMethod]
    [DataRow(200, "{}")]
    [DataRow(200, "{")]
    [DataRow(500, "error")]
    public async Task ResponseContentIsDisposedOnSuccessAndFailure(int statusCode, string json)
    {
        using TrackingContent content = new(json);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            new HttpResponseMessage((HttpStatusCode)statusCode) { Content = content }));
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        if (statusCode != 200)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync<JsonElement>(HttpMethod.Get, "models"));
        }
        else if (json == "{")
        {
            await Assert.ThrowsAsync<JsonException>(() => client.SendAsync<JsonElement>(HttpMethod.Get, "models"));
        }
        else
        {
            await client.SendAsync<JsonElement>(HttpMethod.Get, "models");
        }
        Assert.IsTrue(content.Disposed);
    }

    [TestMethod]
    public async Task DisposingClientLeavesInjectedHttpClientUsable()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("{}");
        using HttpClient httpClient = new(handler);
        using RestClient client = new(BaseUri, "test-key", httpClient);
        client.Dispose();
        client.Dispose();
        Assert.IsFalse(handler.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.SendAsync<JsonElement>(HttpMethod.Get, "models"));
        using HttpResponseMessage response = await httpClient.GetAsync("https://example.invalid/api/v1/models");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    public async Task DisposingClientWithOwnedHttpClientIsIdempotentAndPreventsRequests()
    {
        using RestClient client = new(BaseUri, "test-key");
        client.Dispose();
        client.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.SendAsync<JsonElement>(HttpMethod.Get, "models"));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" ")]
    public void MissingApiKeyIsRejected(string? apiKey)
        => Assert.Throws<ArgumentException>(() => new RestClient(BaseUri, apiKey!));

    [TestMethod]
    public void NullBaseUriIsRejected()
    {
        ArgumentNullException error = Assert.Throws<ArgumentNullException>(() => new RestClient(null!, "test-key"));
        Assert.AreEqual("baseUri", error.ParamName);
    }

    [TestMethod]
    [DataRow("api/v1/")]
    [DataRow("ftp://example.invalid/api/v1/")]
    [DataRow("file:///api/v1/")]
    [DataRow("https://user@example.invalid/api/v1/")]
    public void InvalidBaseUriIsRejected(string baseUri)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => new RestClient(new Uri(baseUri, UriKind.RelativeOrAbsolute), "test-key"));
        Assert.AreEqual("baseUri", error.ParamName);
    }

    private sealed record TestResponse(TestItem[]? Data);

    private sealed record TestItem(string Id);
}
