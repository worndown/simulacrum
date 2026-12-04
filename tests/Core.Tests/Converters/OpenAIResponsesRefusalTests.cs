using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAIResponsesRefusalTests
{
    private const string Refusal = "Cannot assist.";
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "hi")];

    [TestMethod]
    public async Task NonStreaming_PreservesMessageNativePartAndCompletionMetadata()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Envelope(output: $"[{RefusalItem(Refusal)}]"));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);

        ChatResponse response = await client.GetResponseAsync(Messages);

        ChatMessage message = response.Messages.Single();
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        ErrorContent error = (ErrorContent)message.Contents.Single();
        AssertRefusal(error, Refusal);
        ClientResult<ResponseResult> raw = (ClientResult<ResponseResult>)message.RawRepresentation!;
        ResponseContentPart part = ((MessageResponseItem)raw.Value.OutputItems.Single()).Content.Single();
        Assert.AreSame(part, error.RawRepresentation);
        AssertCompletion(response);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Streaming_EmitsCompletedRefusalOnceWithOrWithoutDeltas(bool includePrelude)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(RefusalStream(Refusal, includePrelude))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(2, updates);
        AssertRefusal((ErrorContent)updates[0].Contents.Single(), Refusal);
        Assert.AreEqual(ChatRole.Assistant, updates[0].Role);
        Assert.AreEqual("resp1", updates[0].ResponseId);
        Assert.AreEqual("test-model", updates[0].ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), updates[0].CreatedAt);
        Assert.IsNull(updates[0].FinishReason);
        Assert.AreEqual(ChatFinishReason.Stop, updates[1].FinishReason);
        Assert.IsInstanceOfType<UsageContent>(updates[1].Contents.Single());
        AssertCompletion(updates.ToChatResponseWithRawRepresentation());
        Assert.AreEqual("", string.Concat(updates.Select(update => update.Text)));
    }

    [TestMethod]
    public async Task Streaming_UsesOutputItemCompletionAsTheAuthoritativeEvent()
    {
        // Marker deltas expose event ordering without transport timing assumptions.
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
                     + RefusalPrelude(Refusal)
                     + Sse(TextDelta("before item"), ItemDone(RefusalItem(Refusal)), TextDelta("after item"),
                         ResponseEvent("response.completed", Envelope(output: $"[{RefusalItem(Refusal)}]")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(4, updates);
        Assert.AreEqual("before item", updates[0].Text);
        AssertRefusal((ErrorContent)updates[1].Contents.Single(), Refusal);
        Assert.AreEqual("after item", updates[2].Text);
        Assert.IsInstanceOfType<UsageContent>(updates[3].Contents.Single());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MixedContent_PreservesEveryRefusalAndCitationWithoutRepeatingText(bool streaming)
    {
        const string citedText = """
                                 {"type":"output_text","text":"Cited answer.","annotations":[{"type":"url_citation","url":"https://example.com/source","title":"Source","start_index":0,"end_index":13}]}
                                 """;
        const string plainText = """{"type":"output_text","text":"Plain answer.","annotations":[]}""";
        string first = MessageItem($"{citedText},{RefusalPart(Refusal)},{plainText},{RefusalPart(Refusal)}");
        string second = MessageItem($"{RefusalPart(Refusal)},{RefusalPart("Another refusal.")}", "msg2");
        string envelope = Envelope(output: $"[{first},{second}]");
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
            TextDelta("Cited "), TextDelta("answer."), TextDelta("Plain answer.", contentIndex: 2),
            ItemDone(first), ItemDone(second, 1), ResponseEvent("response.completed", envelope));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(sse)
            : ScriptedHttpHandler.JsonResponse(envelope)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        ChatResponse response;
        if (streaming)
        {
            await Collect(client.GetStreamingResponseAsync(Messages), updates);
            response = updates.ToChatResponseWithRawRepresentation();
            Assert.HasCount(6, updates);
            Assert.HasCount(4, updates[3].Contents);
            TextContent annotation = (TextContent)updates[3].Contents[0];
            Assert.AreEqual("", annotation.Text);
            Assert.IsInstanceOfType<ErrorContent>(updates[3].Contents[1]);
            TextContent plain = (TextContent)updates[3].Contents[2];
            Assert.AreEqual("", plain.Text);
            Assert.AreEqual("Plain answer.", plain.AdditionalProperties!["openai.responses.completed_text"]);
            Assert.IsInstanceOfType<ErrorContent>(updates[3].Contents[3]);
            Assert.HasCount(2, updates[4].Contents);
        }
        else
        {
            response = await client.GetResponseAsync(Messages);
        }

        Assert.AreEqual("Cited answer.Plain answer.", response.Text);
        ErrorContent[] errors = response.Messages.SelectMany(message => message.Contents).OfType<ErrorContent>().ToArray();
        CollectionAssert.AreEqual(new[] { Refusal, Refusal, Refusal, "Another refusal." }, errors.Select(error => error.Message).ToArray());
        foreach (ErrorContent error in errors)
        {
            AssertRefusal(error, error.Message);
        }

        Assert.AreEqual(errors.Length, errors.Select(error => error.RawRepresentation).Distinct(ReferenceEqualityComparer.Instance).Count());
        CitationAnnotation citation = response.Messages.SelectMany(message => message.Contents).OfType<TextContent>()
            .SelectMany(text => text.Annotations ?? []).OfType<CitationAnnotation>().Single();
        Assert.AreEqual(new Uri("https://example.com/source"), citation.Url);
        Assert.AreEqual("Source", citation.Title);
        AssertCompletion(response);
    }

    [TestMethod]
    [DataRow(false, "Cannot assist.")]
    [DataRow(true, "Cannot assist.")]
    [DataRow(false, "")]
    [DataRow(true, "")]
    [DataRow(false, " \t\r\n ")]
    [DataRow(true, " \t\r\n ")]
    [DataRow(false, "  Не могу помочь 🧪 — 拒否\t\r\n  ")]
    [DataRow(true, "  Не могу помочь 🧪 — 拒否\t\r\n  ")]
    public async Task ReturnedHistory_ReplaysExactRefusalPartsThroughTheAdapter(bool streaming, string refusal)
    {
        string first = MessageItem($"{RefusalPart(refusal)},{RefusalPart(refusal)}");
        string second = MessageItem(RefusalPart("Second refusal."), "msg2");
        string envelope = Envelope(output: $"[{first},{second}]");
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
                     + RefusalPrelude(refusal)
                     + Sse(ItemDone(first), ItemDone(second, 1), ResponseEvent("response.completed", envelope));
        Queue<HttpResponseMessage> replies = new([
            streaming ? SseResponse(sse) : ScriptedHttpHandler.JsonResponse(envelope),
            streaming ? SseResponse(CompleteStream()) : ScriptedHttpHandler.JsonResponse(Envelope(output: $"[{TextItem("ok")}]"))
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        ChatResponse response;
        if (streaming)
        {
            await Collect(client.GetStreamingResponseAsync(Messages), updates);
            response = updates.ToChatResponseWithRawRepresentation();
        }
        else
        {
            response = await client.GetResponseAsync(Messages);
        }

        ChatMessage[] history = [.. Messages, .. response.Messages, new(ChatRole.User, "follow up")];
        if (streaming)
        {
            await Collect(client.GetStreamingResponseAsync(history), []);
        }
        else
        {
            await client.GetResponseAsync(history);
        }

        Assert.HasCount(2, handler.Requests);
        AssertRefusalReplay(handler.Requests[1].Body!, "follow up", refusal, refusal, "Second refusal.");
        ErrorContent[] errors = response.Messages.SelectMany(message => message.Contents).OfType<ErrorContent>().ToArray();
        Assert.HasCount(3, errors);
        AssertRefusal(errors[0], refusal);
        AssertRefusal(errors[1], refusal);
        AssertRefusal(errors[2], "Second refusal.");
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StreamingAggregation_PreservesErrorContentAndNativePartsByReference(bool preserveRaw)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(RefusalStream(Refusal))));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        ErrorContent original = updates.SelectMany(update => update.Contents).OfType<ErrorContent>().Single();

        ChatResponse response = preserveRaw ? updates.ToChatResponseWithRawRepresentation() : updates.ToChatResponse();

        ErrorContent aggregated = (ErrorContent)response.Messages.Single().Contents.Single();
        Assert.AreSame(original, aggregated);
        Assert.AreSame(original.RawRepresentation, aggregated.RawRepresentation);
        AssertRefusal(aggregated, Refusal);
        AssertCompletion(response);
    }

    [TestMethod]
    [DataRow("response.failed", false)]
    [DataRow("response.failed", true)]
    [DataRow("error", false)]
    [DataRow("error", true)]
    public async Task ProviderFailure_PreservesOnlyRefusalsWhoseItemsAlreadyCompleted(string eventType, bool afterItem)
    {
        string failureEvent = eventType == "error" ? ErrorEvent() : ResponseEvent(eventType, Envelope("failed", Error()));
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
                     + RefusalPrelude(Refusal) + (afterItem ? Sse(ItemDone(RefusalItem(Refusal))) : "")
                     + Sse(failureEvent, ItemDone(RefusalItem(Refusal)), ResponseEvent("response.completed", Envelope()));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(client.GetStreamingResponseAsync(Messages), updates));

        AssertFailure(failure, client.ModelInfo);
        Assert.HasCount(afterItem ? 1 : 0, updates);
        if (afterItem)
        {
            AssertRefusal((ErrorContent)updates.Single().Contents.Single(), Refusal);
        }

        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("response.completed", "completed", "stop")]
    [DataRow("response.incomplete", "incomplete", "length")]
    public async Task TerminalOutputCopy_DoesNotEmitRefusalWithoutCompletedItem(string eventType, string status, string finishReason)
    {
        string sse = Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
                     + RefusalPrelude(Refusal)
                     + Sse(ResponseEvent(eventType, Envelope(status, output: $"[{RefusalItem(Refusal)}]")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.AreEqual(new ChatFinishReason(finishReason), updates.Single().FinishReason);
        Assert.IsInstanceOfType<UsageContent>(updates.Single().Contents.Single());
    }

    private static void AssertRefusal(ErrorContent error, string message)
    {
        Assert.AreEqual(message, error.Message);
        Assert.IsInstanceOfType<ResponseContentPart>(error.RawRepresentation);
        ResponseContentPart part = (ResponseContentPart)error.RawRepresentation!;
        Assert.AreEqual(ResponseContentPartKind.Refusal, part.Kind);
        Assert.AreEqual(message, part.Refusal);
        Assert.IsNull(error.ErrorCode);
        Assert.IsNull(error.Details);
        Assert.IsNull(error.AdditionalProperties);
    }

    private static void AssertCompletion(ChatResponse response)
    {
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual("resp1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(10L, response.Usage!.InputTokenCount);
        Assert.AreEqual(2L, response.Usage.OutputTokenCount);
        Assert.AreEqual(12L, response.Usage.TotalTokenCount);
        Assert.AreEqual(0L, response.Usage.CachedInputTokenCount);
        Assert.AreEqual(1L, response.Usage.ReasoningTokenCount);
    }
}