using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class StreamingParserTests
{
    public static IEnumerable<object[]> CompletedResponseCases()
    {
        yield return
        [
            "llama", "", "User: Alice\nAssistant: Bob", "User: Alice\nAssistant: Bob",
            new AIContent[] { new TextContent("User: Alice\nAssistant: Bob") }
        ];
        const string literalTags = "<think>reason</think>answer";
        yield return
        [
            "llama", "", literalTags, literalTags,
            new AIContent[] { new TextContent(literalTags) }
        ];
        yield return
        [
            "gpt-oss", "<|start|>assistant", "", "",
            new AIContent[] { new TextContent("") }
        ];
        foreach (string architecture in new[] { "qwen35", "phi3", "PHI3", "phi4" })
        {
            yield return
            [
                architecture, "<think>\n", "", "",
                new AIContent[] { new TextContent("") }
            ];
            const string sample = "<think>Reasoning text goes here</think>The final response is here.";
            yield return
            [
                architecture, "", sample, sample,
                new AIContent[] { new TextReasoningContent("Reasoning text goes here"), new TextContent("The final response is here.") }
            ];
            yield return
            [
                architecture, "<think>\n", "reason\n</think>\nanswer\n", "<think>\nreason\n</think>\nanswer\n",
                new AIContent[] { new TextReasoningContent("reason"), new TextContent("answer") }
            ];
            yield return
            [
                architecture, "<think>\n", literalTags, literalTags,
                new AIContent[] { new TextReasoningContent("reason"), new TextContent("answer") }
            ];
            yield return
            [
                architecture, "<THINK>\n", "reason</think>answer", "<think>\nreason</think>answer",
                new AIContent[] { new TextReasoningContent("reason"), new TextContent("answer") }
            ];
            yield return
            [
                architecture, "<think>\n", "<THINK>reason</THINK>answer", "<THINK>reason</THINK>answer",
                new AIContent[] { new TextReasoningContent("reason"), new TextContent("answer") }
            ];
            yield return
            [
                architecture, "", "\r\n<think>\nreason\n</think>\nanswer\n", "\r\n<think>\nreason\n</think>\nanswer\n",
                new AIContent[] { new TextReasoningContent("reason"), new TextContent("answer") }
            ];
            yield return
            [
                architecture, "", "<think>\n \n</think>\nanswer\n", "<think>\n \n</think>\nanswer\n",
                new AIContent[] { new TextContent("answer") }
            ];
            yield return
            [
                architecture, "", "<think>\n \n</think>\n", "<think>\n \n</think>\n",
                new AIContent[] { new TextContent("") }
            ];
            yield return
            [
                architecture, "", "<think>reason</thi\n", "<think>reason</thi\n",
                new AIContent[] { new TextReasoningContent("reason</thi"), new TextContent("") }
            ];
            yield return
            [
                architecture, "", "<think>still thinking", "<think>still thinking",
                new AIContent[] { new TextReasoningContent("still thinking"), new TextContent("") }
            ];
            yield return
            [
                architecture, "", "\nanswer\nwith lines\n", "\nanswer\nwith lines\n",
                new AIContent[] { new TextContent("answer\nwith lines") }
            ];
        }

        const string analysisFrames = "<|start|>assistant<|channel|>analysis<|message|>first<|end|><|start|>assistant<|channel|>analysis<|message|>second<|end|>";
        yield return
        [
            "gpt-oss", "", analysisFrames, analysisFrames,
            new AIContent[] { new TextReasoningContent("first"), new TextReasoningContent("second"), new TextContent("") }
        ];
        const string answerFrames = "<|start|>assistant<|channel|>final<|message|><|end|><|start|>assistant<|message|>answer<|end|><|start|>assistant<|channel|>final<|message|><|return|>";
        yield return
        [
            "gpt-oss", "", answerFrames, answerFrames,
            new AIContent[] { new TextContent(""), new TextContent("answer"), new TextContent("") }
        ];
        const string blankAnalysis = "<|start|>assistant<|channel|>analysis<|message|> \n<|end|><|start|>assistant<|message|><|return|>";
        yield return
        [
            "gpt-oss", "", blankAnalysis, blankAnalysis,
            new AIContent[] { new TextContent("") }
        ];
        const string prefix = "<|start|>assistant<|channel|>analysis<|message|>";
        yield return
        [
            "gpt-oss", prefix, "reason<|sta", prefix + "reason<|sta",
            new AIContent[] { new TextReasoningContent("reason<|sta"), new TextContent("") }
        ];
        const string unsupported = "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>commentary<|message|>text<|end|>";
        yield return
        [
            "gpt-oss", "", unsupported, unsupported,
            new AIContent[] { new TextReasoningContent("reason"), new TextContent("<|start|>assistant<|channel|>commentary<|message|>text<|end|>") }
        ];
        yield return
        [
            "gpt-oss", "<|start|>assistant", "<|channel|>analysis", "<|start|>assistant<|channel|>analysis",
            new AIContent[] { new TextContent("") }
        ];
        const string truncated = "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>ass";
        yield return
        [
            "gpt-oss", "", truncated, truncated,
            new AIContent[] { new TextReasoningContent("reason"), new TextContent("") }
        ];
        yield return
        [
            "gpt-oss", "", "<|start|>", "<|start|>",
            new AIContent[] { new TextContent("<|start|>") }
        ];
    }

    [TestMethod]
    [DynamicData(nameof(CompletedResponseCases))]
    public void CompletedResponses_PreserveContentEntriesAndRawFraming(
        string architecture, string prefix, string generated, string expectedRaw, AIContent[] expectedContents)
    {
        IModelInfo model = LlamaTestSupport.Model(architecture);
        ChatMessage message = LlamaConverter.ResponseToChatMessage(generated, model, prefix);
        Assert.AreEqual(expectedRaw, message.RawRepresentation);
        Assert.AreEqual(expectedRaw, LlamaConverter.NormalizeRawResponse(generated, model, prefix));
        AssertContents(expectedContents, message.Contents);

        ChatMessage expected = new(ChatRole.Assistant, expectedContents.ToList());
        for (int width = 1; width <= Math.Max(1, generated.Length); width++)
        {
            List<AIContent> deltas = [];
            LlamaResponseParser parser = new(model, prefix, deltas.Add);
            for (int offset = 0; offset < generated.Length; offset += width)
            {
                parser.Append(generated.Substring(offset, Math.Min(width, generated.Length - offset)));
            }

            parser.Complete();
            ChatMessage streamed = new(ChatRole.Assistant, deltas);
            Assert.AreEqual(expected.Text, streamed.Text, $"Chunk width {width}.");
            Assert.AreEqual(expected.ReasoningText, streamed.ReasoningText, $"Chunk width {width}.");
        }
    }

    [TestMethod]
    [DataRow("qwen35", "", "<think>reason</thi", "</thi")]
    [DataRow("phi3", "", "<think>reason</thi", "</thi")]
    [DataRow("gpt-oss", "<|start|>assistant<|channel|>analysis<|message|>", "reason<|sta", "<|sta")]
    public void SectionCompletion_FollowsBufferedMarkerFlush(string architecture, string prefix, string generated, string heldSuffix)
    {
        List<(string Kind, string? Text)> events = [];
        LlamaResponseParser parser = new(LlamaTestSupport.Model(architecture), prefix,
            content => events.Add((content is TextReasoningContent ? "reasoning" : "text", ContentText(content))),
            isReasoning => events.Add((isReasoning ? "end reasoning" : "end text", null)));
        parser.Append(generated);
        parser.Complete();
        CollectionAssert.AreEqual(new (string Kind, string? Text)[]
        {
            ("reasoning", "reason"), ("reasoning", heldSuffix), ("end reasoning", null), ("text", "")
        }, events.ToArray());
    }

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
    public void Content_IsIndependentOfChunkBoundaries(string architecture, string prefix, string raw, string expectedReasoning, string expectedText)
    {
        IModelInfo model = LlamaTestSupport.Model(architecture);
        ChatMessage nonStreaming = LlamaConverter.ResponseToChatMessage(raw, model, prefix);
        Assert.AreEqual(expectedReasoning, nonStreaming.ReasoningText);
        Assert.AreEqual(expectedText, nonStreaming.Text);
        for (int width = 1; width <= Math.Max(1, raw.Length); width++)
        {
            List<AIContent> contents = [];
            LlamaResponseParser parser = new(model, prefix, contents.Add);
            for (int offset = 0; offset < raw.Length; offset += width)
            {
                parser.Append(raw.Substring(offset, Math.Min(width, raw.Length - offset)));
            }

            parser.Complete();
            ChatMessage message = new(ChatRole.Assistant, contents);
            Assert.AreEqual(expectedReasoning, message.ReasoningText, $"Chunk width {width}.");
            Assert.AreEqual(expectedText, message.Text, $"Chunk width {width}.");
        }
    }

    private static void AssertContents(IReadOnlyList<AIContent> expected, IList<AIContent> actual)
    {
        Assert.HasCount(expected.Count, actual);
        for (int index = 0; index < expected.Count; index++)
        {
            Assert.AreEqual(expected[index].GetType(), actual[index].GetType(), $"Content entry {index}.");
            Assert.AreEqual(ContentText(expected[index]), ContentText(actual[index]), $"Content entry {index}.");
        }
    }

    private static string? ContentText(AIContent content) => content switch
    {
        TextContent text => text.Text,
        TextReasoningContent reasoning => reasoning.Text,
        _ => throw new AssertFailedException($"Unexpected content type {content.GetType().Name}.")
    };
}