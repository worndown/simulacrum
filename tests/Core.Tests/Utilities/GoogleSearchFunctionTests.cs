using System.Text.Json;
using Google.Apis.CustomSearchAPI.v1;
using Google.Apis.Http;
using Google.Apis.Services;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Tools.Web;
using Simulacrum.AI.Tools.Web.Search;

namespace Simulacrum.AI.Core.Tests.Utilities;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleSearchFunctionTests
{
    [TestMethod]
    [DataRow("""{"query":" weather ","pastDays":7,"sort":"date","numResults":3}""", "w1", "date", "3")]
    [DataRow("""{"query":"weather"}""", null, null, "5")]
    [DataRow("""{"query":"weather","pastDays":null,"sort":null,"numResults":null}""", null, null, "5")]
    [DataRow("""{"query":"weather","pastDays":0,"numResults":0}""", null, null, "1")]
    [DataRow("""{"query":"weather","numResults":99}""", null, null, "10")]
    public async Task InvokeAsync_GoogleMappedArguments_PreserveSearchOptionsAndLimits(
        string json, string? dateRestrict, string? sort, string num)
    {
        AIFunctionArguments arguments = await MapArgumentsAsync(json);
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"items":[]}""");
        using GoogleSearchFunction search = CreateSearch(handler);

        object? result = await search.InvokeAsync(arguments, CancellationToken.None);

        Assert.IsEmpty((List<WebContent>)result!);
        AssertSearchRequest(handler.Requests.Single(), dateRestrict, sort, num);
    }

    [TestMethod]
    [DataRow(0, 3, null, "3")]
    [DataRow(7, 3, "w1", "3")]
    [DataRow(30, 3, "m1", "3")]
    [DataRow(365, 3, "y1", "3")]
    [DataRow(0, 0, null, "1")]
    [DataRow(0, -3, null, "1")]
    [DataRow(0, 99, null, "10")]
    public async Task InvokeAsync_JsonNumericArguments_PreserveSearchOptionsAndLimits(
        int pastDays, int numResults, string? dateRestrict, string num)
    {
        AIFunctionArguments arguments = new()
        {
            ["query"] = " weather ",
            ["pastDays"] = JsonSerializer.SerializeToElement(pastDays),
            ["sort"] = "date",
            ["numResults"] = JsonSerializer.SerializeToElement(numResults)
        };
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"items":[]}""");
        using GoogleSearchFunction search = CreateSearch(handler);

        object? result = await search.InvokeAsync(arguments, CancellationToken.None);

        Assert.IsEmpty((List<WebContent>)result!);
        AssertSearchRequest(handler.Requests.Single(), dateRestrict, "date", num);
    }

    [TestMethod]
    [DataRow(1, 0)]
    [DataRow(1, -3)]
    [DataRow(10, 99)]
    public async Task InvokeAsync_ClampedJsonResultCount_ReusesCachedQuery(int clampedCount, int requestedCount)
    {
        AIFunctionArguments arguments = new()
        {
            ["query"] = "weather",
            ["numResults"] = clampedCount
        };
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"items":[]}""", """{"items":[]}""");
        using GoogleSearchFunction search = CreateSearch(handler);
        await search.InvokeAsync(arguments, CancellationToken.None);
        arguments["numResults"] = JsonSerializer.SerializeToElement(requestedCount);

        object? result = await search.InvokeAsync(arguments, CancellationToken.None);

        Assert.IsEmpty((List<WebContent>)result!);
        Assert.HasCount(1, handler.Requests);
        AssertSearchRequest(handler.Requests.Single(), null, null, clampedCount.ToString());
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("""{"query":""}""")]
    [DataRow("""{"query":"  "}""")]
    [DataRow("""{"query":null}""")]
    [DataRow("""{"query":7}""")]
    [DataRow("""{"query":{"value":"weather"}}""")]
    public async Task InvokeAsync_MissingOrInvalidGoogleQuery_FailsBeforeSearchRequest(string json)
    {
        AIFunctionArguments arguments = await MapArgumentsAsync(json);
        using ScriptedHttpHandler handler = new((_, _) => throw new AssertFailedException("Invalid queries must not issue a search request."));
        using GoogleSearchFunction search = CreateSearch(handler);

        ArgumentException error = await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await search.InvokeAsync(arguments, CancellationToken.None));

        Assert.AreEqual("arguments", error.ParamName);
        StringAssert.StartsWith(error.Message, "Missing search query value.");
        Assert.IsEmpty(handler.Requests);
    }

    private static void AssertSearchRequest(RecordedRequest request, string? dateRestrict, string? sort, string num)
    {
        Dictionary<string, string> query = request.Uri!.Query.TrimStart('?').Split('&')
            .Select(part => part.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
        Assert.AreEqual("weather", query["q"]);
        Assert.AreEqual("test-engine", query["cx"]);
        Assert.AreEqual(num, query["num"]);
        Assert.AreEqual(dateRestrict, query.GetValueOrDefault("dateRestrict"));
        Assert.AreEqual(sort, query.GetValueOrDefault("sort"));
    }

    private static async Task<AIFunctionArguments> MapArgumentsAsync(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(GoogleTestSupport.Response(
            """[{"functionCall":{"id":"call1","name":"web_search","args":ARGS}}]"""
                .Replace("ARGS", json, StringComparison.Ordinal)));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Search for weather.")]);
        return new AIFunctionArguments(response.Messages.Single().Contents.OfType<FunctionCallContent>().Single().Arguments);
    }

    private static GoogleSearchFunction CreateSearch(ScriptedHttpHandler handler)
        => new("test-engine", new CustomSearchAPIService(new BaseClientService.Initializer
        {
            ApiKey = "test-key",
            HttpClientInitializer = new ScriptedInitializer(handler)
        }), logger: null);

    private sealed class ScriptedInitializer(ScriptedHttpHandler handler) : IConfigurableHttpClientInitializer
    {
        public void Initialize(ConfigurableHttpClient httpClient)
        {
            HttpMessageHandler original = httpClient.MessageHandler.InnerHandler!;
            httpClient.MessageHandler.InnerHandler = handler;
            original.Dispose();
        }
    }
}