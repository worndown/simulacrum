using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class GenericFunctionStreamingTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BufferedResponses_MatchNonStreamingContentUsageAndIds(bool calls)
    {
        string raw = calls ? GenericFunctionTests.Envelope("{\"city\":\"café 😀 \\\"quoted\\\"\"}") : """{"kind":"answer","text":"café 😀 \"quoted\""}""";
        ScriptedBackend[] backends = Enumerable.Range(0, 2).Select(_ => new ScriptedBackend
        {
            Tokens = [new ScriptedToken(raw[..8]), new ScriptedToken(raw[8..]), new ScriptedToken("", true)]
        }).ToArray();
        int next = 0;
        using LLamaChatClient client = new(GenericFunctionTests.Model(), 4096, _ => backends[next++]);
        ChatOptions options = new() { Tools = [GenericFunctionTests.Function()] };
        ChatMessage[] history = [new(ChatRole.User, "question")];
        ChatResponse expected = await client.GetResponseAsync(history, options);
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(history, options))
        {
            Assert.AreEqual(3, backends[1].Samples, "Generic envelopes must be fully generated and validated before publication.");
            updates.Add(update);
        }

        ChatResponse actual = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual(expected.Text, actual.Text);
        Assert.AreEqual(expected.FinishReason, actual.FinishReason);
        Assert.AreEqual(expected.Usage!.InputTokenCount, actual.Usage!.InputTokenCount);
        Assert.AreEqual(expected.Usage.OutputTokenCount, actual.Usage.OutputTokenCount);
        Assert.AreEqual(expected.Messages[0].RawRepresentation, actual.Messages[0].RawRepresentation);
        if (calls)
        {
            FunctionCallContent expectedCall = expected.Messages[0].Contents.OfType<FunctionCallContent>().Single();
            FunctionCallContent call = actual.Messages[0].Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual(expectedCall.Name, call.Name);
            Assert.AreEqual(expectedCall.Arguments!["city"], call.Arguments!["city"]);
            Assert.AreEqual(actual.ResponseId + ":0", call.CallId);
            Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        }
    }

    [TestMethod]
    public async Task InvalidSecondCall_PublishesNoPartialCallOrProtocolText()
    {
        string raw = """{"kind":"tool_calls","calls":[{"name":"weather","arguments":{"city":"Seattle"}},{"name":"weather","arguments":{"city":1}}]}""";
        ScriptedBackend backend = new() { Tokens = [new ScriptedToken(raw[..70]), new ScriptedToken(raw[70..]), new ScriptedToken("", true)] };
        using LLamaChatClient client = new(GenericFunctionTests.Model(), 4096, _ => backend);
        List<ChatResponseUpdate> updates = [];
        await Assert.ThrowsExactlyAsync<SimulacrumChatException>(async () =>
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")], new ChatOptions { Tools = [GenericFunctionTests.Function()] }))
            {
                updates.Add(update);
            }
        });
        Assert.IsEmpty(updates);
        Assert.IsTrue(backend.Disposed);
    }

    [TestMethod]
    public async Task StreamingConversation_ExposesManualCallAndReplaysResult()
    {
        int invoked = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            invoked++;
            return city;
        }, "weather");
        Queue<ScriptedBackend> backends = new([
            GenericFunctionTests.Backend(GenericFunctionTests.Envelope("{\"city\":\"Seattle\"}")),
            GenericFunctionTests.Backend("""{"kind":"answer","text":"done"}""")
        ]);
        using LLamaChatClient client = new(GenericFunctionTests.Model(), 4096, _ => backends.Dequeue());
        Conversation conversation = new(client);
        ChatOptions options = new() { Tools = [function] };
        await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "question"), options))
        {
        }

        FunctionCallContent call = conversation.Messages[^1].Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual(0, invoked);
        object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
        await foreach (ChatResponseUpdate _ in conversation.CompleteStreamingAsync(FunctionReplayTests.Result(result, call.CallId), options))
        {
        }

        Assert.AreEqual("done", conversation.Messages[^1].Text);
        Assert.AreEqual(1, invoked);
    }
}