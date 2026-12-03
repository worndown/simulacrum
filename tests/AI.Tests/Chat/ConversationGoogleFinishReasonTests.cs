using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleFinishReasonTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleFinishReasonTests
{
    public static IEnumerable<object[]> NoCallCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool vertex in new[] { false, true })
        foreach (var pair in RepresentableReasons)
            if (!streaming || pair.Native is not ("FINISH_REASON_UNSPECIFIED" or "CONTINUATION"))
                yield return [streaming, vertex, pair.Native, pair.Expected.Value];
    }

    [TestMethod]
    [DynamicData(nameof(NoCallCases))]
    public async Task NoReturnedCalls_CommitsExactFinishAndDiagnosticsWithoutToolInvocationOrRetry(
        bool streaming, bool vertex, string native, string expected)
    {
        int invocations = 0;
        ChatOptions options = Tools.With(AIFunctionFactory.Create((string value) => { invocations++; return value; }, "echo"));
        using ScriptedHttpHandler handler = Handler(streaming,
            Envelope(WithContent(native, "empty"), Feedback("SAFETY"), Usage()));
        using var client = ChatClient(handler, vertex);
        Conversation conversation = new(client) { AutoInvokeTools = true };
        ChatMessage user = global::Simulacrum.AI.Tests.Chat.Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        await Complete(conversation, user, streaming, options, updates);

        Assert.HasCount(1, conversation.LastTurnResponses);
        ChatResponse response = conversation.LastTurnResponses.Single();
        AssertReason(response.FinishReason, new(expected));
        AssertEmptyAssistant(response, new(expected));
        Assert.AreEqual(native, response.AdditionalProperties![FinishReasonKey]);
        if (vertex) Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
        AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
        AssertFeedback(response, "SAFETY");
        AssertUsage(response.Usage);
        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(user, conversation.Messages[0]);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        Assert.AreEqual(0, invocations);
        Assert.HasCount(1, handler.Requests);
        if (streaming) AssertTerminal(new([response], updates), new(expected));
    }

    [TestMethod]
    [DataRow(false, false, "STOP")]
    [DataRow(false, true, "STOP")]
    [DataRow(true, false, "STOP")]
    [DataRow(true, true, "STOP")]
    [DataRow(false, false, "MALFORMED_FUNCTION_CALL")]
    [DataRow(false, true, "SAFETY")]
    [DataRow(true, false, "UNEXPECTED_TOOL_CALL")]
    [DataRow(true, true, "MAX_TOKENS")]
    public async Task ReturnedCalls_KeepContentBasedExecutionAndReplay(bool streaming, bool restore, string native)
    {
        List<string> invocations = [];
        ChatOptions options = Tools.With(AIFunctionFactory.Create((string value) => { invocations.Add(value); return "echo:" + value; }, "echo"));
        int request = 0;
        string first = Envelope(WithContent(native, "call"), usage: Usage());
        string final = Envelope(TextCandidate("done", "STOP"), usage: Usage());
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? EventStream(++request == 1 ? first : final)
            : ScriptedHttpHandler.JsonResponse(++request == 1 ? first : final)));
        using var google = ChatClient(handler, vertexAI: true);
        using IChatClient client = new RestoringClient(google, restore);
        Conversation conversation = new(client) { AutoInvokeTools = true };
        List<ChatResponseUpdate> updates = [];
        await Complete(conversation, global::Simulacrum.AI.Tests.Chat.Chat.User("echo"), streaming, options, updates);
        List<ChatResponse> responses = conversation.LastTurnResponses.ToList();
        if (streaming)
        {
            // Streaming stays manual even when AutoInvokeTools is true.
            Assert.IsEmpty(invocations);
            Assert.HasCount(1, handler.Requests);
            FunctionCallContent pending = responses.Single().Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Single();
            object? output = await options.Tools!.OfType<AIFunction>().Single().InvokeAsync(new AIFunctionArguments(pending.Arguments));
            await Complete(conversation, new(ChatRole.Tool, [new FunctionResultContent(pending.CallId, output)]), true, options, updates);
            responses.Add(conversation.LastTurnResponses.Single());
        }

        CollectionAssert.AreEqual(new[] { "東京" }, invocations);
        Assert.HasCount(2, handler.Requests);
        Assert.HasCount(2, responses);
        ChatFinishReason expected = native switch
        {
            "STOP" => ChatFinishReason.ToolCalls,
            "SAFETY" => ChatFinishReason.ContentFilter,
            "MAX_TOKENS" => ChatFinishReason.Length,
            _ => new(native)
        };
        AssertReason(responses[0].FinishReason, expected);
        AssertReason(responses[1].FinishReason, ChatFinishReason.Stop);
        Assert.AreEqual("done", responses[1].Text);
        FunctionCallContent call = conversation.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Single();
        FunctionResultContent result = conversation.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Single();
        Assert.AreEqual(call.CallId, result.CallId);
        using JsonDocument replay = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] parts = replay.RootElement.GetProperty("contents").EnumerateArray().SelectMany(content => content.GetProperty("parts").EnumerateArray()).ToArray();
        JsonElement wireCall = parts.Single(part => part.TryGetProperty("functionCall", out _));
        Assert.AreEqual("call1", wireCall.GetProperty("functionCall").GetProperty("id").GetString());
        Assert.AreEqual("c2ln", wireCall.GetProperty("thoughtSignature").GetString());
        JsonElement wireResult = parts.Single(part => part.TryGetProperty("functionResponse", out _)).GetProperty("functionResponse");
        Assert.AreEqual("echo", wireResult.GetProperty("name").GetString());
        Assert.AreEqual("call1", wireResult.GetProperty("id").GetString());
        Assert.AreEqual("echo:東京", wireResult.GetProperty("response").GetProperty("result").GetString());
    }

    [TestMethod]
    [DataRow("SAFETY", "content_filter")]
    [DataRow("MALFORMED_FUNCTION_CALL", "MALFORMED_FUNCTION_CALL")]
    [DataRow("MAX_TOKENS", "length")]
    public async Task Streaming_ProvisionalCallsAndLaterErrorsRetainFinalReasonInLastTurnResponses(string native, string expected)
    {
        using ScriptedHttpHandler handler = Handler(true, Envelope(WithContent(null, "call")),
            Envelope(Candidate(reason: native, message: FinishMessage, ratings: Ratings)), Envelope(usage: Usage()));
        using var client = ChatClient(handler, vertexAI: true);
        Conversation conversation = new(client) { AutoInvokeTools = false };
        List<ChatResponseUpdate> updates = [];
        await Complete(conversation, global::Simulacrum.AI.Tests.Chat.Chat.User("question"), true, new(), updates);
        ChatResponse response = conversation.LastTurnResponses.Single();
        AssertReason(response.FinishReason, new(expected));
        AssertTerminal(new([response], updates), new(expected));
        Assert.AreEqual(native, response.AdditionalProperties![FinishReasonKey]);
        Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
        AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
        AssertUsage(response.Usage);
        Assert.HasCount(1, handler.Requests);
    }

    private static async Task Complete(Conversation conversation, ChatMessage user, bool streaming, ChatOptions options, List<ChatResponseUpdate> updates)
    {
        if (streaming)
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(user, options)) updates.Add(update);
        else
        {
            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(user, options);
            Assert.AreSame(responses, conversation.LastTurnResponses);
        }
    }

    private sealed class RestoringClient(IChatClient inner, bool restore) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ChatResponse response = await this.InnerClient.GetResponseAsync(messages, options, cancellationToken);
            return restore ? JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response))! : response;
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (ChatResponseUpdate update in this.InnerClient.GetStreamingResponseAsync(messages, options, cancellationToken))
                yield return restore ? JsonSerializer.Deserialize<ChatResponseUpdate>(JsonSerializer.Serialize(update))! : update;
        }
    }
}
