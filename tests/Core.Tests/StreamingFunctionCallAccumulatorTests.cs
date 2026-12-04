using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class StreamingFunctionCallAccumulatorTests
{
    [TestMethod]
    public void EmptyAccumulator_AndUpdatesWithoutCalls_LeaveCallsEmpty()
    {
        StreamingFunctionCallAccumulator functions = new();
        Assert.IsEmpty(functions.Calls);

        functions.Add(new ChatResponseUpdate());
        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, "text"));
        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent("reasoning")]));
        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { OutputTokenCount = 2 })]));
        functions.Add(new ChatResponseUpdate(ChatRole.Tool, [new FunctionResultContent("call1", "result")]));

        Assert.IsEmpty(functions.Calls);
    }

    [TestMethod]
    public void MultipleCallsWithinAndAcrossUpdates_PreserveArrivalOrder()
    {
        FunctionCallContent first = new("call1", "lookup");
        FunctionCallContent second = new("call2", "echo");
        FunctionCallContent third = new("call3", "save");
        StreamingFunctionCallAccumulator functions = new();

        functions.Add(new ChatResponseUpdate(ChatRole.Assistant,
            [new TextContent("text"), first, new TextReasoningContent("reasoning"), second]));
        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails()), third]));

        CollectionAssert.AreEqual(new[] { first, second, third }, functions.Calls.ToArray());
    }

    [TestMethod]
    public void RepeatedNamesCallIdsAndObjects_AreKeptAsReceived()
    {
        FunctionCallContent first = new("call1", "lookup");
        FunctionCallContent second = new("call2", "lookup");
        FunctionCallContent sameId = new("call1", "lookup");
        ChatResponseUpdate repeated = new(ChatRole.Assistant, [first]);
        StreamingFunctionCallAccumulator functions = new();

        functions.Add(repeated);
        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [second, sameId, first]));
        functions.Add(repeated);

        CollectionAssert.AreEqual(new[] { first, second, sameId, first, first }, functions.Calls.ToArray());
        CollectionAssert.AreEqual(new[] { "call1", "call2", "call1", "call1", "call1" },
            functions.Calls.Select(call => call.CallId).ToArray());
        Assert.IsTrue(functions.Calls.All(call => call.Name == "lookup"));
    }

    [TestMethod]
    public void NullAndEmptyArguments_ArePreserved()
    {
        Dictionary<string, object?> empty = [];
        FunctionCallContent withoutArguments = new("call1", "lookup", null);
        FunctionCallContent emptyArguments = new("call2", "lookup", empty);
        StreamingFunctionCallAccumulator functions = new();

        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [withoutArguments, emptyArguments]));

        Assert.IsNull(functions.Calls[0].Arguments);
        Assert.AreSame(empty, functions.Calls[1].Arguments);
        Assert.IsEmpty(empty);
    }

    [TestMethod]
    public void NestedUnicodeAndMixedTypeArguments_ArePreservedWithoutConversion()
    {
        Dictionary<string, object?> nested = new() { ["都市"] = "東京 🌦️", ["missing"] = null };
        object?[] values = [null, true, 42, 9_007_199_254_740_993L, 1.25m, "café", nested];
        JsonElement json = JsonSerializer.SerializeToElement(new { query = "天气", count = 2 });
        Dictionary<string, object?> arguments = new() { ["nested"] = nested, ["values"] = values, ["json"] = json };
        string before = JsonSerializer.Serialize(arguments);
        FunctionCallContent call = new("call1", "lookup", arguments);
        StreamingFunctionCallAccumulator functions = new();

        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [call]));

        Assert.AreSame(arguments, functions.Calls[0].Arguments);
        Assert.AreSame(nested, functions.Calls[0].Arguments!["nested"]);
        Assert.AreSame(values, functions.Calls[0].Arguments!["values"]);
        Assert.AreEqual(json, functions.Calls[0].Arguments!["json"]);
        Assert.AreEqual(before, JsonSerializer.Serialize(arguments));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void OriginalCallsAndMetadata_AreRetainedWithoutMutatingUpdates(bool hasError, bool informationalOnly)
    {
        object raw = new();
        object metadata = new();
        InvalidOperationException? error = hasError ? new InvalidOperationException("mapping failed") : null;
        Dictionary<string, object?> arguments = new() { ["query"] = "question" };
        FunctionCallContent call = new("call1", "lookup", arguments)
        {
            RawRepresentation = raw,
            AdditionalProperties = new AdditionalPropertiesDictionary { ["provider.data"] = metadata },
            Exception = error,
            InformationalOnly = informationalOnly
        };
        TextContent text = new("text");
        List<AIContent> contents = [text, call];
        ChatResponseUpdate update = new(ChatRole.Assistant, contents)
        {
            ResponseId = "response1", MessageId = "message1", FinishReason = ChatFinishReason.ToolCalls,
            RawRepresentation = new object(), AdditionalProperties = new AdditionalPropertiesDictionary { ["update.data"] = metadata }
        };
        object updateRaw = update.RawRepresentation;
        AdditionalPropertiesDictionary callProperties = call.AdditionalProperties;
        AdditionalPropertiesDictionary updateProperties = update.AdditionalProperties;
        StreamingFunctionCallAccumulator functions = new();

        functions.Add(update);

        FunctionCallContent collected = functions.Calls.Single();
        Assert.AreSame(call, collected);
        Assert.AreSame(arguments, collected.Arguments);
        Assert.AreSame(raw, collected.RawRepresentation);
        Assert.AreSame(callProperties, collected.AdditionalProperties);
        Assert.AreSame(metadata, collected.AdditionalProperties!["provider.data"]);
        Assert.AreSame(error, collected.Exception);
        Assert.AreEqual(informationalOnly, collected.InformationalOnly);
        Assert.AreSame(contents, update.Contents);
        CollectionAssert.AreEqual(new AIContent[] { text, call }, update.Contents.ToArray());
        Assert.AreEqual("text", text.Text);
        Assert.AreEqual("question", arguments["query"]);
        Assert.HasCount(1, callProperties);
        Assert.HasCount(1, updateProperties);
        Assert.AreSame(updateProperties, update.AdditionalProperties);
        Assert.AreSame(updateRaw, update.RawRepresentation);
        Assert.AreEqual(ChatRole.Assistant, update.Role);
        Assert.AreEqual("response1", update.ResponseId);
        Assert.AreEqual("message1", update.MessageId);
        Assert.AreEqual(ChatFinishReason.ToolCalls, update.FinishReason);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("assistant")]
    [DataRow("user")]
    [DataRow("tool")]
    public void Calls_DoNotRequireRoleResponseIdOrFinishReason(string? role)
    {
        FunctionCallContent call = new("call1", "lookup");
        ChatResponseUpdate update = new() { Role = role is null ? null : new ChatRole(role), Contents = [call] };
        StreamingFunctionCallAccumulator functions = new();

        functions.Add(update);

        Assert.AreSame(call, functions.Calls.Single());
        Assert.IsNull(update.ResponseId);
        Assert.IsNull(update.FinishReason);
    }

    [TestMethod]
    public void Calls_AreACachedReadOnlyLiveView()
    {
        StreamingFunctionCallAccumulator functions = new();
        IReadOnlyList<FunctionCallContent> view = functions.Calls;
        FunctionCallContent first = new("call1", "lookup");
        FunctionCallContent second = new("call2", "echo");
        ChatResponseUpdate update = new(ChatRole.Assistant, [first]);
        functions.Add(update);

        Assert.AreSame(view, functions.Calls);
        Assert.AreSame(first, view.Single());
        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [second]));
        Assert.AreSame(view, functions.Calls);
        CollectionAssert.AreEqual(new[] { first, second }, view.ToArray());

        IList<FunctionCallContent> list = (IList<FunctionCallContent>)view;
        Assert.IsTrue(list.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => list.Add(first));
        Assert.ThrowsExactly<NotSupportedException>(() => list[0] = second);
        Assert.ThrowsExactly<NotSupportedException>(() => list.Remove(first));
        Assert.ThrowsExactly<NotSupportedException>(() => list.Clear());

        update.Contents.Clear();
        CollectionAssert.AreEqual(new[] { first, second }, view.ToArray());
    }

    [TestMethod]
    public void NullUpdate_IsRejectedWithoutChangingCalls()
    {
        StreamingFunctionCallAccumulator functions = new();
        FunctionCallContent call = new("call1", "lookup");
        functions.Add(new ChatResponseUpdate(ChatRole.Assistant, [call]));

        ArgumentNullException exception = Assert.ThrowsExactly<ArgumentNullException>(() => functions.Add(null!));

        Assert.AreEqual("update", exception.ParamName);
        Assert.AreSame(call, functions.Calls.Single());
    }
}