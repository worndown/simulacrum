using Google.Apis.CustomSearchAPI.v1;
using Google.Apis.Http;
using Google.Apis.Services;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Tests.Providers;
using Simulacrum.AI.Web;
using Simulacrum.AI.Web.Search;

namespace Simulacrum.AI.Tests.Utilities;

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
        RecordedRequest request = handler.Requests.Single();
        Dictionary<string, string> query = request.Uri!.Query.TrimStart('?').Split('&')
            .Select(part => part.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
        Assert.AreEqual("weather", query["q"]);
        Assert.AreEqual("test-engine", query["cx"]);
        Assert.AreEqual(num, query["num"]);
        Assert.AreEqual(dateRestrict, query.GetValueOrDefault("dateRestrict"));
        Assert.AreEqual(sort, query.GetValueOrDefault("sort"));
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

        ArgumentException error = await Assert.ThrowsExactlyAsync<ArgumentException>(
            async () => await search.InvokeAsync(arguments, CancellationToken.None));

        Assert.AreEqual("arguments", error.ParamName);
        StringAssert.StartsWith(error.Message, "Missing search query value.");
        Assert.IsEmpty(handler.Requests);
    }

    private static async Task<AIFunctionArguments> MapArgumentsAsync(string json)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(GoogleTestSupport.Response(
            """[{"functionCall":{"id":"call1","name":"web_search","args":ARGS}}]"""
                .Replace("ARGS", json, StringComparison.Ordinal)));
        using var client = GoogleTestSupport.ChatClient(handler);
        ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "Search for weather.")]);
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
