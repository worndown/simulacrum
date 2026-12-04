using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
public sealed class StreamingResponseExtensionsTests
{
    [TestMethod]
    public void OpenAITextParts_UseAuthoritativeCompletionOrderWithoutMutatingOrEnumeratingTwice()
    {
        object firstRaw = new();
        object secondRaw = new();
        CitationAnnotation firstCitation = new() { Title = "First" };
        CitationAnnotation secondCitation = new() { Title = "Second" };
        TextContent first = OpenAIText("partial first", 0, 0);
        TextContent second = OpenAIText("partial second", 1, 0);
        TextContent firstCompletion = OpenAIText("", 0, 0, "First exact.  ", firstRaw, [firstCitation]);
        TextContent secondCompletion = OpenAIText("Second exact.  ", 1, 0, "Second exact.  ", secondRaw, [secondCitation]);
        TextContent emptyCompletion = OpenAIText("", 0, 2, "", new object());
        TextContent whitespaceCompletion = OpenAIText(" \t\r\n ", 0, 3, " \t\r\n ", new object());
        TextContent incomplete = OpenAIText("unfinished", 3, 0);
        TextContent incompleteTail = OpenAIText(" tail", 3, 0);
        ErrorContent refusal = new("between parts");
        object reasoningRaw = new();
        TextReasoningContent reasoning = new("") { RawRepresentation = reasoningRaw, ProtectedData = "signature" };
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [second, first]) { ResponseId = "r1" },
            new(ChatRole.Assistant, [refusal, firstCompletion, emptyCompletion, whitespaceCompletion]) { ResponseId = "r1" },
            new(ChatRole.Assistant, [secondCompletion, firstCompletion, incomplete, incompleteTail, reasoning]) { ResponseId = "r1", FinishReason = ChatFinishReason.Stop }
        ];
        IList<AIContent>[] originalContents = updates.Select(update => update.Contents).ToArray();
        AIContent[][] originalItems = updates.Select(update => update.Contents.ToArray()).ToArray();
        int enumerations = 0;

        IEnumerable<ChatResponseUpdate> Once()
        {
            Assert.AreEqual(1, ++enumerations);
            foreach (ChatResponseUpdate update in updates)
            {
                yield return update;
            }
        }

        ChatResponse response = Once().ToChatResponseWithRawRepresentation();

        AIContent[] actual = response.Messages.Single().Contents.ToArray();
        Assert.HasCount(8, actual);
        Assert.AreSame(refusal, actual[0]);
        Assert.AreEqual("First exact.  ", ((TextContent)actual[1]).Text);
        Assert.AreEqual("", ((TextContent)actual[2]).Text);
        Assert.AreEqual(" \t\r\n ", ((TextContent)actual[3]).Text);
        Assert.AreEqual("Second exact.  ", ((TextContent)actual[4]).Text);
        Assert.AreSame(firstRaw, actual[1].RawRepresentation);
        Assert.AreSame(secondRaw, actual[4].RawRepresentation);
        Assert.AreSame(firstCitation, actual[1].Annotations!.Single());
        Assert.AreSame(secondCitation, actual[4].Annotations!.Single());
        Assert.AreSame(incomplete, actual[5]);
        Assert.AreSame(incompleteTail, actual[6]);
        Assert.AreSame(reasoning, actual[7]);
        Assert.AreNotSame(firstCompletion.AdditionalProperties, actual[1].AdditionalProperties);
        Assert.AreEqual("First exact.  Second exact.  unfinished tail", response.Text.Replace(" \t\r\n ", ""));
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(1, enumerations);
        for (int i = 0; i < updates.Length; i++)
        {
            Assert.AreSame(originalContents[i], updates[i].Contents);
            CollectionAssert.AreEqual(originalItems[i], updates[i].Contents.ToArray());
        }

        Assert.AreEqual("partial first", first.Text);
        Assert.AreEqual("partial second", second.Text);
        Assert.AreEqual("", firstCompletion.Text);
        Assert.AreSame(firstRaw, firstCompletion.RawRepresentation);
    }

    [TestMethod]
    [DataRow("response")]
    [DataRow("message")]
    [DataRow("output")]
    [DataRow("content")]
    [DataRow("provider")]
    public void OpenAITextParts_RespectAllAssociationBoundaries(string boundary)
    {
        TextContent incomplete = OpenAIText("fragment ", 0, 0);
        TextContent completed = boundary == "provider"
            ? TaggedText("", 0, new object())
            : OpenAIText("", boundary == "output" ? 1 : 0, boundary == "content" ? 1 : 0, "complete", new object());
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [incomplete]) { ResponseId = "r1", MessageId = "m1" },
            new(ChatRole.Assistant, [completed]) { ResponseId = boundary == "response" ? "r2" : "r1", MessageId = boundary == "message" ? "m2" : "m1" }
        ];

        ChatResponse response = updates.ToChatResponseWithRawRepresentation();

        AIContent[] contents = response.Messages.SelectMany(message => message.Contents).ToArray();
        Assert.HasCount(2, contents);
        Assert.AreSame(incomplete, contents[0]);
        Assert.AreSame(completed.RawRepresentation, contents[1].RawRepresentation);
        Assert.AreEqual(boundary == "provider" ? "fragment " : boundary == "message" ? $"fragment {Environment.NewLine}complete" : "fragment complete", response.Text);
    }

    [TestMethod]
    public void TaggedTextBlocks_AreAssembledAtTheirFirstPositionWithoutMutationOrRepeatedEnumeration()
    {
        object firstRaw = new();
        object secondRaw = new();
        CitationAnnotation firstCitation = new() { Title = "First source" };
        CitationAnnotation secondCitation = new() { Title = "Second source" };
        TextContent first = TaggedText("First ", 0);
        TextContent firstEnd = TaggedText("end", 0);
        TextContent second = TaggedText("Second ", 1);
        TextContent secondEnd = TaggedText("end", 1);
        TextContent firstCompletion = TaggedText("", 0, firstRaw, [firstCitation]);
        TextContent secondCompletion = TaggedText("", 1, secondRaw, [secondCitation]);
        firstCompletion.AdditionalProperties!["completion.property"] = "kept";
        ErrorContent error = new("between blocks");
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [first, second]) { ResponseId = "r1", MessageId = "m1" },
            new(ChatRole.Assistant, [error, firstEnd, firstCompletion]) { ResponseId = "r1", MessageId = "m1" },
            new(ChatRole.Assistant, [secondEnd, secondCompletion]) { ResponseId = "r1", MessageId = "m1" },
            new(ChatRole.Assistant, "ordinary ") { ResponseId = "r1", MessageId = "m1" },
            new(ChatRole.Assistant, "text") { ResponseId = "r1", MessageId = "m1", FinishReason = ChatFinishReason.Stop }
        ];
        IList<AIContent>[] originalContents = updates.Select(update => update.Contents).ToArray();
        AIContent[][] originalItems = updates.Select(update => update.Contents.ToArray()).ToArray();
        int enumerations = 0;

        IEnumerable<ChatResponseUpdate> Once()
        {
            Assert.AreEqual(1, ++enumerations);
            foreach (ChatResponseUpdate update in updates)
            {
                yield return update;
            }
        }

        ChatResponse response = Once().ToChatResponseWithRawRepresentation();

        Assert.AreEqual(1, enumerations);
        ChatMessage message = response.Messages.Single();
        Assert.AreEqual("First endSecond endordinary text", message.Text);
        Assert.HasCount(4, message.Contents);
        TextContent assembledFirst = (TextContent)message.Contents[0];
        TextContent assembledSecond = (TextContent)message.Contents[1];
        Assert.AreEqual("First end", assembledFirst.Text);
        Assert.AreEqual("Second end", assembledSecond.Text);
        Assert.AreSame(firstRaw, assembledFirst.RawRepresentation);
        Assert.AreSame(secondRaw, assembledSecond.RawRepresentation);
        Assert.AreSame(firstCitation, assembledFirst.Annotations!.Single());
        Assert.AreSame(secondCitation, assembledSecond.Annotations!.Single());
        Assert.AreEqual("kept", assembledFirst.AdditionalProperties!["completion.property"]);
        Assert.AreNotSame(firstCompletion.AdditionalProperties, assembledFirst.AdditionalProperties);
        Assert.AreSame(error, message.Contents[2]);
        Assert.AreEqual("ordinary text", ((TextContent)message.Contents[3]).Text);
        Assert.AreEqual("r1", response.ResponseId);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        for (int i = 0; i < updates.Length; i++)
        {
            Assert.AreSame(originalContents[i], updates[i].Contents);
            CollectionAssert.AreEqual(originalItems[i], updates[i].Contents.ToArray());
        }

        Assert.AreEqual("First ", first.Text);
        Assert.AreEqual("Second ", second.Text);
        Assert.AreEqual("end", firstEnd.Text);
        Assert.AreEqual("end", secondEnd.Text);
        Assert.AreEqual("", firstCompletion.Text);
        Assert.AreEqual("", secondCompletion.Text);
        Assert.IsNull(first.Annotations);
        Assert.IsNull(first.RawRepresentation);
        Assert.IsNull(second.RawRepresentation);
        Assert.AreSame(firstRaw, firstCompletion.RawRepresentation);
    }

    [TestMethod]
    public void TaggedTextBlocks_RespectMessageAndResponseBoundariesAndRestoreIncompleteFragments()
    {
        TextContent incomplete = TaggedText("left", 0);
        TextContent emptyCompletion = TaggedText("", 0, new object(), [new CitationAnnotation()]);
        object firstRaw = new();
        object secondRaw = new();
        TextContent partialFirst = TaggedText("partial ", 5);
        TextContent partialSecond = TaggedText("tail", 5);
        object reasoningRaw = new();
        TextReasoningContent reasoning = new("") { RawRepresentation = reasoningRaw, ProtectedData = "signature" };
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [incomplete]) { ResponseId = "r1", MessageId = "m1" },
            new(ChatRole.Assistant, [emptyCompletion]) { ResponseId = "r1", MessageId = "m2" },
            new(ChatRole.Assistant, [TaggedText("one", 0), TaggedText("", 0, firstRaw)]) { ResponseId = "r1", MessageId = "m3" },
            new(ChatRole.Assistant, [TaggedText("two", 0), TaggedText("", 0, secondRaw)]) { ResponseId = "r2", MessageId = "m3" },
            new(ChatRole.Assistant, [partialFirst, partialSecond, new TextReasoningContent("thinking"), reasoning]) { ResponseId = "r2", MessageId = "m4" }
        ];

        ChatResponse response = updates.ToChatResponseWithRawRepresentation();

        Assert.HasCount(4, response.Messages);
        Assert.AreSame(incomplete, response.Messages[0].Contents.Single());
        Assert.AreEqual("left", response.Messages[0].Text);
        Assert.AreEqual("", response.Messages[1].Text);
        Assert.AreSame(emptyCompletion.RawRepresentation, response.Messages[1].Contents.Single().RawRepresentation);
        Assert.HasCount(2, response.Messages[2].Contents);
        Assert.AreEqual("onetwo", response.Messages[2].Text);
        Assert.AreSame(firstRaw, response.Messages[2].Contents[0].RawRepresentation);
        Assert.AreSame(secondRaw, response.Messages[2].Contents[1].RawRepresentation);
        Assert.AreSame(partialFirst, response.Messages[3].Contents[0]);
        Assert.AreSame(partialSecond, response.Messages[3].Contents[1]);
        Assert.AreEqual("partial tail", response.Messages[3].Text);
        Assert.AreEqual("thinking", response.Messages[3].ReasoningText);
        Assert.AreSame(reasoning, response.Messages[3].Contents[^1]);
        Assert.AreSame(reasoningRaw, response.Messages[3].Contents[^1].RawRepresentation);
        Assert.IsNull(incomplete.RawRepresentation);
        Assert.IsNull(partialFirst.RawRepresentation);
        Assert.IsNull(partialSecond.RawRepresentation);
    }

    [TestMethod]
    public void CitationsArrivingAfterText_SurviveAggregationWithoutDuplicatingOrMutatingText()
    {
        CitationAnnotation citation = new() { Url = new Uri("https://example.com/news"), Title = "News" };
        TextContent first = new("North ");
        TextContent second = new("Bend news.");
        TextContent annotated = new("") { Annotations = [citation] };
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [first]),
            new(ChatRole.Assistant, [second]),
            new(ChatRole.Assistant, [annotated])
        ];

        ChatResponse response = updates.ToChatResponseWithRawRepresentation();

        Assert.HasCount(1, response.Messages);
        Assert.AreEqual("North Bend news.", response.Text);
        Assert.AreSame(citation, response.Messages[0].Contents.OfType<TextContent>()
            .SelectMany(content => content.Annotations ?? []).Single());
        Assert.AreEqual("North ", first.Text);
        Assert.AreEqual("Bend news.", second.Text);
        Assert.AreEqual(string.Empty, annotated.Text);
        Assert.IsNull(first.Annotations);
        Assert.IsNull(second.Annotations);
    }

    [TestMethod]
    public void SignedReasoningItems_SurviveAggregationWithoutMergingSignaturesOrMutatingUpdates()
    {
        object firstRaw = new();
        object secondRaw = new();
        TextReasoningContent first = new("") { ProtectedData = "signature-one", RawRepresentation = firstRaw };
        TextReasoningContent second = new("") { ProtectedData = "signature-two", RawRepresentation = secondRaw };
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [new TextReasoningContent("first")]) { MessageId = "m1" },
            new(ChatRole.Assistant, [first]) { MessageId = "m1" },
            new(ChatRole.Assistant, [new TextReasoningContent("second")]) { MessageId = "m1" },
            new(ChatRole.Assistant, [second]) { MessageId = "m1" },
            new(ChatRole.Assistant, "answer") { MessageId = "m1" },
            new(ChatRole.Assistant, "other message") { MessageId = "m2" }
        ];
        int enumerations = 0;

        IEnumerable<ChatResponseUpdate> Once()
        {
            Assert.AreEqual(1, ++enumerations);
            foreach (ChatResponseUpdate update in updates)
            {
                yield return update;
            }
        }

        ChatResponse response = Once().ToChatResponseWithRawRepresentation();

        Assert.AreEqual(1, enumerations);
        Assert.HasCount(2, response.Messages);
        Assert.AreEqual("firstsecond", response.Messages[0].ReasoningText);
        Assert.AreEqual("answer", response.Messages[0].Text);
        Assert.AreEqual("other message", response.Messages[1].Text);
        TextReasoningContent[] signed = response.Messages[0].Contents.OfType<TextReasoningContent>()
            .Where(content => content.ProtectedData is not null).ToArray();
        Assert.HasCount(2, signed);
        Assert.AreEqual("signature-one", signed[0].ProtectedData);
        Assert.AreEqual("signature-two", signed[1].ProtectedData);
        Assert.AreSame(firstRaw, signed[0].RawRepresentation);
        Assert.AreSame(secondRaw, signed[1].RawRepresentation);
        Assert.AreSame(first, updates[1].Contents.Single());
        Assert.AreSame(second, updates[3].Contents.Single());
        Assert.AreEqual("first", ((TextReasoningContent)updates[0].Contents.Single()).Text);
        Assert.AreEqual("second", ((TextReasoningContent)updates[2].Contents.Single()).Text);
    }

    [TestMethod]
    [DataRow("<think>reason</think>answer", "reason", "answer")]
    [DataRow("<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>final<|message|>answer", "reason", "answer")]
    [DataRow("", "", "")]
    public void CompletedRawData_IsRestoredWithoutMovingMetadata(string raw, string reasoning, string text)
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
    public void OtherProviders_PreserveSdkMessageBoundariesContentAndMetadata()
    {
        FunctionCallContent call = new("call", "lookup", new Dictionary<string, object?> { ["query"] = "question" });
        FunctionResultContent result = new("call", "result");
        ChatResponseUpdate[] updates =
        [
            new(ChatRole.Assistant, [call]) { MessageId = "assistant" },
            new(ChatRole.Tool, [result]) { MessageId = "tool" },
            new(ChatRole.Tool, [new UsageContent(new UsageDetails { InputTokenCount = 10, OutputTokenCount = 2 })])
            {
                ResponseId = "response", ModelId = "other-model", FinishReason = ChatFinishReason.Stop,
                RawRepresentation = new object(), AdditionalProperties = new AdditionalPropertiesDictionary { ["provider.property"] = "value" }
            }
        ];
        ChatResponse expected = ChatResponseExtensions.ToChatResponse(updates);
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
    public void Updates_AreEnumeratedOnceWithoutMutation()
    {
        const string raw = "<think>reason</think>answer";
        List<ChatResponseUpdate> updates = CreateUpdates(raw, "reason", "answer");
        int enumerations = 0;

        IEnumerable<ChatResponseUpdate> Once()
        {
            Assert.AreEqual(1, ++enumerations, "The input was enumerated more than once.");
            foreach (ChatResponseUpdate update in updates)
            {
                yield return update;
            }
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
    public void EmptyUpdates_ProduceEmptyResponse()
    {
        ChatResponse response = Array.Empty<ChatResponseUpdate>().ToChatResponseWithRawRepresentation();
        Assert.IsEmpty(response.Messages);
        Assert.IsNull(response.Usage);
        Assert.IsNull(response.AdditionalProperties);
    }

    [TestMethod]
    public void NullUpdates_AreRejected()
    {
        ArgumentNullException exception = Assert.ThrowsExactly<ArgumentNullException>(() =>
            StreamingResponseExtensions.ToChatResponseWithRawRepresentation(null!));
        Assert.AreEqual("updates", exception.ParamName);
    }

    private static TextContent OpenAIText(string text, int outputIndex, int contentIndex, string? completedText = null,
        object? raw = null, IList<AIAnnotation>? annotations = null)
    {
        TextContent content = new(text)
        {
            RawRepresentation = raw, Annotations = annotations,
            AdditionalProperties = new AdditionalPropertiesDictionary { ["openai.responses.output_index"] = outputIndex, ["openai.responses.content_index"] = contentIndex }
        };
        if (completedText is not null)
        {
            content.AdditionalProperties["openai.responses.completed_text"] = completedText;
        }

        return content;
    }

    private static TextContent TaggedText(string text, long index, object? raw = null, IList<AIAnnotation>? annotations = null) => new(text)
    {
        AdditionalProperties = new AdditionalPropertiesDictionary { ["anthropic.content_block_index"] = index },
        RawRepresentation = raw,
        Annotations = annotations
    };

    private static List<ChatResponseUpdate> CreateUpdates(string raw, string reasoning, string text)
    {
        DateTimeOffset createdAt = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
        int split = text.Length / 2;
        return
        [
            new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent(reasoning), new TextContent(text[..split])])
            {
                ResponseId = "r1", MessageId = "m1", CreatedAt = createdAt,
                AdditionalProperties = new AdditionalPropertiesDictionary { ["message.property"] = "value" }
            },
            new ChatResponseUpdate(ChatRole.Assistant, text[split..]) { ResponseId = "r1", MessageId = "m1", CreatedAt = createdAt },
            new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = 100, OutputTokenCount = 3, TotalTokenCount = 103 })])
            {
                ResponseId = "r1", CreatedAt = createdAt, ModelId = "model", FinishReason = ChatFinishReason.Stop,
                RawRepresentation = raw,
                AdditionalProperties = new AdditionalPropertiesDictionary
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