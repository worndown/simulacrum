using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using OpenAI.Chat;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationCompletionsNonStreamingToolCallTests
{
    private const string Malformed = " \t{\"city\":\"東京 🧪\r\n ";

    public static IEnumerable<object[]> DiagnosticOnlyCases()
    {
        foreach (string reason in new[] { "stop", "tool_calls", "length", "content_filter" })
            foreach (bool automatic in new[] { false, true })
                foreach (bool withUsage in new[] { false, true })
                    yield return [reason, automatic, withUsage];
    }

    [TestMethod]
    [DynamicData(nameof(DiagnosticOnlyCases))]
    public async Task DiagnosticOnlyCompletion_CommitsWithoutInvokingTools(string reason, bool automatic, bool withUsage)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion("baseline answer"),
            Completion("", finishReason: reason, toolCalls: Calls(false), includeUsage: withUsage));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = automatic };
        await conversation.CompleteAsync(Chat.User("baseline question"));
        ChatMessage[] baseline = conversation.Messages.ToArray();
        IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
        time.Advance(TimeSpan.FromMinutes(1));
        int invoked = 0;
        AIFunction lookup = AIFunctionFactory.Create(() => { invoked++; return "found"; }, "lookup");

        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("question"), Tools.With(lookup));

        Assert.AreEqual(0, invoked);
        Assert.HasCount(1, responses);
        Assert.AreSame(responses, conversation.LastTurnResponses);
        Assert.AreNotSame(priorResponses, conversation.LastTurnResponses);
        Assert.HasCount(4, conversation.Messages);
        CollectionAssert.AreEqual(baseline, conversation.Messages.Take(2).ToArray());
        ChatResponse response = responses.Single();
        ChatMessage assistant = response.Messages.Single();
        Assert.AreSame(assistant, conversation.Messages[^1]);
        Assert.AreEqual("", response.Text);
        Assert.IsEmpty(assistant.Contents.OfType<FunctionCallContent>());
        AssertDiagnostics(assistant);
        AssertMetadata(response, reason);
        if (withUsage) AssertUsage(response.Usage);
        else Assert.IsNull(response.Usage);
        AssertUsage(priorResponses.Single().Usage);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
    }

    [TestMethod]
    [DataRow("stop", false)]
    [DataRow("stop", true)]
    [DataRow("tool_calls", false)]
    [DataRow("tool_calls", true)]
    [DataRow("length", false)]
    [DataRow("length", true)]
    [DataRow("content_filter", false)]
    [DataRow("content_filter", true)]
    public async Task MixedCompletion_InvokesOnlyValidSiblingsAndRetainsDiagnostics(string reason, bool automatic)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(
            Completion("checking", finishReason: reason, toolCalls: Calls(true), reasoning: "thinking"), Completion("found"));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = automatic };
        time.Advance(TimeSpan.FromMinutes(1));
        int invoked = 0;
        AIFunction lookup = AIFunctionFactory.Create(() =>
        {
            invoked++;
            time.Advance(TimeSpan.FromSeconds(1));
            return "found";
        }, "lookup");

        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("question"), Tools.With(lookup));

        Assert.AreSame(responses, conversation.LastTurnResponses);
        Assert.HasCount(automatic ? 2 : 1, responses);
        Assert.AreEqual(automatic ? 2 : 0, invoked);
        ChatResponse first = responses[0];
        ChatMessage assistant = first.Messages.Single();
        Assert.AreSame(assistant, conversation.Messages[1]);
        Assert.AreEqual("checking", first.Text);
        Assert.AreEqual("thinking", assistant.ReasoningText);
        AssertMetadata(first, reason);
        AssertUsage(first.Usage);
        AssertDiagnostics(assistant);
        ErrorContent[] diagnostics = assistant.Contents.OfType<ErrorContent>().ToArray();
        FunctionCallContent[] calls = assistant.Contents.OfType<FunctionCallContent>().ToArray();
        CollectionAssert.AreEqual(new[] { "good-first", "good-last" }, calls.Select(call => call.CallId).ToArray());
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);

        if (!automatic)
        {
            Assert.HasCount(2, conversation.Messages);
            Assert.HasCount(1, handler.Requests);
            List<AIContent> results = [];
            foreach (FunctionCallContent call in calls)
                results.Add(new FunctionResultContent(call.CallId, await lookup.InvokeAsync(new AIFunctionArguments(call.Arguments))));
            time.Advance(TimeSpan.FromMinutes(1));
            IReadOnlyList<ChatResponse> continuation = await conversation.CompleteAsync(new(ChatRole.Tool, results), Tools.With(lookup));
            Assert.AreSame(continuation, conversation.LastTurnResponses);
            Assert.AreEqual("found", continuation.Single().Text);
            AssertUsage(continuation.Single().Usage);
            Assert.HasCount(4, conversation.Messages);
        }
        else
        {
            Assert.AreEqual("found", responses[1].Text);
            AssertUsage(responses[1].Usage);
            Assert.HasCount(5, conversation.Messages);
        }

        Assert.AreEqual(2, invoked);
        Assert.AreSame(assistant, conversation.Messages[1]);
        CollectionAssert.AreEqual(diagnostics, assistant.Contents.OfType<ErrorContent>().ToArray());
        FunctionResultContent[] savedResults = conversation.Messages.SelectMany(message => message.Contents)
            .OfType<FunctionResultContent>().ToArray();
        CollectionAssert.AreEqual(calls.Select(call => call.CallId).ToArray(), savedResults.Select(result => result.CallId).ToArray());
        Assert.IsTrue(savedResults.All(result => result.Exception is null));
        Assert.IsTrue(savedResults.All(result => JsonSerializer.Serialize(result.Result) == "\"found\""));
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
        AssertReplay(handler.Requests[1].Body!, true);
    }

    public static IEnumerable<object[]> ReplayCases()
    {
        foreach (string reason in new[] { "stop", "tool_calls", "length", "content_filter" })
            foreach (bool deserialized in new[] { false, true })
                foreach (bool streaming in new[] { false, true })
                    foreach (bool validSiblings in new[] { false, true })
                        yield return [reason, deserialized, streaming, validSiblings];
    }

    [TestMethod]
    [DynamicData(nameof(ReplayCases))]
    public async Task Diagnostics_SurviveSerializationAndAreOmittedFromContinuations(
        string reason, bool deserialized, bool streaming, bool validSiblings)
    {
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion("checking", "Cannot assist.\r\n", reason, Calls(validSiblings), "thinking")),
            streaming ? SseResponse(CompleteStream("found")) : ScriptedHttpHandler.JsonResponse(Completion("found"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using var client = Client(http);
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Conversation conversation = new(client, time) { AutoInvokeTools = false };
        int invoked = 0;
        AIFunction lookup = AIFunctionFactory.Create(() => { invoked++; return "found"; }, "lookup");
        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(Chat.User("question"), Tools.With(lookup));
        ChatResponse response = responses.Single();
        ChatMessage assistant = response.Messages.Single();
        AssertDiagnostics(assistant);

        ChatResponse restored = JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response))!;

        ChatMessage restoredAssistant = restored.Messages.Single();
        Assert.AreEqual(assistant.Text, restoredAssistant.Text);
        Assert.AreEqual(assistant.ReasoningText, restoredAssistant.ReasoningText);
        AssertMetadata(restored, reason);
        AssertUsage(restored.Usage);
        ErrorContent[] originalErrors = assistant.Contents.OfType<ErrorContent>().ToArray();
        ErrorContent[] restoredErrors = restoredAssistant.Contents.OfType<ErrorContent>().ToArray();
        Assert.HasCount(4, restoredErrors);
        for (int index = 0; index < originalErrors.Length; index++)
        {
            Assert.AreEqual(originalErrors[index].Message, restoredErrors[index].Message);
            Assert.AreEqual(originalErrors[index].ErrorCode, restoredErrors[index].ErrorCode);
            Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(originalErrors[index].AdditionalProperties),
                JsonSerializer.SerializeToElement(restoredErrors[index].AdditionalProperties)));
            Assert.IsNull(restoredErrors[index].RawRepresentation);
        }
        StreamingFunctionCallAccumulator functions = new();
        functions.Add(new(ChatRole.Assistant, restoredAssistant.Contents));
        Assert.HasCount(validSiblings ? 2 : 0, functions.Calls);
        Assert.HasCount(validSiblings ? 2 : 0, restoredAssistant.Contents.OfType<FunctionCallContent>().ToArray());
        if (validSiblings)
            CollectionAssert.AreEqual(new[] { "good-first", "good-last" }, functions.Calls.Select(call => call.CallId).ToArray());
        if (deserialized)
            conversation = new(conversation.Id, null, conversation.Path, conversation.CreatedAt, conversation.UpdatedAt,
                false, false, [conversation.Messages[0], restoredAssistant], client, time) { AutoInvokeTools = false };
        ChatMessage retainedAssistant = conversation.Messages[1];
        ErrorContent[] retainedErrors = retainedAssistant.Contents.OfType<ErrorContent>().ToArray();
        ChatMessage followUp;
        if (validSiblings)
        {
            List<AIContent> results = [];
            foreach (FunctionCallContent call in retainedAssistant.Contents.OfType<FunctionCallContent>())
                results.Add(new FunctionResultContent(call.CallId, await lookup.InvokeAsync(new AIFunctionArguments(call.Arguments))));
            followUp = new(ChatRole.Tool, results);
        }
        else followUp = Chat.User("continue");
        time.Advance(TimeSpan.FromMinutes(1));

        if (streaming) await Collect(conversation.CompleteStreamingAsync(followUp, Tools.With(lookup)), []);
        else await conversation.CompleteAsync(followUp, Tools.With(lookup));

        Assert.AreEqual(validSiblings ? 2 : 0, invoked);
        Assert.HasCount(4, conversation.Messages);
        Assert.AreSame(retainedAssistant, conversation.Messages[1]);
        CollectionAssert.AreEqual(retainedErrors, retainedAssistant.Contents.OfType<ErrorContent>().ToArray());
        Assert.AreEqual("found", conversation.LastTurnResponses.Single().Text);
        AssertUsage(conversation.LastTurnResponses.Single().Usage);
        Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
        Assert.HasCount(2, handler.Requests);
        AssertReplay(handler.Requests[1].Body!, validSiblings, "Cannot assist.\r\n");
        Assert.IsEmpty(replies);
    }

    private static string Calls(bool validSiblings)
    {
        string[] fragments = [
            validSiblings ? ToolFragment(8, "good-first", "lookup", "{}") : "[]",
            ToolFragment(3, "bad", "lookup", Malformed), ToolFragment(7, "absent", "lookup"),
            ToolFragment(1, name: "lookup", arguments: "{}"),
            validSiblings ? ToolFragment(2, "good-last", "lookup", "{}") : "[]"];
        return JsonSerializer.Serialize(fragments.SelectMany(fragment => JsonElement.Parse(fragment).EnumerateArray()));
    }

    private static void AssertDiagnostics(ChatMessage message)
    {
        // Replay caches an AssistantChatMessage; each diagnostic still retains its original SDK call.
        ChatCompletion? completion = message.RawRepresentation as ChatCompletion;
        ErrorContent[] diagnostics = message.Contents.OfType<ErrorContent>()
            .Where(error => error.ErrorCode == "openai_completions_function_call_unusable").ToArray();
        Assert.HasCount(3, diagnostics);
        int offset = message.Contents.OfType<FunctionCallContent>().Any() ? 1 : 0;
        AssertDiagnostic(diagnostics[0], offset, "bad", "lookup", Malformed,
            completion?.ToolCalls[offset] ?? (ChatToolCall)diagnostics[0].RawRepresentation!);
        AssertDiagnostic(diagnostics[1], offset + 1, "absent", "lookup", "",
            completion?.ToolCalls[offset + 1] ?? (ChatToolCall)diagnostics[1].RawRepresentation!);
        AssertDiagnostic(diagnostics[2], offset + 2, null, "lookup", "{}",
            completion?.ToolCalls[offset + 2] ?? (ChatToolCall)diagnostics[2].RawRepresentation!);
    }

    private static void AssertMetadata(ChatResponse response, string reason)
    {
        Assert.AreEqual(new ChatFinishReason(reason), response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(ChatRole.Assistant, response.Messages.Single().Role);
        Assert.AreEqual(response.ResponseId, response.Messages.Single().MessageId);
        Assert.AreEqual(response.CreatedAt, response.Messages.Single().CreatedAt);
    }

    private static void AssertReplay(string body, bool validSiblings, string? refusal = null)
    {
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement[] messages = request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.HasCount(validSiblings ? 4 : 3, messages);
        Assert.AreEqual("assistant", messages[1].GetProperty("role").GetString());
        Assert.AreEqual("thinking", messages[1].GetProperty("reasoning_content").GetString());
        if (refusal is not null) Assert.AreEqual(refusal, messages[1].GetProperty("refusal").GetString());
        if (validSiblings)
        {
            JsonElement[] calls = messages[1].GetProperty("tool_calls").EnumerateArray().ToArray();
            Assert.HasCount(2, calls);
            for (int index = 0; index < calls.Length; index++)
            {
                string id = index == 0 ? "good-first" : "good-last";
                Assert.AreEqual(id, calls[index].GetProperty("id").GetString());
                Assert.AreEqual("lookup", calls[index].GetProperty("function").GetProperty("name").GetString());
                Assert.AreEqual("{}", calls[index].GetProperty("function").GetProperty("arguments").GetString());
                Assert.AreEqual("tool", messages[index + 2].GetProperty("role").GetString());
                Assert.AreEqual(id, messages[index + 2].GetProperty("tool_call_id").GetString());
                Assert.IsTrue(messages[index + 2].GetProperty("content").ToString().Contains("found", StringComparison.Ordinal));
            }
        }
        else Assert.IsFalse(messages[1].TryGetProperty("tool_calls", out _));
        Assert.IsFalse(body.Contains("openai_completions_function_call_unusable", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("Function call could not be finalized.", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("openai.completions.", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("\"bad\"", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("\"absent\"", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("city", StringComparison.Ordinal));
    }
}
