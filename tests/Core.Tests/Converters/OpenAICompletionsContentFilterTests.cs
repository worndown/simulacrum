using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAICompletionsContentFilterTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "question")];

    [TestMethod]
    public async Task ReportedReproduction_ReturnsPartialTextFilterReasonAndTrailingUsage()
    {
        using HttpResponseMessage reply = SseResponse(Sse(Chunk(text: "partial"),
            Chunk(finishReason: "content_filter"), UsageChunk()) + Done);
        Stream body = await reply.Content.ReadAsStreamAsync();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(reply));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(2, updates);
        Assert.AreEqual("partial", updates[0].Text);
        AssertTerminal(updates);
        AssertFilteredResponse(updates.ToChatResponse(), "partial");
        AssertFilteredResponse(updates.ToChatResponseWithRawRepresentation(), "partial");
        Assert.IsFalse(body.CanRead);
        Assert.HasCount(1, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests.Single().Body!);
        Assert.IsTrue(request.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
    }

    [TestMethod]
    [DataRow(null, false, true)]
    [DataRow(null, false, false)]
    [DataRow("partial", false, true)]
    [DataRow("partial", false, false)]
    [DataRow(" on finish \r\n", true, true)]
    [DataRow(" on finish \r\n", true, false)]
    public async Task ContentAndUsageVariants_PreserveExactTextAndAvailableCounts(string? text, bool textOnFinish, bool withUsage)
    {
        string sse = (textOnFinish ? "" : Sse(Chunk(text: text)))
                     + Sse(Chunk(text: textOnFinish ? text : null, finishReason: "content_filter"))
                     + (withUsage ? Sse(UsageChunk()) : "") + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(text is null ? 1 : 2, updates);
        AssertTerminal(updates, withUsage);
        AssertFilteredResponse(updates.ToChatResponse(), text ?? "", withUsage);
        AssertFilteredResponse(updates.ToChatResponseWithRawRepresentation(), text ?? "", withUsage);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("partial")]
    public async Task NonStreaming_MapsFilterReasonWithEquivalentTextMetadataAndUsage(string text)
    {
        Queue<HttpResponseMessage> replies = new([
            ScriptedHttpHandler.JsonResponse(Completion(text, finishReason: "content_filter")),
            SseResponse(Sse(Chunk(text: text, finishReason: "content_filter"), UsageChunk()) + Done)
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);

        ChatResponse nonStreaming = await client.GetResponseAsync(Messages);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        foreach (ChatResponse response in new[] { nonStreaming, updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            AssertFilteredResponse(response, text);
        }

        Assert.HasCount(2, handler.Requests);
        Assert.IsEmpty(replies);
    }

    [TestMethod]
    [DataRow("{\"value\":42}")]
    [DataRow("{\"value\":")]
    [DataRow("")]
    public async Task MixedContent_PreservesReasoningAndGenuineRefusalWithoutPublishingBufferedTools(string arguments)
    {
        string tools = JsonSerializer.Serialize(new[]
        {
            new
            {
                index = 0, id = "call1", type = "function",
                function = new { name = "echo", arguments }
            }
        });
        string sse = Sse(Chunk(text: "before ", reasoning: "sec", refusal: "Cannot ", toolCalls: tools),
            Chunk(text: "after", reasoning: "ret", refusal: "assist.\r\n", finishReason: "content_filter"),
            UsageChunk()) + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(5, updates);
        AssertTerminal(updates, refusal: "Cannot assist.\r\n");
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            AssertFilteredResponse(response, "before after", refusal: "Cannot assist.\r\n");
            Assert.AreEqual("secret", response.Messages.Single().ReasoningText);
        }
    }

    [TestMethod]
    public async Task FilteredCompletion_WaitsForSuccessfulStreamExhaustionAndTrailingUsage()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "partial"), Chunk(finishReason: "content_filter")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        List<ChatResponseUpdate> updates = [];
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
            Assert.AreEqual("partial", stream.Current.Text);
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted, "The filter choice must not finish enumeration while the body remains open.");
            Assert.IsNull(updates.Single().FinishReason);
            Assert.IsEmpty(updates.Single().Contents.OfType<UsageContent>());

            body.Append(Sse(UsageChunk()));
            body.Complete();

            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
            AssertTerminal(updates);
            AssertFilteredResponse(updates.ToChatResponseWithRawRepresentation(), "partial");
            Assert.IsFalse(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.IsTrue(body.Disposed);
        }
        finally
        {
            body.Complete();
            if (pending is not null && !pending.IsCompleted)
            {
                await pending.WaitAsync(WaitTimeout);
            }
        }
    }

    [TestMethod]
    [DataRow("transport")]
    [DataRow("parsing")]
    [DataRow("cancellation")]
    [DataRow("disposal")]
    public async Task InterruptedAfterFilter_PreservesDeliveredTextWithoutSuccessfulFinalUpdate(string interruption)
    {
        using ControlledAnthropicSseStream body = new();

        // The second text update proves the filter choice was consumed before interruption or disposal.
        body.Append(Sse(Chunk(text: "partial"), Chunk(finishReason: "content_filter"),
            Chunk(text: " tail", refusal: "Cannot assist."), UsageChunk()));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        IOException transportFailure = new("transport interrupted");
        List<ChatResponseUpdate> updates = [];
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages,
                         cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            for (int i = 0; i < 2; i++)
            {
                Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
                updates.Add(stream.Current);
            }

            if (interruption != "disposal")
            {
                Task<bool> pending = stream.MoveNextAsync().AsTask();
                try
                {
                    await body.ReadPending.Task.WaitAsync(WaitTimeout);
                }
                finally
                {
                    if (interruption == "cancellation")
                    {
                        cancellation.Cancel();
                    }
                    else if (interruption == "parsing")
                    {
                        body.Append("data: {invalid\n\n");
                        body.Complete();
                    }
                    else
                    {
                        body.Fail(transportFailure);
                    }
                }

                if (interruption == "cancellation")
                {
                    await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(WaitTimeout));
                }
                else if (interruption == "parsing")
                {
                    await Assert.ThrowsAsync<JsonException>(() => pending.WaitAsync(WaitTimeout));
                }
                else
                {
                    Assert.AreSame(transportFailure, await Assert.ThrowsExactlyAsync<IOException>(() => pending.WaitAsync(WaitTimeout)));
                }
            }
        }

        CollectionAssert.AreEqual(new[] { "partial", " tail" }, updates.Select(update => update.Text).ToArray());
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    private static void AssertTerminal(List<ChatResponseUpdate> updates, bool withUsage = true, string? refusal = null)
    {
        Assert.HasCount(1, updates.Where(update => update.FinishReason is not null));
        ChatResponseUpdate terminal = updates.Last();
        Assert.AreEqual(ChatFinishReason.ContentFilter, terminal.FinishReason);
        Assert.AreEqual("", terminal.Text);
        Assert.HasCount(refusal is null ? 1 : 2, terminal.Contents);
        Assert.IsInstanceOfType<UsageContent>(terminal.Contents.Last());
        AssertUsage(terminal.Contents.OfType<UsageContent>().Single().Details, withUsage);
        Assert.IsEmpty(updates.SkipLast(1).SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.IsEmpty(updates.SkipLast(1).SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        foreach (ChatResponseUpdate update in updates)
        {
            Assert.AreEqual(ChatRole.Assistant, update.Role);
            Assert.AreEqual("chat1", update.ResponseId);
            Assert.AreEqual("test-model", update.ModelId);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), update.CreatedAt);
        }
    }

    private static void AssertFilteredResponse(ChatResponse response, string text, bool withUsage = true, string? refusal = null)
    {
        ChatMessage message = response.Messages.Single();
        Assert.AreEqual(text, response.Text);
        Assert.AreEqual(text, message.Text);
        Assert.AreEqual(ChatRole.Assistant, message.Role);
        Assert.AreEqual(ChatFinishReason.ContentFilter, response.FinishReason);
        Assert.AreEqual("chat1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        Assert.AreEqual(response.CreatedAt, message.CreatedAt);
        AssertUsage(response.Usage, withUsage);
        ErrorContent[] errors = message.Contents.OfType<ErrorContent>().ToArray();
        Assert.HasCount(refusal is null ? 0 : 1, errors);
        if (refusal is not null)
        {
            AssertRefusal(errors.Single(), refusal);
        }

        Assert.IsEmpty(message.Contents.OfType<FunctionCallContent>());
    }
}