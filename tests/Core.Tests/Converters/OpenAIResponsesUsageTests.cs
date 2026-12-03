using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesUsageTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesUsageTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "hi")];

    public static IEnumerable<object?[]> TextUsageCases() => TextCases();

    public static IEnumerable<object?[]> EmptyStreamCases()
    {
        foreach (string? reason in Reasons)
        foreach (string usageCase in new[] { "null", "omitted", "present/present" })
        {
            yield return [reason, usageCase];
        }
    }

    public static IEnumerable<object?[]> FunctionCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string? reason in Reasons)
        foreach (string usageCase in new[] { "null", "omitted" })
        foreach (bool completed in new[] { false, true })
        {
            yield return [streaming, reason, usageCase, completed];
        }
    }

    [TestMethod]
    [DynamicData(nameof(TextUsageCases))]
    public async Task Text_PreservesAvailableUsageAndTerminalMetadata(bool streaming, string? reason, string usageCase)
    {
        const string text = "answer text";
        string envelope = UsageEnvelope(reason, usageCase, $"[{TextItem(text)}]");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(TextStream(reason, envelope, text))
            : ScriptedHttpHandler.JsonResponse(envelope)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        if (streaming)
        {
            List<ChatResponseUpdate> updates = [];
            await Collect(client.GetStreamingResponseAsync(Messages), updates);
            AssertTerminal(updates, reason, usageCase);
            Assert.AreEqual(text, string.Concat(updates.Select(update => update.Text)));
            Assert.HasCount(4, updates);
            foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
            {
                AssertTextResponse(response, text, reason, usageCase);
                if (reason is not null)
                {
                    Assert.AreSame(updates[^1].AdditionalProperties![DetailsKey], response.AdditionalProperties![DetailsKey]);
                }
            }
        }
        else
        {
            ChatResponse response = await client.GetResponseAsync(Messages);
            AssertTextResponse(response, text, reason, usageCase);
            ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
            if (usageCase is "null" or "omitted")
            {
                Assert.IsNull(raw.Usage);
            }

            if (reason is not null)
            {
                Assert.AreSame(raw.IncompleteStatusDetails, response.AdditionalProperties![DetailsKey]);
            }
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DynamicData(nameof(EmptyStreamCases))]
    public async Task EmptyStream_StillYieldsTerminalUpdate(string? reason, string usageCase)
    {
        string envelope = UsageEnvelope(reason, usageCase);
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)), TerminalEvent(reason, envelope));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(1, updates);
        AssertTerminal(updates, reason, usageCase);
        if (usageCase is "null" or "omitted")
        {
            Assert.IsEmpty(updates[0].Contents);
        }

        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            Assert.AreEqual("", response.Text);
            AssertMetadata(response, reason);
            AssertUsage(response.Usage, usageCase);
            if (reason is not null)
            {
                Assert.AreSame(updates[0].AdditionalProperties![DetailsKey], response.AdditionalProperties![DetailsKey]);
            }
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DynamicData(nameof(FunctionCases))]
    public async Task FunctionCalls_FinalizeWithoutUsage(bool streaming, string? reason, string usageCase, bool completed)
    {
        string arguments = completed ? "{\"query\":\"Paris\"}" : "{\"query\":\"Pa";
        string item = FunctionItem(completed ? "completed" : "incomplete", arguments, name: "search");
        string envelope = UsageEnvelope(reason, usageCase, $"[{item}]");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(FunctionStream(envelope, item))
            : ScriptedHttpHandler.JsonResponse(envelope)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        ChatResponse[] responses;
        if (streaming)
        {
            await Collect(client.GetStreamingResponseAsync(Messages), updates);
            Assert.HasCount(1, updates);
            AssertTerminal(updates, reason, usageCase, completed);
            Assert.HasCount(1, updates[0].Contents);
            responses = [updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation()];
        }
        else
        {
            responses = [await client.GetResponseAsync(Messages)];
        }

        foreach (ChatResponse response in responses)
        {
            AssertMetadata(response, reason, completed);
            AssertUsage(response.Usage, usageCase);
            AIContent content = response.Messages.Single().Contents.Single();
            FunctionCallResponseItem raw = (FunctionCallResponseItem)content.RawRepresentation!;
            Assert.AreEqual("fc1", raw.Id);
            Assert.AreEqual("call1", raw.CallId);
            Assert.AreEqual("search", raw.FunctionName);
            Assert.AreEqual(arguments, raw.FunctionArguments.ToString());
            if (completed)
            {
                FunctionCallContent call = (FunctionCallContent)content;
                Assert.AreEqual("call1", call.CallId);
                Assert.AreEqual("search", call.Name);
                Assert.AreEqual("Paris", call.Arguments!["query"]!.ToString());
                Assert.AreEqual(FunctionCallStatus.Completed, raw.Status);
            }
            else
            {
                ErrorContent error = (ErrorContent)content;
                Assert.AreEqual("openai_responses_function_call_incomplete", error.ErrorCode);
                Assert.AreEqual("Function call did not complete.", error.Message);
                Assert.IsNull(error.Details);
                Assert.AreEqual(arguments, error.AdditionalProperties!["openai.responses.function_arguments"]);
                Assert.AreEqual("incomplete", error.AdditionalProperties["openai.responses.function_call_status"]);
                Assert.AreEqual("fc1", error.AdditionalProperties["openai.responses.item_id"]);
                Assert.AreEqual("call1", error.AdditionalProperties["openai.responses.call_id"]);
                Assert.AreEqual("search", error.AdditionalProperties["openai.responses.function_name"]);
                Assert.AreEqual(FunctionCallStatus.Incomplete, raw.Status);
            }

            if (streaming)
            {
                Assert.AreSame(content, updates[0].Contents.Single());
                if (reason is not null)
                {
                    Assert.AreSame(updates[0].AdditionalProperties![DetailsKey], response.AdditionalProperties![DetailsKey]);
                }
            }
        }

        Assert.HasCount(1, handler.Requests);
    }

    private static void AssertTextResponse(ChatResponse response, string text, string? reason, string usageCase)
    {
        Assert.AreEqual(text, response.Text);
        Assert.HasCount(1, response.Messages);
        Assert.AreEqual(ChatRole.Assistant, response.Messages[0].Role);
        Assert.AreEqual(text, response.Messages[0].Text);
        Assert.IsTrue(response.Messages[0].Contents.All(content => content is TextContent));
        AssertMetadata(response, reason);
        AssertUsage(response.Usage, usageCase);
    }
}