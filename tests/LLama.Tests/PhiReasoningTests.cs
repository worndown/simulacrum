using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class PhiReasoningTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task Client_SeparatesReasoningAndAnswer(bool streaming, bool promptSuppliesOpeningTag)
    {
        const string reasoning = "Reasoning text goes here";
        const string answer = "The final response is here.";
        ScriptedToken[] opening = promptSuppliesOpeningTag ? [] : [new ScriptedToken("<th"), new ScriptedToken("ink>")];
        ScriptedBackend backend = new()
        {
            AssistantPrefix = promptSuppliesOpeningTag ? "<|assistant|>\n<think>\n" : "<|assistant|>\n",
            Tokens = [.. opening, new ScriptedToken("Reasoning text"), new ScriptedToken(" goes here"), new ScriptedToken("</th"), new ScriptedToken("ink>The final "), new ScriptedToken("response is here."), new ScriptedToken("", true)]
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model("phi3"), 4096, _ => backend);
        ChatResponse response;
        if (streaming)
        {
            List<ChatResponseUpdate> updates = [];
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]))
            {
                updates.Add(update);
            }

            AIContent[] deltas = updates.SelectMany(update => update.Contents).Where(content => content is not UsageContent).ToArray();
            int firstAnswer = Array.FindIndex(deltas, content => content is TextContent);
            Assert.IsGreaterThan(0, firstAnswer);
            Assert.IsTrue(deltas.Take(firstAnswer).All(content => content is TextReasoningContent));
            Assert.IsTrue(deltas.Skip(firstAnswer).All(content => content is TextContent));
            Assert.AreEqual(reasoning, string.Concat(deltas.OfType<TextReasoningContent>().Select(content => content.Text)));
            Assert.AreEqual(answer, string.Concat(deltas.OfType<TextContent>().Select(content => content.Text)));
            response = updates.ToChatResponseWithRawRepresentation();
            Assert.AreEqual(response.Messages[0].RawRepresentation, updates[^1].RawRepresentation);
            Assert.AreEqual(response.Messages[0].RawRepresentation, updates[^1].AdditionalProperties![LlamaConverter.RawResponseProperty]);
        }
        else
        {
            response = await LlamaTestSupport.GetResponseAsync(client, streaming: false);
        }

        Assert.HasCount(1, response.Messages);
        ChatMessage message = response.Messages[0];
        Assert.HasCount(2, message.Contents);
        Assert.IsInstanceOfType<TextReasoningContent>(message.Contents[0]);
        Assert.IsInstanceOfType<TextContent>(message.Contents[1]);
        Assert.AreEqual(reasoning, message.ReasoningText);
        Assert.AreEqual(answer, message.Text);
        Assert.AreEqual((promptSuppliesOpeningTag ? "<think>\n" : "<think>") + reasoning + "</think>" + answer, message.RawRepresentation);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OutputLimit_FlushesIncompleteClosingTagAsReasoning(bool streaming)
    {
        ScriptedBackend backend = new()
        {
            Tokens = [new ScriptedToken("<th"), new ScriptedToken("ink>"), new ScriptedToken("still thinking"), new ScriptedToken("</thi"), new ScriptedToken("nk>answer")]
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model("phi3"), 4096, _ => backend);
        ChatMessage[] messages = [new(ChatRole.User, "question")];
        ChatOptions options = new() { MaxOutputTokens = 4 };
        ChatResponse response;
        if (streaming)
        {
            List<ChatResponseUpdate> updates = [];
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, options))
            {
                updates.Add(update);
            }

            response = updates.ToChatResponseWithRawRepresentation();
        }
        else
        {
            response = await client.GetResponseAsync(messages, options);
        }

        Assert.HasCount(1, response.Messages);
        ChatMessage message = response.Messages[0];
        Assert.HasCount(2, message.Contents);
        Assert.IsInstanceOfType<TextReasoningContent>(message.Contents[0]);
        Assert.IsInstanceOfType<TextContent>(message.Contents[1]);
        Assert.AreEqual("still thinking</thi", message.ReasoningText);
        Assert.AreEqual(string.Empty, message.Text);
        Assert.AreEqual("<think>still thinking</thi", message.RawRepresentation);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual(4L, response.Usage!.OutputTokenCount);
    }
}