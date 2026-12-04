using System.ClientModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesIncompleteTests
{
    private const string DiagnosticCode = "openai_responses_function_call_incomplete";
    private const string DetailsKey = "openai.responses.incomplete_details";
    private const string ReasonKey = "openai.responses.incomplete_reason";
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "hi")];

    public static IEnumerable<object?[]> UnfinishedCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string? status in new[] { "incomplete", "in_progress", null })
        foreach (string arguments in new[] { "{\"query\":\"Pa", "{}", "", " \t\r\n ", "{\"query\":\"Paris 🧪\"}" })
        {
            yield return [streaming, status, arguments];
        }
    }

    public static IEnumerable<object?[]> ReasonCases()
    {
        (string? Reason, string FinishReason)[] reasons =
        [
            ("max_output_tokens", "length"), ("content_filter", "content_filter"),
            ("CONTENT_FILTER", "content_filter"), (" content_filter ", "length"),
            ("unknown_reason", "length"), ("", "length"), (" \t🧪\r\n ", "length"), (null, "length")
        ];
        foreach (bool streaming in new[] { false, true })
        foreach ((string? reason, string finishReason) in reasons)
        foreach (string kind in new[] { "none", "text", "completed", "incomplete", "mixed" })
        {
            yield return [streaming, reason, kind, finishReason];
        }
    }

    [TestMethod]
    [DynamicData(nameof(UnfinishedCases))]
    public async Task UnfinishedArguments_ReturnDiagnosticWithoutParsing(bool streaming, string? status, string arguments)
    {
        string item = FunctionItem(status, arguments);
        string envelope = Envelope("incomplete", output: $"[{item}]", incompleteDetails: IncompleteDetails());
        using ScriptedHttpHandler handler = Reply(streaming, envelope, item);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await Read(client, streaming, updates);

        ErrorContent error = (ErrorContent)response.Messages.Single().Contents.Single();
        AssertDiagnostic(error, status, arguments);
        AssertMetadata(response, "max_output_tokens", ChatFinishReason.Length);
        if (!streaming)
        {
            ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
            Assert.AreSame(raw.OutputItems.Single(), error.RawRepresentation);
            Assert.AreSame(raw.IncompleteStatusDetails, response.AdditionalProperties![DetailsKey]);
        }
        else
        {
            ChatResponseUpdate terminal = updates.Single();
            Assert.AreSame(error, terminal.Contents.OfType<ErrorContent>().Single());
            Assert.AreSame(terminal.AdditionalProperties![DetailsKey], response.AdditionalProperties![DetailsKey]);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false, "completed", "completed", "{}", true, "tool_calls")]
    [DataRow(true, "completed", "completed", "{}", true, "tool_calls")]
    [DataRow(false, "incomplete", "completed", "", true, "length")]
    [DataRow(true, "incomplete", "completed", "", true, "length")]
    [DataRow(false, "completed", null, "{}", true, "tool_calls")]
    [DataRow(true, "completed", null, "{}", true, "tool_calls")]
    [DataRow(false, "incomplete", null, "{}", false, "length")]
    [DataRow(true, "incomplete", null, "{}", false, "length")]
    [DataRow(false, "completed", "in_progress", "{}", false, "stop")]
    [DataRow(true, "completed", "in_progress", "{}", false, "stop")]
    [DataRow(false, "completed", "incomplete", "{}", false, "stop")]
    [DataRow(true, "completed", "incomplete", "{}", false, "stop")]
    [DataRow(false, null, null, "{}", false, "stop")]
    [DataRow(true, null, null, "{}", false, "stop")]
    [DataRow(false, null, "completed", "{}", true, "tool_calls")]
    [DataRow(true, null, "completed", "{}", true, "tool_calls")]
    public async Task CallAndResponseStatuses_ControlExecutabilityAndFinishReason(bool streaming, string? responseStatus,
        string? callStatus, string arguments, bool executable, string finishReason)
    {
        string item = FunctionItem(callStatus, arguments, id: null);
        using ScriptedHttpHandler handler = Reply(streaming, Envelope(responseStatus, output: $"[{item}]"), item);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        ChatResponse response = await Read(client, streaming, []);

        AIContent content = response.Messages.Single().Contents.Single();
        if (executable)
        {
            FunctionCallContent call = (FunctionCallContent)content;
            Assert.AreEqual("call1", call.CallId);
            Assert.AreEqual("echo", call.Name);
            Assert.IsEmpty(call.Arguments!);
            Assert.IsInstanceOfType<FunctionCallResponseItem>(call.RawRepresentation);
        }
        else
        {
            AssertDiagnostic((ErrorContent)content, callStatus, arguments, id: null);
        }

        Assert.AreEqual(new ChatFinishReason(finishReason), response.FinishReason);
        Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        Assert.IsNull(response.AdditionalProperties);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StreamingAggregationAndAccumulator_PreserveOnlyExecutableCallsAndAllMetadata(bool preserveRaw)
    {
        string complete = FunctionItem(arguments: "{\"value\":42}");
        string partial = FunctionItem("incomplete", "{\"query\":\"Pa", "fc2", "call2", "search");
        using ScriptedHttpHandler handler = Reply(true,
            Envelope("incomplete", output: $"[{complete},{partial}]", incompleteDetails: IncompleteDetails("content_filter")), complete, partial);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        ChatResponse response = preserveRaw ? updates.ToChatResponseWithRawRepresentation() : updates.ToChatResponse();
        AIContent[] originals = updates.SelectMany(update => update.Contents).Where(content => content is not UsageContent).ToArray();
        CollectionAssert.AreEqual(originals, response.Messages.Single().Contents.ToArray());
        FunctionCallContent call = response.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual(42d, call.Arguments!["value"]);
        AssertDiagnostic(response.Messages.Single().Contents.OfType<ErrorContent>().Single(), "incomplete", "{\"query\":\"Pa", "fc2", "call2", "search");
        StreamingFunctionCallAccumulator accumulator = new();
        foreach (ChatResponseUpdate update in updates)
        {
            accumulator.Add(update);
        }

        Assert.AreSame(call, accumulator.Calls.Single());
        AssertMetadata(response, "content_filter", ChatFinishReason.ContentFilter);
        AssertTerminalMetadata(updates, response, ChatFinishReason.ContentFilter);
    }

    [TestMethod]
    public async Task Streaming_FinalizesCallsOnceInOutputOrderWithAuthoritativeTerminalCopies()
    {
        string bufferedZero = FunctionItem("incomplete", "{", "fc0", "call0");
        string terminalZero = FunctionItem(arguments: "{\"value\":\"authoritative\"}", id: "fc0", callId: "call0");
        string bufferedOnly = FunctionItem(arguments: "{}", id: "fc3", callId: "call3");
        string terminalOnly = FunctionItem("in_progress", "{\"query\":\"Pa", "fc2", "call2", "search");
        string envelope = Envelope("incomplete", output: $"[{terminalZero},{TextItem("marker")},{terminalOnly}]", incompleteDetails: IncompleteDetails());
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
            ItemDone(bufferedOnly, 3), ItemDone(bufferedZero), ItemDone(bufferedZero),
            TextDelta("before terminal"),
            """{"type":"response.function_call_arguments.done","sequence_number":5,"item_id":"fc0","output_index":0,"arguments":"{invalid"}""",
            ResponseEvent("response.incomplete", envelope), TextDelta("after terminal"));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(3, updates);
        Assert.AreEqual("before terminal", updates[0].Text);
        Assert.AreEqual("after terminal", updates[2].Text);
        AIContent[] calls = updates[1].Contents.Where(content => content is not UsageContent).ToArray();
        Assert.HasCount(3, calls);
        Assert.AreEqual("call0", ((FunctionCallContent)calls[0]).CallId);
        Assert.AreEqual("authoritative", ((FunctionCallContent)calls[0]).Arguments!["value"]);
        AssertDiagnostic((ErrorContent)calls[1], "in_progress", "{\"query\":\"Pa", "fc2", "call2", "search");
        Assert.AreEqual("call3", ((FunctionCallContent)calls[2]).CallId);
        AssertMetadata(updates.Take(2).ToChatResponse(), "max_output_tokens", ChatFinishReason.Length);
    }

    [TestMethod]
    [DataRow("completed", "completed", "tool_calls")]
    [DataRow("incomplete", "incomplete", "length")]
    public async Task Streaming_TerminalOnlyCallsAreIncluded(string responseStatus, string callStatus, string finishReason)
    {
        string item = FunctionItem(callStatus, "{}");
        using ScriptedHttpHandler handler = Reply(true, Envelope(responseStatus, output: $"[{item}]"));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        ChatResponse response = await Read(client, true, []);

        Assert.HasCount(1, response.Messages.Single().Contents);
        if (callStatus == "completed")
        {
            Assert.IsInstanceOfType<FunctionCallContent>(response.Messages.Single().Contents.Single());
        }
        else
        {
            AssertDiagnostic((ErrorContent)response.Messages.Single().Contents.Single(), callStatus, "{}");
        }

        Assert.AreEqual(new ChatFinishReason(finishReason), response.FinishReason);
    }

    [TestMethod]
    [DynamicData(nameof(ReasonCases))]
    public async Task IncompleteReasons_AreExactAndIndependentOfCallContent(bool streaming, string? reason, string kind, string finishReason)
    {
        string[] items = kind switch
        {
            "none" => [], "text" => [TextItem("filtered partial")],
            "mixed" => [FunctionItem(), FunctionItem("incomplete", "{", "fc2", "call2")],
            _ => [FunctionItem(kind)]
        };
        string envelope = Envelope("incomplete", output: $"[{string.Join(',', items)}]",
            incompleteDetails: reason is null ? null : IncompleteDetails(reason));
        string sse = Sse([
            ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
            .. kind == "text" ? new[] { TextDelta("filtered "), TextDelta("partial") } : [],
            .. items.Select((item, index) => ItemDone(item, index)), ResponseEvent("response.incomplete", envelope)
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(
            streaming ? SseResponse(sse) : ScriptedHttpHandler.JsonResponse(envelope)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await Read(client, streaming, updates);

        ChatFinishReason expected = new(finishReason);
        AssertMetadata(response, reason, expected, hasDetails: reason is not null);
        Assert.AreEqual(kind == "text" ? "filtered partial" : "", response.Text);
        AIContent[] contents = response.Messages.SelectMany(message => message.Contents).ToArray();
        Assert.AreEqual(kind is "completed" or "mixed" ? 1 : 0, contents.OfType<FunctionCallContent>().Count());
        Assert.AreEqual(kind is "incomplete" or "mixed" ? 1 : 0, contents.OfType<ErrorContent>().Count());
        if (streaming)
        {
            AssertTerminalMetadata(updates, response, expected);
            ChatResponse ordinary = updates.ToChatResponse();
            AssertMetadata(ordinary, reason, expected, hasDetails: reason is not null);
            Assert.AreEqual(response.Text, ordinary.Text);
            CollectionAssert.AreEqual(contents.Where(content => content is FunctionCallContent or ErrorContent).ToArray(),
                ordinary.Messages.SelectMany(message => message.Contents).Where(content => content is FunctionCallContent or ErrorContent).ToArray());
            Assert.AreEqual(response.Text, string.Concat(updates.Select(update => update.Text)));
        }
        else if (reason is not null)
        {
            ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
            Assert.AreSame(raw.IncompleteStatusDetails, response.AdditionalProperties![DetailsKey]);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DetailsWithoutReason_PreserveNativeObjectAndOmitReason(bool streaming)
    {
        using ScriptedHttpHandler handler = Reply(streaming, Envelope("incomplete", incompleteDetails: IncompleteDetails(null)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        ChatResponse response = await Read(client, streaming, updates);
        AssertMetadata(response, null, ChatFinishReason.Length);
        if (streaming)
        {
            AssertTerminalMetadata(updates, response, ChatFinishReason.Length);
            AssertMetadata(updates.ToChatResponse(), null, ChatFinishReason.Length);
        }
        else
        {
            ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
            Assert.AreSame(raw.IncompleteStatusDetails, response.AdditionalProperties![DetailsKey]);
        }
    }

    [TestMethod]
    [DataRow(false, "completed", false, "stop")]
    [DataRow(true, "completed", false, "stop")]
    [DataRow(false, "completed", true, "tool_calls")]
    [DataRow(true, "completed", true, "tool_calls")]
    [DataRow(false, null, false, "stop")]
    [DataRow(true, null, false, "stop")]
    [DataRow(false, null, true, "tool_calls")]
    [DataRow(true, null, true, "tool_calls")]
    public async Task OtherStatuses_IgnoreStrayIncompleteDetails(bool streaming, string? status, bool hasCalls, string finishReason)
    {
        string[] items = hasCalls ? [FunctionItem()] : [];
        using ScriptedHttpHandler handler = Reply(streaming,
            Envelope(status, output: $"[{string.Join(',', items)}]", incompleteDetails: IncompleteDetails("content_filter")), items);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await Read(client, streaming, updates);

        ChatFinishReason expected = new(finishReason);
        AssertMetadata(response, "content_filter", expected);
        Assert.AreEqual(hasCalls ? 1 : 0, response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Count());
        if (streaming)
        {
            AssertTerminalMetadata(updates, response, expected);
            AssertMetadata(updates.ToChatResponse(), "content_filter", expected);
        }
        else
        {
            ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
            Assert.AreSame(raw.IncompleteStatusDetails, response.AdditionalProperties![DetailsKey]);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task FollowUpRequests_OmitDiagnosticsAndPreserveCompletedCallsAndResults(bool streaming, bool streamingFollowUp)
    {
        const string partialArguments = "{\"query\":\"Pa";
        string complete = FunctionItem(arguments: "{\"value\":\"exact 🧪\"}");
        string partial = FunctionItem("incomplete", partialArguments, "partial-item", "partial-call", "search");
        string envelope = Envelope("incomplete", output: $"[{complete},{partial}]", incompleteDetails: IncompleteDetails());
        Queue<HttpResponseMessage> replies = new([
            streaming ? SseResponse(FunctionStream(envelope, complete, partial)) : ScriptedHttpHandler.JsonResponse(envelope),
            streamingFollowUp ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("ok")}]"))
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        ChatResponse response = await Read(client, streaming, []);
        ErrorContent diagnostic = response.Messages.Single().Contents.OfType<ErrorContent>().Single();
        ChatMessage[] history = [.. Messages, .. response.Messages, new(ChatRole.Tool, [new FunctionResultContent("call1", "result 🧪")]), new(ChatRole.User, "follow up")];

        if (streamingFollowUp)
        {
            await Collect(client.GetStreamingResponseAsync(history), []);
        }
        else
        {
            await client.GetResponseAsync(history);
        }

        using JsonDocument request = JsonDocument.Parse(handler.Requests[1].Body!);
        JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        JsonElement call = input.Single(item => item.GetProperty("type").GetString() == "function_call");
        Assert.AreEqual("call1", call.GetProperty("call_id").GetString());
        Assert.AreEqual("{\"value\":\"exact 🧪\"}", call.GetProperty("arguments").GetString());
        JsonElement result = input.Single(item => item.GetProperty("type").GetString() == "function_call_output");
        Assert.AreEqual("call1", result.GetProperty("call_id").GetString());
        Assert.AreEqual("result 🧪", result.GetProperty("output").GetString());
        Assert.IsFalse(handler.Requests[1].Body!.Contains("partial-", StringComparison.Ordinal));
        AssertDiagnostic(diagnostic, "incomplete", partialArguments, "partial-item", "partial-call", "search");
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow("error")]
    [DataRow("response.failed")]
    [DataRow("response.completed")]
    [DataRow("response.incomplete")]
    public async Task ProviderFailure_PrecedesBufferedArgumentConversionAndFinalization(string eventType)
    {
        string terminal = eventType == "error"
            ? ErrorEvent()
            : ResponseEvent(eventType, Envelope(eventType == "response.failed" ? "failed" : "incomplete", Error(), nullUsage: true));
        string sse = Prefix() + Sse(ItemDone(FunctionItem("incomplete", "{\"query\":\"Pa")), terminal);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertFailure(failure, client.ModelInfo);
        AssertPartialUpdates(updates);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
    }

    [TestMethod]
    public async Task Cancellation_DiscardsBufferedItemsAndDisposesBody()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Prefix() + Sse(ItemDone(FunctionItem("incomplete", "{\"query\":\"Pa"))));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        Task collection = Collect(client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates);
        try
        {
            await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            cancellation.Cancel();
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(TimeSpan.FromSeconds(10)));

        AssertPartialUpdates(updates);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsTrue(body.Disposed);
    }

    [TestMethod]
    public async Task EarlyDisposal_DoesNotPublishBufferedItems()
    {
        using HttpResponseMessage reply = SseResponse(Sse(ItemDone(FunctionItem("incomplete", "{\"query\":\"Pa")), TextDelta("marker"),
            ResponseEvent("response.incomplete", Envelope("incomplete"))));
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        await using (IAsyncEnumerator<ChatResponseUpdate> enumerator = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator())
        {
            Assert.IsTrue(await enumerator.MoveNextAsync());
            Assert.AreEqual("marker", enumerator.Current.Text);
            Assert.IsNull(enumerator.Current.FinishReason);
        }

        Assert.IsFalse(body.CanRead);
    }

    [TestMethod]
    public async Task PrematureEof_DoesNotFlushBufferedItems()
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(Prefix() + Sse(ItemDone(FunctionItem("incomplete", "{"))))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
        AssertPrematureEof(failure, client.ModelInfo);
        AssertPartialUpdates(updates);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MalformedCompletedArguments_KeepExistingJsonException(bool streaming)
    {
        string item = FunctionItem("completed", "{\"query\":\"Pa");
        using ScriptedHttpHandler handler = Reply(streaming, Envelope("incomplete", output: $"[{item}]"), item);
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        await Assert.ThrowsAsync<JsonException>(() => Read(client, streaming, []));
    }

    private static ScriptedHttpHandler Reply(bool streaming, string envelope, params string[] items)
        => new((_, _) => Task.FromResult(streaming ? SseResponse(FunctionStream(envelope, items)) : ScriptedHttpHandler.JsonResponse(envelope)));

    private static async Task<ChatResponse> Read(OpenAIResponsesChatClient client, bool streaming, List<ChatResponseUpdate> updates)
    {
        if (!streaming)
        {
            return await client.GetResponseAsync(Messages);
        }

        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        return updates.ToChatResponseWithRawRepresentation();
    }

    private static void AssertDiagnostic(ErrorContent error, string? status, string arguments, string? id = "fc1", string callId = "call1", string name = "echo")
    {
        Assert.AreEqual(DiagnosticCode, error.ErrorCode);
        Assert.AreEqual("Function call did not complete.", error.Message);
        Assert.IsNull(error.Details);
        FunctionCallResponseItem raw = (FunctionCallResponseItem)error.RawRepresentation!;
        Assert.AreEqual(id, raw.Id);
        Assert.AreEqual(callId, raw.CallId);
        Assert.AreEqual(name, raw.FunctionName);
        Assert.AreEqual(arguments, raw.FunctionArguments.ToString());
        Assert.IsNotNull(error.AdditionalProperties);
        Dictionary<string, object?> expected = new()
        {
            ["openai.responses.call_id"] = callId, ["openai.responses.function_name"] = name,
            ["openai.responses.function_arguments"] = arguments
        };
        if (id is not null)
        {
            expected["openai.responses.item_id"] = id;
        }

        if (status is not null)
        {
            expected["openai.responses.function_call_status"] = status;
        }

        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), error.AdditionalProperties.Keys.ToArray());
        foreach (KeyValuePair<string, object?> pair in expected)
        {
            Assert.AreEqual(pair.Value, error.AdditionalProperties[pair.Key]);
        }

        Assert.AreEqual(status is not null, raw.Status.HasValue);
        if (status is not null)
        {
            Assert.AreEqual(status switch
            {
                "in_progress" => FunctionCallStatus.InProgress, "incomplete" => FunctionCallStatus.Incomplete,
                _ => throw new AssertFailedException("Unexpected diagnostic status.")
            }, raw.Status!.Value);
        }
    }

    private static void AssertTerminalMetadata(List<ChatResponseUpdate> updates, ChatResponse response, ChatFinishReason finishReason)
    {
        ChatResponseUpdate terminal = updates.Last();
        Assert.AreEqual(finishReason, terminal.FinishReason);
        Assert.IsTrue(updates.SkipLast(1).All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SkipLast(1).SelectMany(update => update.Contents)
            .Where(content => content is FunctionCallContent or ErrorContent or UsageContent));
        UsageContent usage = updates.SelectMany(update => update.Contents).OfType<UsageContent>().Single();
        Assert.AreEqual(response.Usage!.InputTokenCount, usage.Details.InputTokenCount);
        Assert.AreEqual(response.Usage.OutputTokenCount, usage.Details.OutputTokenCount);
        Assert.AreEqual(response.Usage.TotalTokenCount, usage.Details.TotalTokenCount);
        Assert.AreEqual(response.Usage.CachedInputTokenCount, usage.Details.CachedInputTokenCount);
        Assert.AreEqual(response.Usage.ReasoningTokenCount, usage.Details.ReasoningTokenCount);
        if (response.AdditionalProperties?.ContainsKey(DetailsKey) == true)
        {
            Assert.AreSame(terminal.AdditionalProperties![DetailsKey], response.AdditionalProperties[DetailsKey]);
            Assert.AreSame(terminal.AdditionalProperties[DetailsKey], updates.ToChatResponse().AdditionalProperties![DetailsKey]);
        }
    }

    private static void AssertMetadata(ChatResponse response, string? reason, ChatFinishReason finishReason, bool hasDetails = true)
    {
        Assert.AreEqual(finishReason, response.FinishReason);
        Assert.AreEqual("resp1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(10L, response.Usage!.InputTokenCount);
        Assert.AreEqual(2L, response.Usage.OutputTokenCount);
        Assert.AreEqual(12L, response.Usage.TotalTokenCount);
        Assert.AreEqual(0L, response.Usage.CachedInputTokenCount);
        Assert.AreEqual(1L, response.Usage.ReasoningTokenCount);
        Assert.AreEqual(hasDetails, response.AdditionalProperties?.ContainsKey(DetailsKey) == true);
        Assert.AreEqual(reason is not null, response.AdditionalProperties?.ContainsKey(ReasonKey) == true);
        if (hasDetails)
        {
            Assert.IsInstanceOfType<ResponseIncompleteStatusDetails>(response.AdditionalProperties![DetailsKey]);
        }

        if (reason is not null)
        {
            Assert.AreEqual(reason, response.AdditionalProperties![ReasonKey]);
        }

        if (!hasDetails)
        {
            Assert.IsNull(response.AdditionalProperties);
        }
    }
}