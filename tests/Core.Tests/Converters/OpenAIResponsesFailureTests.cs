using System.ClientModel;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesFailureTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "hi")];

    public static IEnumerable<object?[]> FailureDetails
    {
        get
        {
            foreach (string path in new[] { "response", "failed-event", "error-event" })
            {
                yield return [path, null, null];
                yield return [path, "Unexpected_Future_Code", null];
                yield return [path, null, "  Ошибка 🧪\t\r\n provider failure  "];
                yield return [path, " Unexpected_Future_Code\t ", "  Ошибка 🧪\t\r\n provider failure  "];
                yield return [path, "", ""];
                yield return [path, " \t ", " \r\n "];
            }
        }
    }

    [TestMethod]
    [DataRow(false, "empty")]
    [DataRow(true, "empty")]
    [DataRow(false, "function")]
    [DataRow(true, "function")]
    [DataRow(false, "web-search")]
    [DataRow(true, "web-search")]
    [DataRow(false, "file-search")]
    [DataRow(true, "file-search")]
    public async Task FailedEnvelope_TakesPrecedenceOverOutputAndUsage(bool nullUsage, string outputKind)
    {
        string output = outputKind switch
        {
            "empty" => "[]",
            "function" => $"[{FunctionCall.Replace("{}", "{invalid", StringComparison.Ordinal)}]",
            "web-search" => """[{"type":"web_search_call","id":"ws1","status":"failed","action":{"type":"search","query":"query"}}]""",
            "file-search" => """[{"type":"file_search_call","id":"fs1","status":"failed","queries":["query"]}]""",
            _ => throw new ArgumentOutOfRangeException(nameof(outputKind))
        };
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Envelope("failed", Error(), output, nullUsage));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync(Messages));

        AssertFailure(failure, client.ModelInfo);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("completed")]
    [DataRow("incomplete")]
    [DataRow("in_progress")]
    [DataRow(null)]
    public async Task ErrorEnvelope_ThrowsRegardlessOfStatus(string? status)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Envelope(status, Error(), nullUsage: true));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync(Messages));

        AssertFailure(failure, client.ModelInfo);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedEnvelope_ThrowsWithoutErrorObject(bool nullUsage)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Envelope("failed", nullUsage: nullUsage));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync(Messages));

        AssertFailure(failure, client.ModelInfo, null, null);
    }

    [TestMethod]
    [DynamicData(nameof(FailureDetails))]
    public async Task Failure_PreservesExactDetailsAndUsesDescriptiveFallback(string path, string? code, string? message)
    {
        string envelope = Envelope("failed", Error(code, message), nullUsage: true);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(path == "response"
            ? ScriptedHttpHandler.JsonResponse(envelope)
            : SseResponse(Sse(path == "failed-event" ? ResponseEvent("response.failed", envelope) : ErrorEvent(code, message)))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(async () =>
        {
            if (path == "response")
            {
                await client.GetResponseAsync(Messages);
            }
            else
            {
                await Collect(client.GetStreamingResponseAsync(Messages), []);
            }
        });

        AssertFailure(failure, client.ModelInfo, code, message);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("failed", false)]
    [DataRow("failed", true)]
    [DataRow("no-error", false)]
    [DataRow("no-error", true)]
    [DataRow("no-status", false)]
    [DataRow("no-status", true)]
    [DataRow("no-response", false)]
    [DataRow("no-response", true)]
    [DataRow("error", false)]
    [DataRow("error", true)]
    public async Task FailureEvent_ThrowsEvenWithoutEnvelopeDetailsAndRetainsDeliveredUpdates(string shape, bool afterOutput)
    {
        string failureEvent = shape switch
        {
            "failed" => ResponseEvent("response.failed", Envelope("failed", Error(), nullUsage: true)),
            "no-error" => ResponseEvent("response.failed", Envelope("completed", nullUsage: true)),
            "no-status" => ResponseEvent("response.failed", Envelope(null, nullUsage: true)),
            "no-response" => """{"type":"response.failed","sequence_number":10}""",
            "error" => ErrorEvent(),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        using HttpResponseMessage reply = SseResponse((afterOutput ? Prefix() : "") + Sse(failureEvent));
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        bool hasDetails = shape is "failed" or "error";
        AssertFailure(failure, client.ModelInfo, hasDetails ? "server_error" : null, hasDetails ? "Generation failed." : null);
        AssertPartialUpdates(updates, afterOutput ? "partial" : "", afterOutput ? "thinking" : "");
        Assert.IsFalse(body.CanRead, "The SDK response body must be disposed before failure reaches the caller.");
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("response.completed", "failed", false)]
    [DataRow("response.completed", "failed", true)]
    [DataRow("response.completed", "completed", true)]
    [DataRow("response.incomplete", "failed", false)]
    [DataRow("response.incomplete", "failed", true)]
    [DataRow("response.incomplete", "incomplete", true)]
    public async Task TerminalEnvelope_RejectsFailureBeforePublishingBufferedCallsOrUsage(string eventType, string status, bool hasError)
    {
        string sse = Prefix() + Sse(ItemDone(FunctionCall), ResponseEvent(eventType, Envelope(status, hasError ? Error() : null, nullUsage: true)));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertFailure(failure, client.ModelInfo, hasError ? "server_error" : null, hasError ? "Generation failed." : null);
        AssertPartialUpdates(updates);
    }

    [TestMethod]
    [DataRow("response.failed")]
    [DataRow("error")]
    public async Task Failure_DiscardsBufferedCallsAndDoesNotEnumerateTrailingCompletionOrMalformedEvent(string eventType)
    {
        string failureEvent = eventType == "error" ? ErrorEvent() : ResponseEvent(eventType, Envelope("failed", Error()));
        string sse = Prefix() + Sse(ItemDone(FunctionCall), failureEvent, ResponseEvent("response.completed", Envelope()))
                              + "event: response.output_text.delta\ndata: {invalid\n\n";
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertFailure(failure, client.ModelInfo);
        AssertPartialUpdates(updates);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("response.failed")]
    [DataRow("error")]
    public async Task FailureAfterOrdinaryCompletion_StillPropagatesAndRetainsEarlierTerminalUpdate(string eventType)
    {
        string failureEvent = eventType == "error" ? ErrorEvent() : ResponseEvent(eventType, Envelope("failed", Error()));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(CompleteStream() + Sse(failureEvent))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertFailure(failure, client.ModelInfo);
        Assert.HasCount(2, updates);
        Assert.AreEqual("ok", updates[0].Text);
        Assert.AreEqual(ChatFinishReason.Stop, updates[1].FinishReason);
        Assert.HasCount(1, updates[1].Contents.OfType<UsageContent>().ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HttpFailure_RemainsSdkException(bool streaming)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse(
            """{"error":{"code":"bad_request","message":"HTTP failure","type":"invalid_request_error"}}""", HttpStatusCode.BadRequest)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        ClientResultException failure = await Assert.ThrowsExactlyAsync<ClientResultException>(async () =>
        {
            if (streaming)
            {
                await Collect(client.GetStreamingResponseAsync(Messages), []);
            }
            else
            {
                await client.GetResponseAsync(Messages);
            }
        });

        Assert.AreEqual(400, failure.Status);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task MalformedSse_RemainsJsonExceptionAndDisposesBody()
    {
        using HttpResponseMessage reply = SseResponse(Prefix() + "event: response.failed\ndata: {invalid\n\n");
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Assert.ThrowsAsync<JsonException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertPartialUpdates(updates);
        Assert.IsFalse(body.CanRead);
    }

    [TestMethod]
    public async Task TransportFailure_RemainsOriginalExceptionAndDisposesBody()
    {
        using ControlledAnthropicSseStream body = new();
        IOException expected = new("Connection interrupted.");
        body.Append(Prefix());
        body.Fail(expected);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        IOException failure = await Assert.ThrowsExactlyAsync<IOException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        Assert.AreSame(expected, failure);
        AssertPartialUpdates(updates);
        Assert.IsTrue(body.Disposed);
    }

    [TestMethod]
    public async Task CancellationDuringRead_PropagatesAndDisposesBody()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Prefix());
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        Task collection = Collect(client.GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token), updates);
        await body.ReadPending.Task.WaitAsync(TimeSpan.FromSeconds(10));

        cancellation.Cancel();
        OperationCanceledException failure = await Assert.ThrowsAsync<OperationCanceledException>(() => collection.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.IsTrue(failure.CancellationToken.IsCancellationRequested);
        AssertPartialUpdates(updates);
        Assert.IsTrue(body.Disposed);
    }

    [TestMethod]
    public async Task EarlyDisposal_DisposesBodyWithoutConsumingPendingFailure()
    {
        using HttpResponseMessage reply = SseResponse(Sse(TextDelta("partial"), ErrorEvent()));
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        IAsyncEnumerator<ChatResponseUpdate> enumerator = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        try
        {
            Assert.IsTrue(await enumerator.MoveNextAsync());
            Assert.AreEqual("partial", enumerator.Current.Text);
        }
        finally
        {
            await enumerator.DisposeAsync();
        }

        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
    }
}