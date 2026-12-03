using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenAICompletionsRefusalTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "question")];

    public static IEnumerable<object[]> ExactRefusalCases()
    {
        (string Name, string?[] Fragments, string Expected)[] cases =
        [
            ("single", ["Cannot assist."], "Cannot assist."),
            ("multiple", ["Cannot ", "assist."], "Cannot assist."),
            ("whitespace", [" ", "\t", "\r\n", "  "], " \t\r\n  "),
            ("unicode", ["  Не могу ", "помочь 🧪", "e\u0301\t\r\n  "], "  Не могу помочь 🧪e\u0301\t\r\n  "),
            ("repeated", ["same", "same", "same"], "samesamesame"),
            ("null and empty", [null, "", "Cannot ", null, "", "assist."], "Cannot assist."),
            ("only null", [null, null], ""),
            ("only empty", ["", ""], ""),
            ("null and empty only", [null, "", null, ""], "")
        ];
        foreach ((string Name, string?[] Fragments, string Expected) scenario in cases)
        {
            yield return [scenario.Name, scenario.Fragments, scenario.Expected, false];
            yield return [scenario.Name, scenario.Fragments, scenario.Expected, true];
        }
    }

    [TestMethod]
    public async Task ReportedReproduction_CombinesRefusalFragmentsWithNullOrdinaryContent()
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(RefusalStream(null, "Cannot ", "assist."))));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(1, updates);
        ErrorContent[] errors = updates.Single().Contents.OfType<ErrorContent>().ToArray();
        Assert.HasCount(1, errors);
        AssertRefusal(errors.Single(), "Cannot assist.");
        Assert.AreEqual(ChatFinishReason.Stop, updates.Single().FinishReason);
        Assert.AreEqual(string.Empty, updates.Single().Text);
    }

    [TestMethod]
    [DynamicData(nameof(ExactRefusalCases))]
    public async Task Streaming_PreservesExactFragmentsIncludingFinishChunk(string scenario, string?[] fragments,
        string expected, bool lastFragmentOnFinishChunk)
    {
        string sse = lastFragmentOnFinishChunk
            ? Sse([
                .. fragments.SkipLast(1).Select(fragment => Chunk(refusal: fragment)),
                Chunk(refusal: fragments[^1], finishReason: "stop"), UsageChunk()
            ]) + Done
            : RefusalStream(null, fragments);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        Assert.HasCount(1, updates, scenario);
        ErrorContent[] errors = updates.Single().Contents.OfType<ErrorContent>().ToArray();
        Assert.HasCount(expected.Length == 0 ? 0 : 1, errors, scenario);
        if (expected.Length > 0)
        {
            AssertRefusal(errors.Single(), expected);
        }

        Assert.IsInstanceOfType<UsageContent>(updates.Single().Contents.Last());
        Assert.AreEqual(ChatFinishReason.Stop, updates.Single().FinishReason);
    }

    [TestMethod]
    public async Task MixedContent_PreservesTextReasoningMetadataAndUsageAfterFinishChunk()
    {
        string sse = Sse(Chunk(refusal: "Cannot ", text: "before ", reasoning: "sec"),
            Chunk(refusal: "assist.", text: "after", reasoning: "ret"),
            Chunk(refusal: "\r\n", finishReason: "stop"), Chunk(refusal: " tail", text: " late"), UsageChunk()) + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        CollectionAssert.AreEqual(new[] { "sec", "ret" }, updates.SelectMany(update => update.Contents)
            .OfType<TextReasoningContent>().Select(content => content.Text).ToArray());
        CollectionAssert.AreEqual(new[] { "before ", "after", " late" }, updates.SelectMany(update => update.Contents)
            .OfType<TextContent>().Select(content => content.Text).ToArray());
        ChatResponseUpdate terminal = updates.Last();
        Assert.HasCount(2, terminal.Contents);
        AssertRefusal((ErrorContent)terminal.Contents[0], "Cannot assist.\r\n tail");
        Assert.IsInstanceOfType<UsageContent>(terminal.Contents[1]);
        Assert.IsTrue(updates.SkipLast(1).All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SkipLast(1).SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SkipLast(1).SelectMany(update => update.Contents).OfType<UsageContent>());
        foreach (ChatResponseUpdate update in updates)
        {
            Assert.AreEqual(ChatRole.Assistant, update.Role);
            Assert.AreEqual("chat1", update.ResponseId);
            Assert.AreEqual("test-model", update.ModelId);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), update.CreatedAt);
        }

        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            ChatMessage message = response.Messages.Single();
            Assert.AreEqual("before after late", message.Text);
            Assert.AreEqual("secret", message.ReasoningText);
            AssertRefusal(message.Contents.OfType<ErrorContent>().Single(), "Cannot assist.\r\n tail");
            Assert.AreEqual(ChatRole.Assistant, message.Role);
            Assert.IsNull(message.MessageId);
            Assert.AreEqual("chat1", response.ResponseId);
            Assert.AreEqual("test-model", response.ModelId);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
            Assert.AreEqual(response.CreatedAt, message.CreatedAt);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.AreEqual(10L, response.Usage!.InputTokenCount);
            Assert.AreEqual(2L, response.Usage.OutputTokenCount);
            Assert.AreEqual(12L, response.Usage.TotalTokenCount);
            Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
            Assert.AreEqual(1L, response.Usage.ReasoningTokenCount);
        }
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("length")]
    [DataRow("tool_calls")]
    [DataRow("content_filter")]
    public async Task Refusal_SupplementsExistingTerminalContentAndFinishReason(string finishReason)
    {
        string sse = Sse(Chunk(refusal: "Cannot ", text: "partial"),
            Chunk(refusal: "assist.", finishReason: finishReason, toolCalls: finishReason == "tool_calls" ? ToolCall : null),
            UsageChunk()) + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        ChatResponseUpdate terminal = updates.Last();
        AssertRefusal((ErrorContent)terminal.Contents[^2], "Cannot assist.");
        Assert.IsInstanceOfType<UsageContent>(terminal.Contents[^1]);
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            Assert.AreEqual("partial", response.Text);
            Assert.AreEqual(new ChatFinishReason(finishReason), response.FinishReason);
            ChatMessage message = response.Messages.Single();
            AssertRefusal(message.Contents.OfType<ErrorContent>().Single(error => error.ErrorCode == "Refusal"), "Cannot assist.");
            ErrorContent[] otherErrors = message.Contents.OfType<ErrorContent>().Where(error => error.ErrorCode != "Refusal").ToArray();
            Assert.HasCount(finishReason == "length" ? 1 : 0, otherErrors);
            if (finishReason == "length")
            {
                Assert.AreEqual("Token limit exceeded.", otherErrors.Single().Message);
            }

            FunctionCallContent[] calls = message.Contents.OfType<FunctionCallContent>().ToArray();
            Assert.HasCount(finishReason == "tool_calls" ? 1 : 0, calls);
            if (finishReason == "tool_calls")
            {
                Assert.AreEqual("call1", calls.Single().CallId);
                Assert.AreEqual("echo", calls.Single().Name);
                Assert.AreEqual("42", calls.Single().Arguments!["value"]!.ToString());
                Assert.IsNotNull(calls.Single().RawRepresentation);
            }

            Assert.AreEqual(12L, response.Usage!.TotalTokenCount);
        }
    }

    [TestMethod]
    public async Task Refusal_RemainsBufferedWhileBodyIsOpenAfterFinishChunk()
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(refusal: "Cannot ", text: "marker"), Chunk(refusal: "assist.", finishReason: "stop")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        Task<bool>? pending = null;
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.AreEqual("marker", stream.Current.Text);
            Assert.IsEmpty(stream.Current.Contents.OfType<ErrorContent>());
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted, "The refusal must wait for successful stream exhaustion.");

            body.Append(Sse(UsageChunk()));
            body.Complete();

            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            AssertRefusal((ErrorContent)stream.Current.Contents[0], "Cannot assist.");
            Assert.AreEqual(ChatFinishReason.Stop, stream.Current.FinishReason);
            Assert.AreEqual(12L, ((UsageContent)stream.Current.Contents[1]).Details.TotalTokenCount);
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
    [DataRow("cancellation")]
    [DataRow("disposal")]
    public async Task InterruptedStream_DoesNotFabricateFinalRefusal(string interruption)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(refusal: "Cannot "), Chunk(refusal: "assist.", text: "marker", finishReason: "stop")));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
        List<ChatResponseUpdate> updates = [];
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages,
                         cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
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
                    else
                    {
                        body.Fail(new IOException("transport interrupted"));
                    }
                }

                if (interruption == "cancellation")
                {
                    await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(WaitTimeout));
                }
                else
                {
                    await Assert.ThrowsExactlyAsync<IOException>(() => pending.WaitAsync(WaitTimeout));
                }
            }
        }

        Assert.HasCount(1, updates);
        Assert.AreEqual("marker", updates.Single().Text);
        Assert.IsNull(updates.Single().FinishReason);
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }
}