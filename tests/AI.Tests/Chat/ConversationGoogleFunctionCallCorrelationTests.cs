using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Providers;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.GoogleInteractionsTestSupport;

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleFunctionCallCorrelationTests
{
    public static IEnumerable<object[]> AutomaticCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool restore in new[] { false, true })
        foreach (string secondId in new[] { "omitted", "\"\"", "\"native-second\"" })
            yield return [streaming, restore, secondId];
    }

    [TestMethod]
    [DynamicData(nameof(AutomaticCases))]
    public async Task AutomaticInvocation_RunsBothToolsOnceAndReplaysRestoredHistory(bool streaming, bool restore, string secondId)
    {
        List<string> invoked = [];
        ChatOptions options = Options(invoked);
        string initial = Envelope(FunctionCandidate("STOP", FunctionPart("first", value: "one"), FunctionPart("second", secondId, "two")));
        using ScriptedHttpHandler handler = HandlerForTurns(streaming, initial);
        using IChatClient google = ChatClient(handler);
        using IChatClient client = new ResponseAdapter(google, streaming, restore);
        Conversation conversation = new(client) { AutoInvokeTools = true };

        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("run both"), options);

        CollectionAssert.AreEqual(new[] { "first:one", "second:two" }, invoked);
        Assert.HasCount(2, responses);
        Assert.HasCount(2, handler.Requests);
        FunctionCallContent[] calls = conversation.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray();
        FunctionResultContent[] results = conversation.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().ToArray();
        AssertCallsAndResults(calls, results);
        AssertRequest(handler.Requests[1].Body!, secondId);
        Assert.AreEqual("done", conversation.Messages[^1].Text);

        Conversation restored = Rehydrate(conversation, google);
        FunctionCallContent[] restoredCalls = restored.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray();
        CollectionAssert.AreEqual(calls.Select(call => call.CallId).ToArray(), restoredCalls.Select(call => call.CallId).ToArray());
        Assert.IsTrue(restoredCalls.All(call => call.RawRepresentation is null));
        await restored.CompleteAsync(Chat.User("continue"), options);
        Assert.HasCount(3, handler.Requests);
        AssertRequest(handler.Requests[2].Body!, secondId);
        CollectionAssert.AreEqual(new[] { "first:one", "second:two" }, invoked);
    }

    [TestMethod]
    [DataRow(false, "omitted")]
    [DataRow(true, "omitted")]
    [DataRow(false, "\"native-second\"")]
    [DataRow(true, "\"native-second\"")]
    public async Task ManualStreaming_ReversedResultsRetainIdentitiesAndProviderIds(bool restore, string secondId)
    {
        List<string> invoked = [];
        ChatOptions options = Options(invoked);
        string[] initial =
        [
            Envelope(FunctionCandidate(null, FunctionPart("first", value: "one"))),
            Envelope(FunctionCandidate("STOP", FunctionPart("second", secondId, "two")))
        ];
        using ScriptedHttpHandler handler = HandlerForTurns(true, initial);
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = false };
        StreamingFunctionCallAccumulator accumulator = new();
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(Chat.User("run both"), options))
        {
            accumulator.Add(update);
            updates.Add(update);
            Assert.IsEmpty(invoked);
        }
        Assert.HasCount(1, handler.Requests);
        Assert.HasCount(2, accumulator.Calls);
        FunctionCallContent[] calls = conversation.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray();
        CollectionAssert.AreEqual(calls, accumulator.Calls.ToArray());
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
            CollectionAssert.AreEqual(calls, response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray());
        if (restore) conversation = Rehydrate(conversation, client);
        calls = conversation.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray();

        List<AIContent> results = [];
        foreach (FunctionCallContent call in calls.Reverse())
        {
            AIFunction function = options.Tools!.OfType<AIFunction>().Single(tool => tool.Name == call.Name);
            object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
            results.Add(new FunctionResultContent(call.CallId, result));
        }
        AssertCallsAndResults(calls, results.Cast<FunctionResultContent>().Reverse().ToArray());
        conversation.AutoInvokeTools = false;
        ChatResponse final = (await conversation.CompleteAsync(new(ChatRole.Tool, results), options)).Single();
        Assert.AreEqual("done", final.Text);
        CollectionAssert.AreEqual(new[] { "second:two", "first:one" }, invoked);
        Assert.HasCount(2, handler.Requests);
        AssertRequest(handler.Requests[1].Body!, secondId, reverse: true);
    }

    private static ChatOptions Options(List<string> invoked) => Tools.With(
        AIFunctionFactory.Create((string value) => { invoked.Add("first:" + value); return "first:" + value; }, "first"),
        AIFunctionFactory.Create((string value) => { invoked.Add("second:" + value); return "second:" + value; }, "second"));

    private static void AssertCallsAndResults(FunctionCallContent[] calls, FunctionResultContent[] results)
    {
        Assert.HasCount(2, calls);
        Assert.HasCount(2, results);
        Assert.IsFalse(string.IsNullOrEmpty(calls[0].CallId));
        Assert.AreNotEqual(calls[0].CallId, calls[1].CallId);
        for (int i = 0; i < calls.Length; i++)
        {
            Assert.AreEqual(calls[i].CallId, results[i].CallId);
            Assert.IsNull(results[i].Exception);
            Assert.IsTrue(calls[i].AdditionalProperties!.ContainsKey(FunctionCallIdKey));
        }
    }

    private static void AssertRequest(string body, string secondId, bool reverse = false)
    {
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement[] parts = request.RootElement.GetProperty("contents").EnumerateArray()
            .SelectMany(content => content.GetProperty("parts").EnumerateArray()).ToArray();
        JsonElement[] calls = parts.Where(part => part.TryGetProperty("functionCall", out _)).ToArray();
        JsonElement[] results = parts.Where(part => part.TryGetProperty("functionResponse", out _)).Select(part => part.GetProperty("functionResponse")).ToArray();
        Assert.HasCount(2, calls);
        Assert.HasCount(2, results);
        string? providerId = secondId == "omitted" ? null : JsonSerializer.Deserialize<string>(secondId);
        AssertProviderId(calls[0].GetProperty("functionCall"), null);
        AssertProviderId(calls[1].GetProperty("functionCall"), providerId);
        foreach (JsonElement call in calls) Assert.AreEqual("c2lnbmF0dXJl", call.GetProperty("thoughtSignature").GetString());
        string[] names = reverse ? ["second", "first"] : ["first", "second"];
        for (int i = 0; i < results.Length; i++)
        {
            Assert.AreEqual(names[i], results[i].GetProperty("name").GetString());
            AssertProviderId(results[i], names[i] == "first" ? null : providerId);
            Assert.AreEqual(names[i] + (names[i] == "first" ? ":one" : ":two"), results[i].GetProperty("response").GetProperty("result").GetString());
        }
    }

    private static Conversation Rehydrate(Conversation conversation, IChatClient client)
        => new(conversation.Id, conversation.Name, conversation.Path, conversation.CreatedAt, conversation.UpdatedAt,
            conversation.IsFavorite, conversation.IsArchived,
            JsonSerializer.Deserialize<List<ChatMessage>>(JsonSerializer.Serialize(conversation.Messages))!, client);

    private static ScriptedHttpHandler HandlerForTurns(bool streaming, params string[] initial)
    {
        int request = 0;
        string final = Envelope(TextCandidate("done", "STOP"));
        return new((httpRequest, _) => Task.FromResult(++request == 1
            ? streaming ? EventStream(initial) : ScriptedHttpHandler.JsonResponse(initial.Single())
            : httpRequest.RequestUri!.AbsolutePath.Contains("streamGenerateContent", StringComparison.Ordinal)
                ? EventStream(final) : ScriptedHttpHandler.JsonResponse(final)));
    }

    private sealed class ResponseAdapter(IChatClient inner, bool streaming, bool restore) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ChatResponse response;
            if (streaming)
            {
                List<ChatResponseUpdate> updates = [];
                await foreach (ChatResponseUpdate update in this.InnerClient.GetStreamingResponseAsync(messages, options, cancellationToken)) updates.Add(update);
                response = updates.ToChatResponseWithRawRepresentation();
            }
            else response = await this.InnerClient.GetResponseAsync(messages, options, cancellationToken);
            return restore ? JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response))! : response;
        }
    }
}
