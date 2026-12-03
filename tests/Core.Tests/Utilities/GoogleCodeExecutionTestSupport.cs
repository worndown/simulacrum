using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class GoogleCodeExecutionTestSupport
{
    internal const string CallKey = "google.executable_code";
    internal const string ResultKey = "google.code_execution_result";
    internal const string Code = "  print('東京 🙂')\n\t";
    internal const string Output = "  東京 🙂\n\t";
    internal const string Signature = "c2ln";

    internal static string[] Transcript =>
    [
        TextPart(" before "),
        CodePart("\"native-a\"", signature: Signature),
        CodePart("\"native-b\"", language: "\"FUTURE_LANGUAGE\""),
        ResultPart("\"native-b\"", "\"OUTCOME_DEADLINE_EXCEEDED\"", signature: Signature),
        ResultPart("\"native-a\"", output: "\"\""),
        CodePart(), CodePart("\"\"", code: "\"\"", language: "null"),
        ResultPart("null", output: JsonSerializer.Serialize(Output)),
        ResultPart("\"\"", "\"FUTURE_OUTCOME\""),
        ResultPart(outcome: "omitted"),
        TextPart(" after ")
    ];

    internal static string CodePart(string id = "omitted", string? code = null,
        string language = "\"PYTHON\"", string? signature = null)
    {
        JsonObject payload = new();
        Set(payload, "id", id);
        Set(payload, "code", code ?? JsonSerializer.Serialize(Code));
        Set(payload, "language", language);
        return Part("executableCode", payload, signature);
    }

    internal static string ResultPart(string id = "omitted", string outcome = "\"OUTCOME_OK\"",
        string output = "omitted", string? signature = null)
    {
        JsonObject payload = new();
        Set(payload, "id", id);
        Set(payload, "outcome", outcome);
        Set(payload, "output", output);
        return Part("codeExecutionResult", payload, signature);
    }

    internal static string Event(string[] parts, string? reason = "STOP", string? token = null)
        => Envelope(Candidate(new JsonObject
        {
            ["role"] = "model",
            ["parts"] = new JsonArray(parts.Select(p => JsonNode.Parse(p)).ToArray())
        }.ToJsonString(), reason, continuationToken: token), usage: Usage());

    internal static AIContent[] Hosted(ChatResponse response) => Hosted(response.Messages.Single());

    internal static AIContent[] Hosted(ChatMessage message) => message.Contents
        .Where(c => c is CodeInterpreterToolCallContent or CodeInterpreterToolResultContent).ToArray();

    internal static string Id(AIContent content) => content switch
    {
        CodeInterpreterToolCallContent call => call.CallId,
        CodeInterpreterToolResultContent result => result.CallId,
        _ => throw new AssertFailedException("Expected hosted code content.")
    };

    internal static T Restore<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    internal static JsonElement PayloadJson(object? value) => JsonSerializer.SerializeToElement(value);

    internal static void AssertPayload(AIContent content, bool restored = false)
    {
        string key = content is CodeInterpreterToolCallContent ? CallKey : ResultKey;
        Assert.IsNotNull(content.AdditionalProperties);
        Assert.IsTrue(content.AdditionalProperties.ContainsKey(key));
        JsonElement payload = PayloadJson(content.AdditionalProperties[key]);
        if (restored)
        {
            Assert.IsNull(content.RawRepresentation);
        }
        else
        {
            Part part = (Part)content.RawRepresentation!;
            object native = content is CodeInterpreterToolCallContent ? part.ExecutableCode! : part.CodeExecutionResult!;
            Assert.AreSame(native, content.AdditionalProperties[key]);
        }

        if (content is CodeInterpreterToolCallContent call)
        {
            ExecutableCode native = payload.Deserialize<ExecutableCode>()!;
            DataContent input = (DataContent)call.Inputs!.Single();
            Assert.AreEqual(native.Code, Encoding.UTF8.GetString(input.Data.Span));
            Assert.AreEqual(native.Language == Language.Python ? "text/x-python" : "text/x-source-code", input.MediaType);
        }
        else
        {
            CodeExecutionResult native = payload.Deserialize<CodeExecutionResult>()!;
            CodeInterpreterToolResultContent result = (CodeInterpreterToolResultContent)content;
            Assert.IsNotNull(result.Outputs);
            bool error = (native.Outcome is not null && native.Outcome != Outcome.OutcomeOk) ||
                         (native.Outcome is null && native.Output is not null);
            if (error)
            {
                ErrorContent output = (ErrorContent)result.Outputs.Single();
                Assert.AreEqual(native.Outcome?.ToString() ?? "", output.ErrorCode);
                Assert.AreEqual(native.Output ?? "", output.Message);
            }
            else if (native.Output is { } text)
            {
                Assert.AreEqual(text, ((TextContent)result.Outputs.Single()).Text);
            }
            else
            {
                Assert.IsEmpty(result.Outputs);
            }
        }
    }

    internal static void AssertSameTranscript(ChatMessage expected, ChatMessage actual, bool restored = false)
    {
        AIContent[] original = Hosted(expected), copy = Hosted(actual);
        Assert.HasCount(original.Length, copy);
        CollectionAssert.AreEqual(expected.Contents.Select(c => c.GetType()).ToArray(), actual.Contents.Select(c => c.GetType()).ToArray());
        Assert.AreEqual(expected.Text, actual.Text);
        for (int i = 0; i < original.Length; i++)
        {
            Assert.AreEqual(Id(original[i]), Id(copy[i]));
            Assert.IsTrue(JsonElement.DeepEquals(PayloadJson(original[i].AdditionalProperties), PayloadJson(copy[i].AdditionalProperties)));
            AssertPayload(copy[i], restored);
        }

        CollectionAssert.AreEqual(expected.Contents.OfType<TextReasoningContent>().Select(c => c.ProtectedData).ToArray(),
            actual.Contents.OfType<TextReasoningContent>().Select(c => c.ProtectedData).ToArray());
    }

    internal static JsonElement[] ModelParts(string request)
    {
        using JsonDocument document = JsonDocument.Parse(request);
        return document.RootElement.GetProperty("contents").EnumerateArray().Where(c => c.GetProperty("role").GetString() == "model")
            .SelectMany(c => c.GetProperty("parts").EnumerateArray()).Select(p => p.Clone()).ToArray();
    }

    private static string Part(string key, JsonObject payload, string? signature)
    {
        JsonObject part = new() { [key] = payload };
        if (signature is not null)
        {
            part["thoughtSignature"] = signature;
        }

        return part.ToJsonString();
    }

    private static void Set(JsonObject target, string key, string json)
    {
        if (json != "omitted")
        {
            target[key] = JsonNode.Parse(json);
        }
    }
}