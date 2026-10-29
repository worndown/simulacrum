using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Providers;

namespace Llama.Tests;

[TestClass]
public sealed class StreamingParserTests
{
    [TestMethod]
    [DataRow("llama", "", "User: Alice\nAssistant: Bob", "", "User: Alice\nAssistant: Bob")]
    [DataRow("qwen35", "", "\n<think>\nreason\n</think>\nanswer\n", "reason", "answer")]
    [DataRow("qwen35", "<think>\n", "reason\n</think>\nanswer", "reason", "answer")]
    [DataRow("qwen35", "<think>\n", "<think>reason</think>answer", "reason", "answer")]
    [DataRow("qwen35", "", "<THINK>reason</THINK>answer", "reason", "answer")]
    [DataRow("qwen35", "", "<think>\n \n</think>\nanswer\n", "", "answer")]
    [DataRow("qwen35", "", "<think>still thinking</thi", "still thinking</thi", "")]
    [DataRow("qwen35", "", "\nanswer\nwith lines\n", "", "answer\nwith lines")]
    [DataRow("gpt-oss", "<|start|>assistant<|channel|>analysis<|message|>", "reason<|end|><|start|>assistant<|channel|>final<|message|>answer", "reason", "answer")]
    [DataRow("gpt-oss", "<|start|>assistant", "<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>final<|message|>answer<|return|>", "reason", "answer")]
    [DataRow("gpt-oss", "", "<|channel|>final<|message|>answer", "", "answer")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|message|>answer<|end|>", "", "answer")]
    [DataRow("gpt-oss", "<|start|>assistant", "<|channel|>analysis", "", "")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|channel|>analysis<|message|> \n<|end|><|start|>assistant<|message|>answer", "", "answer")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|channel|>analysis<|message|>reason<|sta", "reason<|sta", "")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>", "reason", "")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|channel|>analysis<|message|>reason<|start|>ass", "reason", "")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>fin", "reason", "")]
    [DataRow("gpt-oss", "", "<|start|>", "", "<|start|>")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|channel|>commentary<|message|>text", "", "<|start|>assistant<|channel|>commentary<|message|>text")]
    [DataRow("gpt-oss", "", "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>commentary<|message|>text<|end|>", "reason", "<|start|>assistant<|channel|>commentary<|message|>text<|end|>")]
    [DataRow("qwen35", "<think>\n", "", "", "")]
    [DataRow("gpt-oss", "<|start|>assistant", "", "", "")]
    public void ContentIsIndependentOfChunkBoundaries(string architecture, string prefix, string raw, string expectedReasoning, string expectedText)
    {
        IModelInfo model = LlamaTestSupport.Model(architecture);
        ChatMessage nonStreaming = LlamaConverter.ResponseToChatMessage(raw, model, prefix);
        Assert.AreEqual(expectedReasoning, nonStreaming.ReasoningText);
        Assert.AreEqual(expectedText, nonStreaming.Text);
        for (int width = 1; width <= Math.Max(1, raw.Length); width++)
        {
            List<AIContent> contents = [];
            LlamaStreamingParser parser = new(model, prefix, contents.Add);
            for (int offset = 0; offset < raw.Length; offset += width)
                parser.Append(raw.Substring(offset, Math.Min(width, raw.Length - offset)));
            parser.Complete();
            ChatMessage message = new(ChatRole.Assistant, contents);
            Assert.AreEqual(expectedReasoning, message.ReasoningText, $"Chunk width {width}.");
            Assert.AreEqual(expectedText, message.Text, $"Chunk width {width}.");
        }
    }
}
