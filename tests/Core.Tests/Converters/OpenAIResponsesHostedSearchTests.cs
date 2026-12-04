using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesHostedSearchTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesHostedSearchTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "question")];

    public static IEnumerable<object?[]> StatusCases()
    {
        foreach (string type in SearchTypes)
        foreach (string? status in Statuses(type))
        foreach (bool streaming in new[] { false, true })
        foreach (bool text in new[] { false, true })
        foreach (bool nullUsage in new[] { false, true })
        {
            yield return [type, status, streaming, text, nullUsage];
        }
    }

    public static IEnumerable<object?[]> ResponseCases()
    {
        foreach (string type in SearchTypes)
        foreach (bool streaming in new[] { false, true })
        foreach (string reason in new[] { "completed", "max_output_tokens", "content_filter", "missing" })
        foreach (bool hasCall in new[] { false, true })
        {
            yield return [type, streaming, reason, hasCall];
        }
    }

    public static IEnumerable<object?[]> FinalizationCases()
    {
        foreach (string type in SearchTypes)
        foreach (string scenario in new[] { "duplicate", "terminal-only", "buffered-only", "success-replaces", "failure-replaces", "unfinished-replaces", "success-finalized", "failure-finalized" })
        {
            yield return [type, scenario];
        }
    }

    public static IEnumerable<object?[]> ReplayCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool followUp in new[] { false, true })
        foreach (string status in new[] { "failed", "in_progress" })
        {
            yield return [streaming, followUp, status];
        }
    }

    public static IEnumerable<object?[]> FailureCases()
    {
        foreach (string type in SearchTypes)
        foreach (string eventType in new[] { "error", "response.failed", "response.completed", "response.incomplete" })
        foreach (bool late in new[] { false, true })
        {
            yield return [type, eventType, late];
        }
    }

    [TestMethod]
    [DynamicData(nameof(StatusCases))]
    public async Task StatusParity_PreservesContentDiagnosticsAndCompletion(string type, string? status, bool streaming, bool text, bool nullUsage)
    {
        string search = StatusItem(type, status);
        string[] items = text ? [TextItem(Answer), search] : [search];
        string envelope = Envelope(output: $"[{string.Join(',', items)}]", nullUsage: nullUsage);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SearchReply(streaming, envelope, items)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await Read(client, streaming, updates);

        Assert.AreEqual(text ? Answer : "", response.Text);
        AssertMetadata(response, ChatFinishReason.Stop, nullUsage);
        ErrorContent[] errors = response.Messages.SelectMany(message => message.Contents).OfType<ErrorContent>().ToArray();
        Assert.HasCount(status == "completed" ? 0 : 1, errors);
        if (errors.Length > 0)
        {
            AssertSearch(errors[0], type, status);
            if (!streaming)
            {
                ResponseResult raw = ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value;
                Assert.AreSame(raw.OutputItems[^1], errors[0].RawRepresentation);
            }
        }

        if (streaming)
        {
            Assert.IsEmpty(updates.SkipLast(1).SelectMany(update => update.Contents).OfType<ErrorContent>());
            Assert.IsTrue(updates.SkipLast(1).All(update => update.FinishReason is null));
            Assert.AreEqual(ChatFinishReason.Stop, updates[^1].FinishReason);
            UsageContent[] usage = updates.SelectMany(update => update.Contents).OfType<UsageContent>().ToArray();
            Assert.HasCount(nullUsage ? 0 : 1, usage);
            if (!nullUsage)
            {
                Assert.AreSame(usage[0], updates[^1].Contents[^1]);
            }

            foreach (ChatResponse aggregated in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
            {
                Assert.AreEqual(response.Text, aggregated.Text);
                AssertMetadata(aggregated, ChatFinishReason.Stop, nullUsage);
                ErrorContent[] retained = aggregated.Messages.SelectMany(message => message.Contents).OfType<ErrorContent>().ToArray();
                CollectionAssert.AreEqual(errors, retained);
                for (int index = 0; index < errors.Length; index++)
                {
                    Assert.AreSame(errors[index].RawRepresentation, retained[index].RawRepresentation);
                }
            }
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DynamicData(nameof(ResponseCases))]
    public async Task ResponseStatus_TakesPrecedenceOverSearchAndCompletedCalls(string type, bool streaming, string reason, bool hasCall)
    {
        string search = SearchItem(type);
        string[] items = hasCall ? [TextItem(Answer), search, FunctionItem()] : [TextItem(Answer), search];
        string envelope = Envelope(reason == "completed" ? "completed" : "incomplete", output: $"[{string.Join(',', items)}]",
            incompleteDetails: reason is "completed" or "missing" ? null : IncompleteDetails(reason));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SearchReply(streaming, envelope, items)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response = await Read(client, streaming, updates);

        ChatFinishReason finish = reason switch
        {
            "completed" => hasCall ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
            "content_filter" => ChatFinishReason.ContentFilter, _ => ChatFinishReason.Length
        };
        AssertMetadata(response, finish, false);
        Assert.AreEqual(Answer, response.Text);
        AssertSearch(response.Messages.Single().Contents.OfType<ErrorContent>().Single(), type, "failed");
        Assert.HasCount(hasCall ? 1 : 0, response.Messages.Single().Contents.OfType<FunctionCallContent>().ToArray());
        if (reason is "max_output_tokens" or "content_filter")
        {
            Assert.AreEqual(reason, response.AdditionalProperties!["openai.responses.incomplete_reason"]);
            object details = response.AdditionalProperties["openai.responses.incomplete_details"]!;
            if (streaming)
            {
                Assert.AreSame(details, updates[^1].AdditionalProperties!["openai.responses.incomplete_details"]);
                Assert.AreSame(details, updates.ToChatResponse().AdditionalProperties!["openai.responses.incomplete_details"]);
            }
            else
            {
                Assert.AreSame(details, ((ClientResult<ResponseResult>)response.Messages.Single().RawRepresentation!).Value.IncompleteStatusDetails);
            }
        }
        else
        {
            Assert.IsNull(response.AdditionalProperties);
        }
    }

    [TestMethod]
    [DynamicData(nameof(FinalizationCases))]
    public async Task Streaming_FinalizesEachOutputIndexOnceWithAuthoritativeTerminalItems(string type, string scenario)
    {
        string bufferedStatus = scenario is "failure-replaces" or "unfinished-replaces" ? "completed" : "in_progress";
        string terminalStatus = scenario is "success-replaces" or "success-finalized" ? "completed"
            : scenario == "unfinished-replaces" ? "searching" : "failed";
        string buffered = SearchItem(type, bufferedStatus, "buffered");
        string terminal = SearchItem(type, terminalStatus, "terminal");
        List<string> events = [ResponseEvent("response.created", Envelope("in_progress", nullUsage: true))];
        if (scenario != "terminal-only")
        {
            events.AddRange([ItemDone(buffered), ItemDone(buffered)]);
        }

        events.Add(TextDelta("marker", 1));
        string output = scenario == "buffered-only" ? "[]" : $"[{terminal}]";
        events.Add(ResponseEvent("response.completed", Envelope(output: output)));

        // Both successes and diagnostics must stay finalized even if later item/terminal copies disagree.
        if (scenario is "success-finalized" or "failure-finalized")
        {
            events.Add(ItemDone(SearchItem(type, "failed", "late")));
        }

        events.Add(ResponseEvent("response.completed", Envelope(output: scenario is "success-finalized" or "failure-finalized"
            ? $"[{SearchItem(type, "failed", "late")}]"
            : output)));
        using HttpResponseMessage reply = SseResponse(Sse(events.ToArray()));
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(3, updates);
        Assert.AreEqual("marker", updates[0].Text);
        Assert.IsEmpty(updates[0].Contents.OfType<ErrorContent>());
        Assert.IsNull(updates[0].FinishReason);
        ErrorContent[] errors = updates.SelectMany(update => update.Contents).OfType<ErrorContent>().ToArray();
        Assert.HasCount(terminalStatus == "completed" && scenario != "buffered-only" ? 0 : 1, errors);
        if (errors.Length > 0)
        {
            AssertSearch(errors[0], type, scenario == "buffered-only" ? bufferedStatus : terminalStatus,
                scenario == "buffered-only" ? "buffered" : "terminal");
        }

        Assert.IsEmpty(updates[^1].Contents.OfType<ErrorContent>());
        Assert.IsTrue(updates.Skip(1).All(update => update.FinishReason == ChatFinishReason.Stop));
        Assert.IsTrue(updates.Skip(1).All(update => update.Contents[^1] is UsageContent));
        Assert.IsFalse(body.CanRead);
    }

    [TestMethod]
    [DataRow("completed", "tool_calls")]
    [DataRow("incomplete", "length")]
    public async Task Streaming_MergesMixedItemsInOutputIndexOrderWithoutDeduplicatingEqualDiagnostics(string status, string finish)
    {
        string[] items =
        [
            SearchItem("web_search"), FunctionItem(), SearchItem("file_search"),
            SearchItem("web_search"), FunctionItem("incomplete", "{", "partial", "partial-call")
        ];
        string sse = Prefix() + Sse(ItemDone(items[4], 4), ItemDone(items[3], 3), ItemDone(items[0], 0), ItemDone(items[1], 1),
            ResponseEvent(status == "completed" ? "response.completed" : "response.incomplete", Envelope(status, output: $"[{string.Join(',', items)}]")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        AssertPartialUpdates(updates.SkipLast(1).ToList());
        ChatResponseUpdate terminal = updates[^1];
        Assert.AreEqual(new ChatFinishReason(finish), terminal.FinishReason);
        Assert.HasCount(6, terminal.Contents);
        AssertSearch((ErrorContent)terminal.Contents[0], "web_search", "failed");
        Assert.IsInstanceOfType<FunctionCallContent>(terminal.Contents[1]);
        AssertSearch((ErrorContent)terminal.Contents[2], "file_search", "failed");
        AssertSearch((ErrorContent)terminal.Contents[3], "web_search", "failed");
        Assert.AreNotSame(terminal.Contents[0], terminal.Contents[3]);
        Assert.AreEqual("openai_responses_function_call_incomplete", ((ErrorContent)terminal.Contents[4]).ErrorCode);
        Assert.IsInstanceOfType<UsageContent>(terminal.Contents[5]);
    }

    [TestMethod]
    [DataRow("web_search")]
    [DataRow("file_search")]
    public async Task Streaming_IgnoresSearchNotificationsUntilTerminalFinalization(string type)
    {
        string sse = Sse(SearchNotification(type, "in_progress"), SearchNotification(type, "searching"), SearchNotification(type, "completed"),
            ItemDone(SearchItem(type)), TextDelta("marker", 1), ResponseEvent("response.completed", Envelope()));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        Assert.HasCount(2, updates);
        Assert.AreEqual("marker", updates[0].Text);
        AssertSearch(updates[1].Contents.OfType<ErrorContent>().Single(), type, "failed");
    }

    [TestMethod]
    [DynamicData(nameof(ReplayCases))]
    public async Task Replay_OmitsBothSearchCodesAndRetainsTextCompletedCallsAndResults(bool streaming, bool followUp, string status)
    {
        string[] items = [TextItem(Answer), SearchItem("web_search", status), FunctionItem(), SearchItem("file_search", status)];
        string envelope = Envelope(output: $"[{string.Join(',', items)}]");
        Queue<HttpResponseMessage> replies = new([SearchReply(streaming, envelope, items), SearchReply(followUp, Envelope(output: $"[{TextItem("ok")}]"), TextItem("ok"))]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        ChatResponse response = await Read(client, streaming, updates);
        ErrorContent[] errors = response.Messages.Single().Contents.OfType<ErrorContent>().ToArray();
        Assert.HasCount(2, errors);
        ChatMessage[] history = [.. Messages, .. response.Messages, new(ChatRole.Tool, [new FunctionResultContent("call1", "tool result")]), new(ChatRole.User, "follow up")];
        if (followUp)
        {
            await Collect(client.GetStreamingResponseAsync(history), []);
        }
        else
        {
            await client.GetResponseAsync(history);
        }

        AssertSearchReplay(handler.Requests[1].Body!, Answer, true);
        AssertSearch(errors[0], "web_search", status);
        AssertSearch(errors[1], "file_search", status);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow(false, "web_search")]
    [DataRow(true, "web_search")]
    [DataRow(false, "file_search")]
    [DataRow(true, "file_search")]
    public async Task MissingItemId_OmitsMetadata(bool streaming, string type)
    {
        string item = SearchItem(type, id: null);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SearchReply(streaming, Envelope(output: $"[{item}]"), item)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        ChatResponse response = await Read(client, streaming, []);
        AssertSearch(response.Messages.Single().Contents.OfType<ErrorContent>().Single(), type, "failed", null);
    }

    [TestMethod]
    [DynamicData(nameof(FailureCases))]
    public async Task Streaming_ProviderFailurePrecedesFinalizationAndLateFailuresStillPropagate(string type, string eventType, bool late)
    {
        string search = SearchItem(type);
        string failureEvent = eventType == "error"
            ? ErrorEvent()
            : ResponseEvent(eventType, Envelope(eventType == "response.failed" ? "failed" : "incomplete", Error(), output: $"[{search}]"));
        string sse = Prefix() + Sse(ItemDone(search, 1))
                              + (late ? Sse(ResponseEvent("response.completed", Envelope())) : "") + Sse(failureEvent);
        using HttpResponseMessage reply = SseResponse(sse);
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
        AssertFailure(failure, client.ModelInfo);
        AssertPartialUpdates(late ? updates.SkipLast(1).ToList() : updates);
        ErrorContent[] errors = updates.SelectMany(update => update.Contents).OfType<ErrorContent>().ToArray();
        Assert.HasCount(late ? 1 : 0, errors);
        if (late)
        {
            AssertSearch(errors[0], type, "failed");
        }

        Assert.IsFalse(body.CanRead);
    }

    [TestMethod]
    [DataRow("web_search")]
    [DataRow("file_search")]
    public async Task NonStreaming_ProviderFailureTakesPrecedence(string type)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Envelope("completed", Error(), $"[{TextItem(Answer)},{SearchItem(type)}]"));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync(Messages));
        AssertFailure(failure, client.ModelInfo);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("web_search", false)]
    [DataRow("web_search", true)]
    [DataRow("file_search", false)]
    [DataRow("file_search", true)]
    public async Task InterruptedStream_DiscardsBufferedSearchAndDisposesBody(string type, bool cancel)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(ItemDone(SearchItem(type)), TextDelta("marker", 1)));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        await using (IAsyncEnumerator<ChatResponseUpdate> enumerator = client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            Assert.IsTrue(await enumerator.MoveNextAsync());
            Assert.AreEqual("marker", enumerator.Current.Text);
            Assert.IsEmpty(enumerator.Current.Contents.OfType<ErrorContent>());
            Assert.IsNull(enumerator.Current.FinishReason);
            if (cancel)
            {
                Task<bool> next = enumerator.MoveNextAsync().AsTask();
                try
                {
                    await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
                finally
                {
                    cancellation.Cancel();
                }

                await Assert.ThrowsAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }

        Assert.IsTrue(body.Disposed);
    }

    [TestMethod]
    [DataRow("web_search")]
    [DataRow("file_search")]
    public async Task PrematureEof_DoesNotFlushSearches(string type)
    {
        using HttpResponseMessage reply = SseResponse(Prefix() + Sse(ItemDone(SearchItem(type), 1)));
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));
        AssertPrematureEof(failure, client.ModelInfo);
        AssertPartialUpdates(updates);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsFalse(body.CanRead);
    }

    private static async Task<ChatResponse> Read(OpenAIResponsesChatClient client, bool streaming, List<ChatResponseUpdate> updates)
    {
        if (!streaming)
        {
            return await client.GetResponseAsync(Messages);
        }

        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        return updates.ToChatResponseWithRawRepresentation();
    }

    private static void AssertMetadata(ChatResponse response, ChatFinishReason finish, bool nullUsage)
    {
        Assert.AreEqual(finish, response.FinishReason);
        Assert.AreEqual("resp1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        if (nullUsage)
        {
            Assert.IsNull(response.Usage);
        }
        else
        {
            Assert.AreEqual(10L, response.Usage!.InputTokenCount);
            Assert.AreEqual(2L, response.Usage.OutputTokenCount);
            Assert.AreEqual(12L, response.Usage.TotalTokenCount);
            Assert.AreEqual(0L, response.Usage.CachedInputTokenCount);
            Assert.AreEqual(1L, response.Usage.ReasoningTokenCount);
        }
    }
}