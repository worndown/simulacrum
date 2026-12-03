using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAICompletionsTestSupport;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
public sealed class OpenAICompletionsToolCallTests
{
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "look it up")];

    public static IEnumerable<object?[]> UnusableCalls()
    {
        foreach (string reason in new[] { "stop", "tool_calls" })
        {
            foreach (string? arguments in new string?[] { "", null, " \t\r\n ", "{bad}", "{\"city\":\"東京", "[]", "[{}]", "42", "true", "\"scalar\"" })
            {
                yield return [reason, "call1", "lookup", arguments];
            }

            foreach (string? missing in new string?[] { null, "", " \t" })
            {
                yield return [reason, missing, "lookup", "{}"];
                yield return [reason, "call1", missing, "{}"];
            }

            yield return [reason, null, null, null];
        }
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    public async Task ReportedReproduction_ForcedCallRetainsProviderFinishReasonAndTrailingUsage(string reason)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(ToolStream(reason));
        body.Complete();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        ChatOptions options = new()
        {
            Tools = [AIFunctionFactory.Create(() => "found", "lookup")],
            ToolMode = ChatToolMode.RequireSpecific("lookup")
        };
        Assert.IsInstanceOfType<RequiredChatToolMode>(options.ToolMode);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages, options), updates);

        FunctionCallContent call = updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>().Single();
        AssertCall(call, "call1", "lookup", "{}");
        Assert.HasCount(0, call.Arguments!);
        Assert.HasCount(1, updates.Where(update => update.FinishReason is not null).ToArray());
        ChatResponseUpdate terminal = updates.Last();
        Assert.AreSame(call, terminal.Contents[0]);
        Assert.IsInstanceOfType<UsageContent>(terminal.Contents[1]);
        AssertMetadata(terminal, reason);
        AssertUsage(((UsageContent)terminal.Contents[1]).Details);
        Assert.AreEqual("checking", string.Concat(updates.Select(update => update.Text)));
        Assert.AreEqual("thinking", string.Concat(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests.Single().Body!);
        JsonElement choice = request.RootElement.GetProperty("tool_choice");
        Assert.AreEqual("function", choice.GetProperty("type").GetString());
        Assert.AreEqual("lookup", choice.GetProperty("function").GetProperty("name").GetString());
        Assert.IsTrue(request.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        AssertAggregates(updates, reason, [call]);
    }

    [TestMethod]
    [DataRow("stop", "default")]
    [DataRow("stop", "auto")]
    [DataRow("stop", "none")]
    [DataRow("tool_calls", "default")]
    [DataRow("tool_calls", "auto")]
    [DataRow("tool_calls", "none")]
    public async Task FragmentedInterleavedCalls_PreserveFirstObservedOrderAndArgumentConversion(string reason, string mode)
    {
        string first = " \t{\"city\":\"東京 🧪\",\"n\":42,\"fraction\":1.25,\"yes\":true,\"missing\":null,\"nested\":{\"x\":1},\"array\":[1,\"二\"]}\r\n ";
        string sse = Sse(
            Chunk(reasoning: "think ", toolCalls: ToolFragment(7, arguments: first[..20])),
            Chunk(text: "one ", toolCalls: ToolFragment(2, "old-id", "old-name", "{")),
            Chunk(toolCalls: ToolFragment(7, name: "lookup")),
            Chunk(toolCalls: ToolFragment(2, "call2", "echo")),
            Chunk(toolCalls: ToolFragment(7, "call7", arguments: first[20..])),
            Chunk(reasoning: "more", text: "two", toolCalls: ToolFragment(2, arguments: "}"), finishReason: reason),
            Chunk(finishReason: reason), UsageChunk()) + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        ChatOptions? options = mode == "default"
            ? null
            : new ChatOptions
            {
                Tools = [AIFunctionFactory.Create(() => "found", "lookup"), AIFunctionFactory.Create(() => "echo", "echo")],
                ToolMode = mode == "none" ? ChatToolMode.None : ChatToolMode.Auto
            };
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages, options), updates);

        FunctionCallContent[] calls = updates.Last().Contents.OfType<FunctionCallContent>().ToArray();
        Assert.HasCount(2, calls);
        AssertCall(calls[0], "call7", "lookup", first);
        AssertCall(calls[1], "call2", "echo", "{}");
        IDictionary<string, object?> arguments = calls[0].Arguments!;
        Assert.AreEqual("東京 🧪", arguments["city"]);
        Assert.AreEqual(42d, arguments["n"]);
        Assert.AreEqual(1.25, arguments["fraction"]);
        Assert.AreEqual(true, arguments["yes"]);
        Assert.IsNull(arguments["missing"]);
        Assert.AreEqual(1, ((JsonElement)arguments["nested"]!).GetProperty("x").GetInt32());
        Assert.AreEqual("二", ((JsonElement)arguments["array"]!)[1].GetString());
        Assert.AreEqual("one two", string.Concat(updates.Select(update => update.Text)));
        Assert.AreEqual("think more", string.Concat(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.HasCount(1, updates.Where(update => update.FinishReason is not null).ToArray());
        Assert.IsEmpty(updates.Take(updates.Count - 1).SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        AssertAggregates(updates, reason, calls);
    }

    [TestMethod]
    public void Builder_SnapshotsTrackEveryIndexAndPreserveExactBytesAndNonNullMetadataUpdates()
    {
        StreamingToolCallsBuilder builder = new();
        byte[] bytes = Encoding.UTF8.GetBytes(" {\"city\":\"東京 🧪\"} ");

        // Split inside a multibyte UTF-8 character; the builder must join bytes before decoding.
        int split = Array.IndexOf(bytes, (byte)0xe6) + 1;
        builder.Append(OpenAIChatModelFactory.StreamingChatToolCallUpdate(index: 8, functionArgumentsUpdate: BinaryData.FromBytes(bytes.AsMemory(0, split))));
        builder.Append(OpenAIChatModelFactory.StreamingChatToolCallUpdate(index: 3));
        builder.Append(OpenAIChatModelFactory.StreamingChatToolCallUpdate(index: 8, toolCallId: "old", functionName: "old"));
        builder.Append(OpenAIChatModelFactory.StreamingChatToolCallUpdate(index: 8, toolCallId: "call8", functionName: "lookup"));
        builder.Append(OpenAIChatModelFactory.StreamingChatToolCallUpdate(index: 8, functionArgumentsUpdate: BinaryData.FromBytes(bytes.AsMemory(split))));
        builder.Append(OpenAIChatModelFactory.StreamingChatToolCallUpdate(index: 4, toolCallId: "", functionName: "", functionArgumentsUpdate: BinaryData.FromString("")));

        StreamingToolCallsBuilder.ToolCallSnapshot[] snapshots = builder.Build().ToArray();

        CollectionAssert.AreEqual(new[] { 8, 3, 4 }, snapshots.Select(snapshot => snapshot.Index).ToArray());
        Assert.AreEqual("call8", snapshots[0].CallId);
        Assert.AreEqual("lookup", snapshots[0].FunctionName);
        CollectionAssert.AreEqual(bytes, snapshots[0].FunctionArguments.ToArray());
        Assert.IsNull(snapshots[1].CallId);
        Assert.IsNull(snapshots[1].FunctionName);
        Assert.IsEmpty(snapshots[1].FunctionArguments.ToArray());
        Assert.AreEqual("", snapshots[2].CallId);
        Assert.AreEqual("", snapshots[2].FunctionName);
        Assert.IsEmpty(snapshots[2].FunctionArguments.ToArray());
        builder.Append(OpenAIChatModelFactory.StreamingChatToolCallUpdate(index: 8, functionArgumentsUpdate: BinaryData.FromString("\n")));
        CollectionAssert.AreEqual(bytes, snapshots[0].FunctionArguments.ToArray());
        CollectionAssert.AreEqual(bytes.Concat(new byte[] { 10 }).ToArray(), builder.Build()[0].FunctionArguments.ToArray());
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    public async Task LiteralJsonNull_RetainsCompatibility(string reason)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(ToolStream(reason, " \tnull\r\n"))));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        FunctionCallContent call = updates.Last().Contents.OfType<FunctionCallContent>().Single();
        AssertCall(call, "call1", "lookup", " \tnull\r\n");
        Assert.IsNull(call.Arguments);
        AssertAggregates(updates, reason, [call]);
    }

    [TestMethod]
    [DataRow("stop", false)]
    [DataRow("stop", true)]
    [DataRow("tool_calls", false)]
    [DataRow("tool_calls", true)]
    public async Task NoCallsOrMissingUsage_StillProduceOneTerminalUpdate(string reason, bool withCall)
    {
        string sse = Sse(Chunk(text: "marker", toolCalls: withCall ? ToolFragment(id: "call1", name: "lookup", arguments: "{}") : null),
            Chunk(finishReason: reason), Chunk(finishReason: reason)) + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        Assert.HasCount(2, updates);
        AssertMetadata(updates.Last(), reason);
        FunctionCallContent[] calls = updates.Last().Contents.OfType<FunctionCallContent>().ToArray();
        Assert.HasCount(withCall ? 1 : 0, calls);
        AssertUsage(updates.Last().Contents.OfType<UsageContent>().Single().Details, false);
        AssertAggregates(updates, reason, calls, false);
    }

    [TestMethod]
    [DynamicData(nameof(UnusableCalls))]
    public async Task UnusableCall_RetainsExactDiagnosticWithoutBecomingExecutable(string reason, string? id, string? name, string? arguments)
    {
        string sse = Sse(Chunk(text: "marker", reasoning: "thinking", toolCalls: ToolFragment(5, id, name, arguments)),
            Chunk(finishReason: reason), UsageChunk()) + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];

        await Collect(client.GetStreamingResponseAsync(Messages), updates);

        ErrorContent error = updates.Last().Contents.OfType<ErrorContent>().Single();
        AssertDiagnostic(error, 5, id, name, arguments ?? "");
        Assert.AreSame(error, updates.Last().Contents[0]);
        Assert.AreEqual("marker", string.Concat(updates.Select(update => update.Text)));
        AssertMetadata(updates.Last(), reason);
        AssertAggregates(updates, reason, []);
        AssertRetainedDiagnostics(updates, [error]);
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    public async Task UnusableCall_DoesNotDiscardValidSiblingsRefusalOrUsage(string reason)
    {
        string unusable = " \t{\"city\":\"東京 🧪";
        string sse = Sse(Chunk(toolCalls: ToolFragment(9, "call9", "lookup", "{}")),
            Chunk(toolCalls: ToolFragment(1, "bad", "lookup", unusable)),
            Chunk(toolCalls: ToolFragment(4, "call4", "echo", "{\"value\":true}")),
            Chunk(refusal: "Cannot assist.", text: "marker", finishReason: reason), UsageChunk()) + Done;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        IList<AIContent> contents = updates.Last().Contents;
        Assert.HasCount(5, contents);
        AssertCall((FunctionCallContent)contents[0], "call9", "lookup", "{}");
        AssertDiagnostic((ErrorContent)contents[1], 1, "bad", "lookup", unusable);
        AssertCall((FunctionCallContent)contents[2], "call4", "echo", "{\"value\":true}");
        AssertRefusal((ErrorContent)contents[3], "Cannot assist.");
        AssertUsage(((UsageContent)contents[4]).Details);
        AssertAggregates(updates, reason, [(FunctionCallContent)contents[0], (FunctionCallContent)contents[2]]);
        AssertRetainedDiagnostics(updates, [(ErrorContent)contents[1], (ErrorContent)contents[3]]);
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("tool_calls")]
    public async Task Finalization_WaitsForSuccessfulExhaustionAndTrailingUsage(string reason)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(text: "marker", toolCalls: ToolFragment(id: "call1", name: "lookup", arguments: "{")),
            Chunk(finishReason: reason, toolCalls: ToolFragment(arguments: "}"))));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        Task<bool>? pending = null;
        List<ChatResponseUpdate> updates = [];
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
            Assert.AreEqual("marker", stream.Current.Text);
            pending = stream.MoveNextAsync().AsTask();
            await body.ReadPending.Task.WaitAsync(WaitTimeout);
            Assert.IsFalse(pending.IsCompleted);
            Assert.IsNull(updates.Single().FinishReason);
            Assert.IsEmpty(updates.Single().Contents.OfType<FunctionCallContent>());
            body.Append(Sse(UsageChunk()));
            body.Complete();
            Assert.IsTrue(await pending.WaitAsync(WaitTimeout));
            updates.Add(stream.Current);
            FunctionCallContent call = stream.Current.Contents.OfType<FunctionCallContent>().Single();
            AssertCall(call, "call1", "lookup", "{}");
            AssertMetadata(stream.Current, reason);
            AssertUsage(stream.Current.Contents.OfType<UsageContent>().Single().Details);
            Assert.IsFalse(await stream.MoveNextAsync().AsTask().WaitAsync(WaitTimeout));
            Assert.IsTrue(body.Disposed);
            AssertAggregates(updates, reason, [call]);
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
    [DataRow("stop", "transport")]
    [DataRow("stop", "malformed")]
    [DataRow("stop", "cancellation")]
    [DataRow("stop", "disposal")]
    [DataRow("tool_calls", "transport")]
    [DataRow("tool_calls", "malformed")]
    [DataRow("tool_calls", "cancellation")]
    [DataRow("tool_calls", "disposal")]
    public async Task InterruptedStream_PreservesDeliveredContentAndEmitsNoFinalCalls(string reason, string interruption)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Chunk(reasoning: "thinking", text: "marker", toolCalls: ToolFragment(id: "call1", name: "lookup", arguments: "{}")),
            Chunk(finishReason: reason)));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(StreamResponse(body)));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        using CancellationTokenSource cancellation = new();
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
                    else if (interruption == "transport")
                    {
                        body.Fail(new IOException("transport interrupted"));
                    }
                    else
                    {
                        body.Append("data: {broken JSON}\n\n");
                        body.Complete();
                    }
                }

                if (interruption == "cancellation")
                {
                    await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(WaitTimeout));
                }
                else if (interruption == "transport")
                {
                    await Assert.ThrowsExactlyAsync<IOException>(() => pending.WaitAsync(WaitTimeout));
                }
                else
                {
                    await Assert.ThrowsAsync<JsonException>(() => pending.WaitAsync(WaitTimeout));
                }
            }
        }

        Assert.HasCount(2, updates);
        Assert.AreEqual("marker", string.Concat(updates.Select(update => update.Text)));
        Assert.AreEqual("thinking", updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Single().Text);
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        StreamingFunctionCallAccumulator accumulator = new();
        updates.ForEach(accumulator.Add);
        Assert.IsEmpty(accumulator.Calls);
        Assert.IsTrue(body.Disposed);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("length")]
    [DataRow("content_filter")]
    public async Task IneligibleFinishReason_DoesNotPublishBufferedCalls(string reason)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(ToolStream(reason))));
        using HttpClient http = new(handler);
        using OpenAICompletionsChatClient client = Client(http);
        List<ChatResponseUpdate> updates = [];
        await Collect(client.GetStreamingResponseAsync(Messages), updates);
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual(reason == "length" ? ChatFinishReason.Length : ChatFinishReason.ContentFilter, response.FinishReason);
        Assert.AreEqual("checking", response.Text);
        Assert.IsEmpty(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>());
        AssertUsage(response.Usage);
    }

    private static void AssertRetainedDiagnostics(List<ChatResponseUpdate> updates, ErrorContent[] expected)
    {
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            CollectionAssert.AreEqual(expected, response.Messages.SelectMany(message => message.Contents).OfType<ErrorContent>().ToArray());
        }
    }

    private static void AssertMetadata(ChatResponseUpdate update, string reason)
    {
        Assert.AreEqual(reason == "stop" ? ChatFinishReason.Stop : ChatFinishReason.ToolCalls, update.FinishReason);
        Assert.AreEqual(ChatRole.Assistant, update.Role);
        Assert.AreEqual("chat1", update.ResponseId);
        Assert.AreEqual("test-model", update.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), update.CreatedAt);
    }

    private static void AssertCall(FunctionCallContent call, string id, string name, string arguments)
    {
        Assert.AreEqual(id, call.CallId);
        Assert.AreEqual(name, call.Name);
        Assert.IsFalse(call.InformationalOnly);
        Assert.IsNull(call.Exception);
        Assert.IsInstanceOfType<ChatToolCall>(call.RawRepresentation);
        ChatToolCall native = (ChatToolCall)call.RawRepresentation;
        Assert.AreEqual(id, native.Id);
        Assert.AreEqual(name, native.FunctionName);
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(arguments), native.FunctionArguments.ToArray());
    }

    private static void AssertAggregates(List<ChatResponseUpdate> updates, string reason, FunctionCallContent[] expected, bool withUsage = true)
    {
        StreamingFunctionCallAccumulator accumulator = new();
        foreach (ChatResponseUpdate update in updates)
        {
            accumulator.Add(update);
        }

        CollectionAssert.AreEqual(expected, accumulator.Calls.ToArray());
        foreach (ChatResponse response in new[] { updates.ToChatResponse(), updates.ToChatResponseWithRawRepresentation() })
        {
            CollectionAssert.AreEqual(expected, response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray());
            Assert.AreEqual(reason == "stop" ? ChatFinishReason.Stop : ChatFinishReason.ToolCalls, response.FinishReason);
            Assert.AreEqual("chat1", response.ResponseId);
            Assert.AreEqual("test-model", response.ModelId);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
            AssertUsage(response.Usage, withUsage);
        }
    }
}