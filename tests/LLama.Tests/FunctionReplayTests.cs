using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class FunctionReplayTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Results_CanEndHistoryWithoutDeclarationsAndUseTypedIds(bool streaming)
    {
        ScriptedBackend backend = GenericFunctionTests.Backend("""{"kind":"answer","text":"done"}""");
        using LLamaChatClient client = new(GenericFunctionTests.Model(), 4096, _ => backend);
        ChatResponse response = await TextAttachmentTests.Respond(client, streaming,
            [new ChatMessage(ChatRole.User, "question"), Call(), Result(JsonElement.Parse("""{"temperature":18,"units":"C"}"""))]);
        Assert.AreEqual("done", response.Text);
        Assert.IsFalse(backend.FormattedHistory!.Messages.Any(m => m.Content.Contains("stale framing")));
        JsonElement renderedCall = JsonElement.Parse(backend.FormattedHistory.Messages[2].Content);
        Assert.AreEqual("call-1", renderedCall.GetProperty("calls")[0].GetProperty("call_id").GetString());
        StringAssert.Contains(backend.FormattedHistory.Messages[^1].Content, "\"temperature\":18");
        Assert.IsNotNull(backend.PreparedRequest!.Tools);
        Assert.IsEmpty(backend.PreparedRequest.Tools.Functions);
    }

    [TestMethod]
    public void MultipleResults_CorrelateByIdAndRenderOneCallEnvelope()
    {
        ChatMessage assistant = new(ChatRole.Assistant,
            [new FunctionCallContent("a", "first", new Dictionary<string, object?>()), new FunctionCallContent("b", "second", new Dictionary<string, object?>())]);
        LLamaRequest request = LLamaRequest.Create(GenericFunctionTests.Model(),
            [new ChatMessage(ChatRole.User, "question"), assistant, Result(2, "b"), Result(1, "a")]);
        Assert.AreEqual("second", ((LLamaFunctionResultPart)request.Messages[2].Parts[0]).Name);
        Assert.AreEqual("first", ((LLamaFunctionResultPart)request.Messages[3].Parts[0]).Name);
        JsonElement rendered = JsonElement.Parse(LLamaConverter.ToChatHistory(request).Messages[2].Content);
        Assert.AreEqual(2, rendered.GetProperty("calls").GetArrayLength());
    }

    [TestMethod]
    [DataRow("orphan", "Function result 'call-1' has no pending prior call")]
    [DataRow("wrong-id", "Function result 'other' has no pending prior call")]
    [DataRow("duplicate-result", "already supplied")]
    [DataRow("duplicate-call", "unique, nonblank IDs and names: 'call-1'")]
    [DataRow("missing-result", "Missing function results for call IDs: call-1")]
    [DataRow("interrupted", "Missing function results for call IDs: call-1")]
    [DataRow("text-only-tool", "correlated FunctionResultContent")]
    [DataRow("call-in-user", "FunctionCallContent in a user message")]
    [DataRow("result-in-assistant", "FunctionResultContent in a assistant message")]
    public void MisplacedOrUncorrelatedContent_FailsBeforeGeneration(string scenario, string diagnostic)
    {
        ChatMessage[] messages = scenario switch
        {
            "orphan" => [Result(1)],
            "wrong-id" => [Call(), Result(1, "other")],
            "duplicate-result" => [Call(), Result(1), Result(2)],
            "duplicate-call" => [Call(), Result(1), Call(), Result(2)],
            "missing-result" => [Call()],
            "interrupted" => [Call(), new ChatMessage(ChatRole.User, "next"), Result(1)],
            "text-only-tool" => [new ChatMessage(ChatRole.Tool, "uncorrelated")],
            "call-in-user" => [new ChatMessage(ChatRole.User, Call().Contents)],
            _ => [new ChatMessage(ChatRole.Assistant, Result(1).Contents), new ChatMessage(ChatRole.User, "next")]
        };
        Action create = () => LLamaRequest.Create(GenericFunctionTests.Model(), messages);
        Exception error = scenario is "call-in-user" or "result-in-assistant"
            ? Assert.ThrowsExactly<NotSupportedException>(create)
            : Assert.ThrowsExactly<ArgumentException>(create);
        StringAssert.Contains(error.Message, diagnostic);
        if (error is ArgumentException argument)
        {
            Assert.AreEqual("messages", argument.ParamName);
        }
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("string")]
    [DataRow("array")]
    [DataRow("object")]
    [DataRow("document")]
    public void StructuredResults_PreserveJsonTypes(string kind)
    {
        using JsonDocument document = JsonDocument.Parse("""{"x":1}""");
        object? result = kind switch { "null" => null, "string" => "text", "array" => new[] { 1, 2 }, "object" => new { x = 1 }, _ => document };
        LLamaRequest request = LLamaRequest.Create(GenericFunctionTests.Model(), [Call(), Result(result)]);
        JsonElement value = ((LLamaFunctionResultPart)request.Messages[^1].Parts[0]).Result!.Value;
        Assert.AreEqual(kind switch { "null" => JsonValueKind.Null, "string" => JsonValueKind.String, "array" => JsonValueKind.Array, _ => JsonValueKind.Object }, value.ValueKind);
        document.Dispose();
        Assert.IsNotEmpty(value.GetRawText());
    }

    [TestMethod]
    public void ResultsAndHistoricalArguments_AreSnapshottedInOrder()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("data");
        DataContent data = new(bytes, "text/plain") { Name = "original.txt" };
        Dictionary<string, object?> args = new() { ["values"] = new List<int> { 1, 2 } };
        FunctionCallContent call = new("call-1", "tool", args);
        List<AIContent> contents = [new TextContent("before"), data, new TextContent("after")];
        LLamaRequest request = LLamaRequest.Create(GenericFunctionTests.Model(),
            [new ChatMessage(ChatRole.Assistant, [call]), Result(contents)]);
        ((List<int>)args["values"]!).Clear();
        bytes.AsSpan().Fill(0);
        data.Name = "changed";
        contents.Clear();
        Assert.AreEqual(2, ((LLamaFunctionCallPart)request.Messages[0].Parts[0]).Arguments.GetProperty("values").GetArrayLength());
        Assert.HasCount(4, request.Messages[^1].Parts);
        Assert.AreEqual("before", ((LLamaTextPart)request.Messages[^1].Parts[1]).Text);
        Assert.AreEqual("original.txt", ((LLamaTextAttachmentPart)request.Messages[^1].Parts[2]).Name);
        Assert.AreEqual("data", ((LLamaTextAttachmentPart)request.Messages[^1].Parts[2]).Text);
        Assert.AreEqual("after", ((LLamaTextPart)request.Messages[^1].Parts[3]).Text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ImageAndPdfResults_SharePreparationAndOwnership(bool streaming)
    {
        List<ScriptedImage> images = [];
        ScriptedPdfDocument document = new()
        {
            PageCount = 1, OnRender = (_, _) =>
            {
                ScriptedImage image = new();
                images.Add(image);
                return image;
            }
        };
        ScriptedPdfProcessor pdf = new() { OnOpen = (_, _) => document };
        ScriptedImageProcessor imageProcessor = new()
        {
            OnDecode = (_, _) =>
            {
                ScriptedImage image = new();
                images.Add(image);
                return image;
            }
        };
        ScriptedMediaBackend media = new();
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            Tokens = [new ScriptedToken("{\"kind\":\"answer\",\"text\":\"done\"}"), new ScriptedToken("", true)], PromptFormatter = ImageTestSupport.Format,
            PromptFactory = (request, token) => LLamaPdfPreparedPrompt.Create(request, pdf,
                (expanded, cancel) => LLamaImagePreparedPrompt.Create(backend!, media, imageProcessor, expanded, cancel), token)
        };
        using LLamaChatClient client = new(GenericFunctionTests.Model(PdfTestSupport.Model(vision: true)), 4096, _ => backend);
        ChatResponse response = await TextAttachmentTests.Respond(client, streaming,
            [Call(), Result(new AIContent[] { new TextContent("before"), ImageTestSupport.Image(), PdfTestSupport.Pdf(), new TextContent("after") })]);
        Assert.AreEqual("done", response.Text);
        Assert.AreEqual(1, imageProcessor.Calls);
        Assert.AreEqual(1, pdf.Calls);
        Assert.AreEqual(1, document.DisposeCalls);
        Assert.IsTrue(images.All(image => image.DisposeCalls == 1));
        Assert.IsTrue(media.Chunks.Disposed);
        Assert.HasCount(2, media.Pixels);
        StringAssert.Contains(media.Prompt!, "Function result");
        StringAssert.Contains(media.Prompt!, "before");
        StringAssert.Contains(media.Prompt!, "PDF page 1");
        Assert.IsLessThan(media.Prompt!.IndexOf("PDF page 1", StringComparison.Ordinal), media.Prompt.IndexOf("before", StringComparison.Ordinal));
        Assert.IsLessThan(media.Prompt.IndexOf("after", StringComparison.Ordinal), media.Prompt.IndexOf("PDF page 1", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Results_ShareLimitsAndRejectUnsupportedNestedContent()
    {
        IModelInfo model = GenericFunctionTests.Model(PdfTestSupport.Model(input: new LLamaInputOptions { MaxAttachmentBytes = 3 }));
        Assert.ThrowsExactly<SimulacrumChatException>(() => LLamaRequest.Create(model,
            [new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 1, 2 }, "text/plain")]), Call(), Result(new DataContent(new byte[] { 3, 4 }, "text/plain"))]));
        Assert.ThrowsExactly<NotSupportedException>(() => LLamaRequest.Create(GenericFunctionTests.Model(), [Call(), Result(new TextReasoningContent("nested"))]));
    }

    internal static ChatMessage Call(string id = "call-1", string name = "weather") => new(ChatRole.Assistant,
        [new FunctionCallContent(id, name, new Dictionary<string, object?> { ["city"] = "Seattle" })]) { RawRepresentation = "stale framing" };

    internal static ChatMessage Result(object? result, string id = "call-1") => new(ChatRole.Tool, [new FunctionResultContent(id, result)]);
}