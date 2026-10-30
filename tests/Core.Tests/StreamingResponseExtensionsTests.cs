using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Tests;

[TestClass]
public sealed class StreamingResponseExtensionsTests
{
    [TestMethod]
    [DataRow("<think>reason</think>answer", "reason", "answer")]
    [DataRow("<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>final<|message|>answer", "reason", "answer")]
    [DataRow("", "", "")]
    public void CompletedRawDataIsRestoredWithoutMovingResponseMetadata(string raw, string reasoning, string text)
    {
        List<ChatResponseUpdate> updates = CreateUpdates(raw, reasoning, text);
        ChatResponse response = updates.ToChatResponseWithRawRepresentation();

        Assert.HasCount(1, response.Messages);
        ChatMessage message = response.Messages[0];
        Assert.AreEqual(text, message.Text);
        Assert.AreEqual(reasoning, message.ReasoningText);
        Assert.AreEqual(raw, message.RawRepresentation);
        Assert.AreEqual(raw, message.AdditionalProperties!["llama.raw_response"]);
        Assert.AreEqual("value", message.AdditionalProperties["message.property"]);
        Assert.AreEqual(raw, response.AdditionalProperties!["llama.raw_response"]);
        Assert.AreEqual("r1", response.ResponseId);
        Assert.AreEqual("m1", message.MessageId);
        Assert.AreEqual("model", response.ModelId);
        Assert.AreEqual(updates[0].CreatedAt, response.CreatedAt);
        Assert.AreEqual(updates[0].CreatedAt, message.CreatedAt);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(100L, response.Usage!.InputTokenCount);
        Assert.AreEqual(3L, response.Usage.OutputTokenCount);
        Assert.AreEqual(103L, response.Usage.TotalTokenCount);
        foreach (string key in new[] { "llama.load_duration", "llama.prompt_eval_duration", "llama.eval_duration" })
        {
            Assert.AreEqual(updates[^1].AdditionalProperties![key], response.AdditionalProperties[key]);
            Assert.IsFalse(message.AdditionalProperties.ContainsKey(key));
        }
    }

    [TestMethod]
    public void OtherProvidersRetainSdkMessageBoundariesContentAndMetadata()
    {
        FunctionCallContent call = new("call", "lookup", new Dictionary<string, object?> { ["query"] = "question" });
        FunctionResultContent result = new("call", "result");
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [call]) { MessageId = "assistant" },
            new(ChatRole.Tool, [result]) { MessageId = "tool" },
            new(ChatRole.Tool, [new UsageContent(new() { InputTokenCount = 10, OutputTokenCount = 2 })])
            {
                ResponseId = "response", ModelId = "other-model", FinishReason = ChatFinishReason.Stop,
                RawRepresentation = new object(), AdditionalProperties = new() { ["provider.property"] = "value" }
            }
        ];
        ChatResponse expected = Microsoft.Extensions.AI.ChatResponseExtensions.ToChatResponse(updates);
        ChatResponse actual = updates.ToChatResponseWithRawRepresentation();

        Assert.HasCount(2, actual.Messages);
        for (int i = 0; i < expected.Messages.Count; i++)
        {
            Assert.AreEqual(expected.Messages[i].Role, actual.Messages[i].Role);
            Assert.AreEqual(expected.Messages[i].MessageId, actual.Messages[i].MessageId);
            CollectionAssert.AreEqual(expected.Messages[i].Contents.ToArray(), actual.Messages[i].Contents.ToArray());
            Assert.AreEqual(expected.Messages[i].RawRepresentation, actual.Messages[i].RawRepresentation);
            Assert.AreEqual(expected.Messages[i].AdditionalProperties, actual.Messages[i].AdditionalProperties);
        }
        Assert.AreEqual(expected.ResponseId, actual.ResponseId);
        Assert.AreEqual(expected.ModelId, actual.ModelId);
        Assert.AreEqual(expected.FinishReason, actual.FinishReason);
        Assert.AreEqual(expected.Usage!.InputTokenCount, actual.Usage!.InputTokenCount);
        Assert.AreEqual(expected.Usage.OutputTokenCount, actual.Usage.OutputTokenCount);
        Assert.AreEqual(expected.AdditionalProperties!["provider.property"], actual.AdditionalProperties!["provider.property"]);
    }

    [TestMethod]
    public void UpdatesAreEnumeratedOnceAndNotModified()
    {
        const string raw = "<think>reason</think>answer";
        List<ChatResponseUpdate> updates = CreateUpdates(raw, "reason", "answer");
        int enumerations = 0;
        IEnumerable<ChatResponseUpdate> Once()
        {
            Assert.AreEqual(1, ++enumerations, "The input was enumerated more than once.");
            foreach (ChatResponseUpdate update in updates) yield return update;
        }
        ChatResponse response = Once().ToChatResponseWithRawRepresentation();

        Assert.AreEqual(1, enumerations);
        Assert.AreEqual(raw, response.Messages[0].RawRepresentation);
        Assert.HasCount(1, updates[0].AdditionalProperties!);
        Assert.IsFalse(updates[0].AdditionalProperties!.ContainsKey("llama.raw_response"));
        Assert.IsNull(updates[0].RawRepresentation);
        Assert.IsNull(updates[^1].MessageId);
        Assert.AreEqual(raw, updates[^1].RawRepresentation);
        Assert.HasCount(1, updates[^1].Contents);
        Assert.IsFalse(updates[^1].AdditionalProperties!.ContainsKey("message.property"));
    }

    [TestMethod]
    public void EmptyUpdatesProduceAnEmptyResponse()
    {
        ChatResponse response = Array.Empty<ChatResponseUpdate>().ToChatResponseWithRawRepresentation();
        Assert.IsEmpty(response.Messages);
        Assert.IsNull(response.Usage);
        Assert.IsNull(response.AdditionalProperties);
    }

    [TestMethod]
    public void NullUpdatesAreRejected()
    {
        ArgumentNullException exception = Assert.ThrowsExactly<ArgumentNullException>(() =>
            StreamingResponseExtensions.ToChatResponseWithRawRepresentation(null!));
        Assert.AreEqual("updates", exception.ParamName);
    }

    private static List<ChatResponseUpdate> CreateUpdates(string raw, string reasoning, string text)
    {
        DateTimeOffset createdAt = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
        int split = text.Length / 2;
        return
        [
            new(ChatRole.Assistant, [new TextReasoningContent(reasoning), new TextContent(text[..split])])
            {
                ResponseId = "r1", MessageId = "m1", CreatedAt = createdAt,
                AdditionalProperties = new() { ["message.property"] = "value" }
            },
            new(ChatRole.Assistant, text[split..]) { ResponseId = "r1", MessageId = "m1", CreatedAt = createdAt },
            new(ChatRole.Assistant, [new UsageContent(new() { InputTokenCount = 100, OutputTokenCount = 3, TotalTokenCount = 103 })])
            {
                ResponseId = "r1", CreatedAt = createdAt, ModelId = "model", FinishReason = ChatFinishReason.Stop,
                RawRepresentation = raw,
                AdditionalProperties = new()
                {
                    ["llama.raw_response"] = raw,
                    ["llama.load_duration"] = TimeSpan.FromMilliseconds(2),
                    ["llama.prompt_eval_duration"] = TimeSpan.FromMilliseconds(3),
                    ["llama.eval_duration"] = TimeSpan.FromMilliseconds(4)
                }
            }
        ];
    }
}
