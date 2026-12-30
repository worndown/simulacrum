using System.Text;
using LLama.Common;
using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class TextAttachmentTests
{
    [TestMethod]
    [DataRow(false, "text/plain")]
    [DataRow(true, "text/plain")]
    [DataRow(false, "text/csv")]
    [DataRow(true, "text/csv")]
    [DataRow(false, "text/html")]
    [DataRow(true, "text/html")]
    [DataRow(false, "application/json")]
    [DataRow(true, "application/json")]
    [DataRow(false, "application/xml")]
    [DataRow(true, "application/xml")]
    [DataRow(false, "APPLICATION/JSON; charset=\"UTF-8\"")]
    [DataRow(true, "APPLICATION/JSON; charset=\"UTF-8\"")]
    [DataRow(false, "Text/Plain; charset=utf8")]
    [DataRow(true, "Text/Plain; charset=utf8")]
    public async Task SupportedAttachments_PreserveReadableNamesAndUnicode(bool streaming, string mediaType)
    {
        const string text = "résumé 東京 😀\r\nSecond line\tvalue";
        DataContent attachment = Attachment(text, "résumé.txt", mediaType);
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        ChatResponse response = await Respond(client, streaming, [new ChatMessage(ChatRole.User, [attachment])]);
        Assert.AreEqual("Hello", response.Text);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(100L, response.Usage!.InputTokenCount);
        Assert.AreEqual(2L, response.Usage.OutputTokenCount);
        Assert.AreEqual($"\n\n[Attachment: \"résumé.txt\" ({mediaType})]\n{text}\n[End attachment: \"résumé.txt\"]\n\n",
            backend.FormattedHistory!.Messages[0].Content);
        LLamaTextAttachmentPart part = (LLamaTextAttachmentPart)backend.PreparedRequest!.Messages[0].Parts[0];
        Assert.AreEqual(text, part.Text);
        Assert.AreEqual(attachment.Name, part.Name);
        Assert.AreEqual(mediaType, part.MediaType);
        Assert.AreEqual(text, Encoding.UTF8.GetString(attachment.Data.Span));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MixedPartsAttachmentsAndHistory_PreserveOrder(bool streaming)
    {
        ChatMessage assistant = new(ChatRole.Assistant, [new TextReasoningContent("imported reasoning"), new TextContent("first"), new TextContent(" answer")]);
        ChatMessage user = new(ChatRole.User,
        [
            new TextContent("before"), Attachment("a,b\n1,2", "one.csv", "text/csv"),
            new TextContent("between"), Attachment("{\"city\":\"東京\"}", "two.json", "application/json"),
            new TextContent("after")
        ]);
        ChatMessage[] messages = [new(ChatRole.System, [new TextContent("sys"), new TextContent("tem")]), new(ChatRole.User, "old"), assistant, user];
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await Respond(client, streaming, messages, new ChatOptions { Instructions = "instructions" });
        ChatHistory history = backend.FormattedHistory!;
        CollectionAssert.AreEqual(new[] { AuthorRole.System, AuthorRole.User, AuthorRole.Assistant, AuthorRole.User }, history.Messages.Select(m => m.AuthorRole).ToArray());
        Assert.AreEqual("instructions\n\nsystem", history.Messages[0].Content);
        Assert.AreEqual("old", history.Messages[1].Content);
        Assert.AreEqual("first answer", history.Messages[2].Content);
        Assert.AreEqual("before\n\n[Attachment: \"one.csv\" (text/csv)]\na,b\n1,2\n[End attachment: \"one.csv\"]\n\nbetween\n\n[Attachment: \"two.json\" (application/json)]\n{\"city\":\"東京\"}\n[End attachment: \"two.json\"]\n\nafter", history.Messages[3].Content);
        Assert.HasCount(5, backend.PreparedRequest!.Messages[3].Parts);
        Assert.HasCount(3, assistant.Contents);
        Assert.HasCount(5, user.Contents);
        Assert.AreEqual("imported reasoning", ((TextReasoningContent)assistant.Contents[0]).Text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LeadingUtf8Bom_IsRemovedAndEmbeddedBomPreserved(bool streaming)
    {
        const string text = "東京\ufeff😀";
        byte[] bytes = [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(text)];
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await Respond(client, streaming, [new ChatMessage(ChatRole.User, [new DataContent(bytes, "text/plain")])]);
        LLamaTextAttachmentPart part = (LLamaTextAttachmentPart)backend.PreparedRequest!.Messages[0].Parts[0];
        Assert.AreEqual(text, part.Text);
        byte[] expected = [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(text)];
        CollectionAssert.AreEqual(expected, bytes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DataUrisEmptyAttachmentsAndQuotedNames_ArePreserved(bool streaming)
    {
        const string name = "line\n\"quoted\"\\file.txt";
        DataContent uri = new("data:text/plain;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes("😀 data"))) { Name = name };
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await Respond(client, streaming, [new ChatMessage(ChatRole.User, [uri, new DataContent(ReadOnlyMemory<byte>.Empty, "text/plain"), new DataContent(new byte[] { 0xef, 0xbb, 0xbf }, "text/plain")])]);
        Assert.AreEqual(name, ((LLamaTextAttachmentPart)backend.PreparedRequest!.Messages[0].Parts[0]).Name);
        string rendered = backend.FormattedHistory!.Messages[0].Content;
        StringAssert.Contains(rendered, "[Attachment: \"line\\n\\\"quoted\\\"\\\\file.txt\" (text/plain)]\n😀 data");
        StringAssert.Contains(rendered, "[Attachment: \"unnamed attachment\" (text/plain)]\n\n[End attachment:");
        Assert.DoesNotContain('\ufeff', rendered);
    }

    [TestMethod]
    [DataRow(false, "80")]
    [DataRow(true, "80")]
    [DataRow(false, "C0AF")]
    [DataRow(true, "C0AF")]
    [DataRow(false, "E282")]
    [DataRow(true, "E282")]
    [DataRow(false, "EDA080")]
    [DataRow(true, "EDA080")]
    [DataRow(false, "F4908080")]
    [DataRow(true, "F4908080")]
    [DataRow(false, "FFFE6100")]
    [DataRow(true, "FFFE6100")]
    [DataRow(false, "EFBB")]
    [DataRow(true, "EFBB")]
    public async Task InvalidUtf8_FailsBeforeBackendCreation(bool streaming, string hex)
    {
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            created++;
            return new ScriptedBackend();
        });
        SimulacrumChatException error = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() =>
            Respond(client, streaming, [new ChatMessage(ChatRole.User, [new DataContent(Convert.FromHexString(hex), "text/plain") { Name = "bad.txt" }])]));
        StringAssert.Contains(error.Message, "bad.txt");
        StringAssert.Contains(error.Message, "invalid UTF-8");
        Assert.IsInstanceOfType<DecoderFallbackException>(error.InnerException);
        Assert.AreEqual(0, created);
        Assert.AreEqual("Hello", (await Respond(client, streaming, [new ChatMessage(ChatRole.User, "valid")])).Text);
    }

    [TestMethod]
    [DataRow(false, "image/png")]
    [DataRow(true, "image/png")]
    [DataRow(false, "application/octet-stream")]
    [DataRow(true, "application/octet-stream")]
    [DataRow(false, "audio/wav")]
    [DataRow(true, "audio/wav")]
    [DataRow(false, "text/plain; charset=utf-16")]
    [DataRow(true, "text/plain; charset=utf-16")]
    public async Task UnsupportedMediaAndCharsets_FailClearly(bool streaming, string mediaType)
    {
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            created++;
            return new ScriptedBackend();
        });
        NotSupportedException error = await Assert.ThrowsExactlyAsync<NotSupportedException>(() =>
            Respond(client, streaming, [new ChatMessage(ChatRole.User, [Attachment("text", "bad.bin", mediaType)])]));
        StringAssert.Contains(error.Message, "bad.bin");
        Assert.AreEqual(0, created);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TypedAttachments_SurviveRawAssistantFraming(bool streaming)
    {
        ChatMessage assistant = new(ChatRole.Assistant,
            [new TextContent("before"), Attachment("important", "history.txt"), new TextContent("after")])
        {
            RawRepresentation = "stale raw framing",
            AdditionalProperties = new AdditionalPropertiesDictionary { [LLamaConverter.RawResponseProperty] = "stale saved framing" }
        };
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await Respond(client, streaming, [assistant, new ChatMessage(ChatRole.User, "follow up")]);
        string rendered = backend.FormattedHistory!.Messages[0].Content;
        Assert.IsTrue(rendered.StartsWith("before\n\n", StringComparison.Ordinal));
        StringAssert.Contains(rendered, "important");
        Assert.IsTrue(rendered.EndsWith("\n\nafter", StringComparison.Ordinal));
        Assert.IsFalse(rendered.Contains("stale", StringComparison.Ordinal));
        Assert.AreEqual("stale raw framing", assistant.RawRepresentation);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SavedReasoningFraming_SurvivesAttachmentContinuation(bool streaming)
    {
        const string raw = "<think>reason</think>answer";
        ChatMessage assistant = new(ChatRole.Assistant, [new TextReasoningContent("reason"), new TextContent("answer")])
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { [LLamaConverter.RawResponseProperty] = raw }
        };
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model("qwen35"), 4096, _ => backend);
        await Respond(client, streaming, [assistant, new ChatMessage(ChatRole.User, [Attachment("follow up", "question.txt")])]);
        Assert.AreEqual(raw, backend.FormattedHistory!.Messages[0].Content);
        Assert.IsInstanceOfType<LLamaReasoningPart>(backend.PreparedRequest!.Messages[0].Parts[0]);
        Assert.IsNull(assistant.RawRepresentation);
    }

    [TestMethod]
    [DataRow(false, 0, false)]
    [DataRow(true, 0, false)]
    [DataRow(false, 2, false)]
    [DataRow(true, 2, false)]
    [DataRow(false, 2, true)]
    [DataRow(true, 2, true)]
    [DataRow(false, 8, false)]
    [DataRow(true, 8, false)]
    public async Task RenderedTextAndAttachments_HaveEqualUsageAndStopping(bool streaming, int maximum, bool stop)
    {
        ChatMessage attachment = new(ChatRole.User, [new TextContent("read"), Attachment("東京 😀", "data.txt"), new TextContent("please")]);
        const string rendered = "read\n\n[Attachment: \"data.txt\" (text/plain)]\n東京 😀\n[End attachment: \"data.txt\"]\n\nplease";

        ScriptedBackend NewBackend() => new()
        {
            BatchSize = 32,
            PromptFormatter = history => new LLamaPrompt("USER:\n" + history.Messages[0].Content + "\nASSISTANT:", ""),

            // A deterministic tokenizer measures the actual rendered UTF-8 prompt.
            PromptTokenizer = prompt => Encoding.UTF8.GetBytes(prompt).Select(value => (LLamaToken)value).ToArray(),
            Tokens = [new ScriptedToken("answer <E"), new ScriptedToken("ND>"), new ScriptedToken("", true)]
        };

        ScriptedBackend withAttachment = NewBackend();
        ScriptedBackend withText = NewBackend();
        using LLamaChatClient first = new(LlamaTestSupport.Model(), 4096, _ => withAttachment);
        using LLamaChatClient second = new(LlamaTestSupport.Model(), 4096, _ => withText);
        ChatOptions options = new() { MaxOutputTokens = maximum, StopSequences = stop ? ["<END>"] : null };
        ChatResponse response = await Respond(first, streaming, [attachment], options);
        ChatResponse equivalent = await Respond(second, streaming, [new ChatMessage(ChatRole.User, rendered)], options);
        Assert.AreEqual(equivalent.Text, response.Text);
        Assert.AreEqual(equivalent.FinishReason, response.FinishReason);
        Assert.AreEqual((long)Encoding.UTF8.GetByteCount("USER:\n" + rendered + "\nASSISTANT:"), response.Usage!.InputTokenCount);
        Assert.AreEqual(equivalent.Usage!.InputTokenCount, response.Usage.InputTokenCount);
        Assert.AreEqual(equivalent.Usage.OutputTokenCount, response.Usage.OutputTokenCount);
        Assert.AreEqual(equivalent.Usage.TotalTokenCount, response.Usage.TotalTokenCount);
        Assert.AreEqual((long)Math.Min(maximum, 3), response.Usage.OutputTokenCount);
        Assert.AreEqual(stop || maximum >= 3 ? ChatFinishReason.Stop : ChatFinishReason.Length, response.FinishReason);
        Assert.AreEqual(stop ? "answer " : maximum == 0 ? "" : "answer <END>", response.Text);
        CollectionAssert.AreEqual(withText.Evaluations.Select(e => e.Position).ToArray(), withAttachment.Evaluations.Select(e => e.Position).ToArray());
        CollectionAssert.AreEqual(withText.Evaluations.Select(e => e.LogitsLast).ToArray(), withAttachment.Evaluations.Select(e => e.LogitsLast).ToArray());
        for (int i = 0; i < withText.Evaluations.Count; i++)
        {
            CollectionAssert.AreEqual(withText.Evaluations[i].Tokens, withAttachment.Evaluations[i].Tokens);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AttachmentContextOverflow_DoesNotEvaluateOrTruncate(bool streaming)
    {
        ScriptedBackend backend = new()
        {
            ContextSize = 10,
            PromptFormatter = history => new LLamaPrompt(history.Messages[0].Content, ""),
            PromptTokenizer = prompt => Encoding.UTF8.GetBytes(prompt).Select(value => (LLamaToken)value).ToArray()
        };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 10, _ => backend);
        await Assert.ThrowsExactlyAsync<ContextOverflowException>(() => Respond(client, streaming, [new ChatMessage(ChatRole.User, [Attachment("all the data", "data.txt")])]));
        StringAssert.Contains(backend.TokenizedPrompt!, "all the data");
        Assert.HasCount(0, backend.Evaluations);
        Assert.AreEqual(0, backend.Samples);
        Assert.IsTrue(backend.Disposed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ByteLimit_CountsHistoricalAttachmentsAndAllowsExactLimit(bool streaming)
    {
        ModelInfo model = new ModelInfo("test-model")
        {
            Publisher = ModelPublishers.Unknown,
            Name = "Test",
            MaxOutputTokens = 4096,
            ContextLength = 4096,
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Properties = new Dictionary<string, object> { ["llama.input_options"] = new LLamaInputOptions { MaxAttachmentBytes = 6 } },
            Capabilities = new ModelCapabilities { Chat = true, Functions = false },
            Reasoning = ReasoningCapabilities.None
        };
        ScriptedBackend backend = new();
        int created = 0;
        using LLamaChatClient client = new(model, 4096, _ =>
        {
            created++;
            return backend;
        });

        ChatMessage[] Messages(string second) =>
            [new(ChatRole.User, [Attachment("東京", "old.txt")]), new(ChatRole.Assistant, "ok"), new(ChatRole.User, [Attachment(second, "new.txt")])];

        SimulacrumChatException error = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Respond(client, streaming, Messages("x")));
        StringAssert.Contains(error.Message, "MaxAttachmentBytes");
        StringAssert.Contains(error.Message, "new.txt");
        Assert.AreEqual(0, created);
        await Respond(client, streaming, Messages(""));
        Assert.AreEqual(1, created);
    }

    internal static async Task<ChatResponse> Respond(IChatClient client, bool streaming,
        IEnumerable<ChatMessage> messages, ChatOptions? options = null)
    {
        if (!streaming)
        {
            return await client.GetResponseAsync(messages, options);
        }

        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, options))
        {
            updates.Add(update);
        }

        return updates.ToChatResponseWithRawRepresentation();
    }

    private static DataContent Attachment(string text, string? name, string mediaType = "text/plain")
        => new(Encoding.UTF8.GetBytes(text), mediaType) { Name = name };
}