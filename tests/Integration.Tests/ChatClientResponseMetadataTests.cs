using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Integration.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ChatClientResponseMetadataTests
{
    [TestMethod]
    public async Task GoogleSearch_SynthesizedPairAndCitationMatchGroundingMetadata()
    {
        ChatResponse response = await GetGoogleSearchResponseAsync();
        ChatMessage message = response.Messages.Single();
        Assert.IsNull(message.Contents.OfType<WebSearchToolCallContent>().Single().RawRepresentation);
        Assert.IsNull(message.Contents.OfType<WebSearchToolResultContent>().Single().RawRepresentation);

        ChatClientResponseTests.AssertBasicResponseMetadata(response, nameof(Provider.Google));

        TextContent text = message.Contents.OfType<TextContent>().Single(content => content.Text.Length != 0);
        CitationAnnotation citation = (CitationAnnotation)text.Annotations!.Single();
        Assert.AreEqual(new Uri("https://example.com/news"), citation.Url);
        Assert.AreEqual("News", citation.Title);
        Assert.AreEqual("Latest news", citation.Snippet);
        TextSpanAnnotatedRegion span = (TextSpanAnnotatedRegion)citation.AnnotatedRegions!.Single();
        Assert.AreEqual(0, span.StartIndex);
        Assert.AreEqual(11, span.EndIndex);
    }

    [TestMethod]
    [DataRow("grounding")]
    [DataRow("call")]
    [DataRow("result")]
    [DataRow("correlation")]
    [DataRow("queries")]
    [DataRow("sources")]
    [DataRow("title")]
    [DataRow("entry_point")]
    public async Task GoogleSearch_IncompleteMetadataFailsAssertions(string missing)
    {
        ChatResponse response = await GetGoogleSearchResponseAsync();
        IList<AIContent> contents = response.Messages[0].Contents;
        WebSearchToolCallContent call = contents.OfType<WebSearchToolCallContent>().Single();
        WebSearchToolResultContent result = contents.OfType<WebSearchToolResultContent>().Single();
        switch (missing)
        {
            case "grounding":
                response.AdditionalProperties!.Remove("google.grounding_metadata");
                break;
            case "call":
                contents.Remove(call);
                break;
            case "result":
                contents.Remove(result);
                break;
            case "correlation":
                contents[contents.IndexOf(result)] = new WebSearchToolResultContent("wrong-call")
                {
                    Outputs = result.Outputs,
                    AdditionalProperties = result.AdditionalProperties
                };
                break;
            case "queries":
                call.Queries = [];
                break;
            case "sources":
                result.Outputs = [];
                break;
            case "title":
                result.Outputs![0].AdditionalProperties!["title"] = "Wrong source";
                break;
            case "entry_point":
                result.AdditionalProperties!.Remove("google.search_entry_point");
                break;
        }

        Assert.ThrowsExactly<AssertFailedException>(() =>
            ChatClientResponseTests.AssertBasicResponseMetadata(response, nameof(Provider.Google)));
    }

    [TestMethod]
    public async Task GoogleSearch_OtherNativeContentStillRequiresRawRepresentation()
    {
        ChatResponse response = await GetGoogleSearchResponseAsync();
        FunctionCallContent functionCall = new("function-call", "weather", new Dictionary<string, object?>());
        response.Messages[0].Contents.Add(functionCall);

        Assert.ThrowsExactly<AssertFailedException>(() =>
            ChatClientResponseTests.AssertBasicResponseMetadata(response, nameof(Provider.Google)));

        functionCall.RawRepresentation = new Part
        {
            FunctionCall = new FunctionCall { Id = "function-call", Name = "weather", Args = new Dictionary<string, object>() }
        };
        ChatClientResponseTests.AssertBasicResponseMetadata(response, nameof(Provider.Google));
    }

    [TestMethod]
    public async Task NonGoogleOrMissingProvider_SearchItemsStillRequireRawRepresentation()
    {
        ChatResponse response = await GetGoogleSearchResponseAsync();
        Assert.ThrowsExactly<AssertFailedException>(() =>
            ChatClientResponseTests.AssertBasicResponseMetadata(response, nameof(Provider.OpenAI)));
        Assert.ThrowsExactly<AssertFailedException>(() =>
            ChatClientResponseTests.AssertBasicResponseMetadata(response, null));
    }

    private static async Task<ChatResponse> GetGoogleSearchResponseAsync()
    {
        // Repeated queries/sources and an invalid source URI exercise the informational
        // search contract without relying on a live model's decision to search.
        const string body = """
                            {
                              "responseId": "search-response",
                              "candidates": [{
                                "content": {"role": "model", "parts": [{"text": "Latest news."}]},
                                "finishReason": "STOP",
                                "groundingMetadata": {
                                  "webSearchQueries": ["North Bend news", "North Bend news", "North Bend events"],
                                  "searchEntryPoint": {"renderedContent": "<div>Search</div>"},
                                  "groundingChunks": [
                                    {"web": {"uri": "https://example.com/news", "title": "News"}},
                                    {"web": {"uri": "https://example.com/news", "title": "News"}},
                                    {"web": {"uri": "https://example.com/news", "title": "Events"}},
                                    {"web": {"uri": "bad url", "title": "Unresolved"}}
                                  ],
                                  "groundingSupports": [{
                                    "segment": {"startIndex": 0, "endIndex": 11, "text": "Latest news"},
                                    "groundingChunkIndices": [0]
                                  }]
                                }
                              }],
                              "usageMetadata": {"promptTokenCount": 10, "candidatesTokenCount": 2, "totalTokenCount": 12}
                            }
                            """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(body);
        using GoogleInteractionsChatClient client = new(new Client(
                vertexAI: false,
                apiKey: "test-key",
                httpOptions: new HttpOptions { RetryOptions = new HttpRetryOptions { Attempts = 1 } },
                clientOptions: new ClientOptions { HttpClientFactory = () => new HttpClient(handler, disposeHandler: false) }),
            Core.ModelRegistry.Google.Gemini4Hydrogen);
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Latest North Bend news")],
            new ChatOptions { Tools = [new HostedWebSearchTool()], ToolMode = ChatToolMode.Auto });
        Assert.HasCount(1, handler.Requests);
        return response;
    }
}
