using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Storage.Sqlite;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class CombinedAcceptanceTests
{
    [TestMethod]
    [DataRow("generic-json", false)]
    [DataRow("generic-json", true)]
    [DataRow("qwen-json", false)]
    [DataRow("qwen-json", true)]
    [DataRow("qwen-xml", false)]
    [DataRow("qwen-xml", true)]
    [DataRow("llama3-json", false)]
    [DataRow("llama3-json", true)]
    [DataRow("gpt-oss-harmony", false)]
    [DataRow("gpt-oss-harmony", true)]
    public async Task MediaToolConversation_SurvivesSqliteReopenAndContextProcessing(string profile, bool streaming)
    {
        List<ScriptedBackend> generations = [];
        List<ScriptedMediaBackend> media = [];
        List<ScriptedImage> images = [];
        List<ScriptedPdfDocument> documents = [];
        Queue<string> outputs = new([
            ToolStreamingTests.Call(profile), ToolStreamingTests.Answer(profile, "receipt ACCEPTED915"),
            ToolStreamingTests.Answer(profile, "red square; ORCHID742; ACCEPTED915")
        ]);
        ScriptedImageProcessor imageProcessor = new() { OnDecode = (_, _) => OwnImage(255) };
        ScriptedPdfProcessor pdfProcessor = new()
        {
            OnOpen = (_, _) =>
            {
                ScriptedPdfDocument document = new() { OnExtract = (_, _) => "", OnRender = (_, _) => OwnImage(42) };
                documents.Add(document);
                return document;
            }
        };
        IModelInfo basic = ToolStreamingTests.Model(profile);
        IModelInfo model = LlamaModelCapabilities.VerifyImages(basic, new ScriptedProjector());
        using LLamaChatClient client = new(model, 4096, _ =>
        {
            ScriptedMediaBackend embeddings = new();
            media.Add(embeddings);
            ScriptedBackend? backend = null;
            backend = new ScriptedBackend
            {
                Tokens = [new ScriptedToken(outputs.Dequeue()), new ScriptedToken("", true)], PromptFormatter = ImageTestSupport.Format,
                PromptFactory = (request, token) => LlamaPdfPreparedPrompt.Create(request, pdfProcessor,
                    (expanded, cancel) => LlamaImagePreparedPrompt.Create(backend!, embeddings, imageProcessor, expanded, cancel), token)
            };
            generations.Add(backend);
            return backend;
        });
        int invocations = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            Assert.AreEqual("Seattle", city);
            invocations++;
            return new { receipt = "ACCEPTED915", city };
        }, "weather");
        Conversation conversation = new(client) { AutoInvokeTools = false };
        ChatMessage user = new(ChatRole.User,
        [
            new TextContent("Use weather in Seattle after reading these attachments."),
            ImageTestSupport.Image(name: "red-square.png"), new TextContent("Scanned page:"),
            PdfTestSupport.Pdf(new[] { 2 }, name: "scanned.pdf")
        ]);
        ChatOptions options = new() { Tools = [function] };
        ChatResponse callResponse = streaming
            ? await conversation.CompleteStreamingAsync(user, options).ToChatResponseAsync()
            : (await conversation.CompleteAsync(user, options)).Single();
        Assert.AreEqual(0, invocations);
        Assert.AreEqual(ChatFinishReason.ToolCalls, callResponse.FinishReason);
        FunctionCallContent call = conversation.Messages[^1].Contents.OfType<FunctionCallContent>().Single();
        object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
        conversation = new Conversation(conversation.Id, conversation.Name, conversation.Path, conversation.CreatedAt, conversation.UpdatedAt,
            conversation.IsFavorite, conversation.IsArchived,
            conversation.Messages.Append(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)])), client);

        // Retain reasoning in storage, then strip it only from the outbound follow-up context.
        conversation.Messages[1].Contents.Insert(0, new TextReasoningContent("private scratchpad"));
        string dbPath = Path.Combine(Path.GetTempPath(), $"llama-combined-{Guid.NewGuid():N}.db");
        try
        {
            using (SqliteConversationStore store = await SqliteConversationStoreFactory.CreateAsync(dbPath))
            {
                await store.CreateAsync(conversation);
            }

            using SqliteConversationStore reopened = await SqliteConversationStoreFactory.CreateAsync(dbPath);
            ConversationData data = (await reopened.GetConversationAsync(conversation.Id))!;
            Assert.IsNotNull(data);
            Assert.IsNull(data.Messages[1].RawRepresentation);
            Assert.AreEqual(call.CallId, data.Messages[1].Contents.OfType<FunctionCallContent>().Single().CallId);
            DataContent[] attachments = data.Messages[0].Contents.OfType<DataContent>().ToArray();
            Assert.AreEqual("red-square.png", attachments[0].Name);
            Assert.AreEqual("scanned.pdf", attachments[1].Name);
            CollectionAssert.AreEqual(new byte[] { 255 }, attachments[0].Data.ToArray());
            Assert.AreEqual(2, ((JsonElement)attachments[1].AdditionalProperties!["llama.pdf.pages"]!).EnumerateArray().Single().GetInt32());
            FunctionResultContent loadedResult = data.Messages[2].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual(call.CallId, loadedResult.CallId);
            Assert.AreEqual("ACCEPTED915", ((JsonElement)loadedResult.Result!).GetProperty("receipt").GetString());
            ChatResponse final = await Respond(data.Messages, new ChatOptions { Tools = [function], ToolMode = ChatToolMode.None });
            StringAssert.Contains(final.Text, "ACCEPTED915");
            Conversation restored = new(data.Id, data.Name, data.Path, data.CreatedAt, data.UpdatedAt, data.IsFavorite, data.IsArchived,
                data.Messages.Concat(final.Messages), client)
            {
                AutoInvokeTools = false, ContextBuilder = new ContextBuilder([new StripReasoningProcessor()])
            };
            ChatMessage followUp = new(ChatRole.User, "Recall the image, scanned page, and tool receipt.");
            ChatResponse continued = streaming
                ? await restored.CompleteStreamingAsync(followUp).ToChatResponseAsync()
                : (await restored.CompleteAsync(followUp)).Single();
            Assert.AreEqual("red square; ORCHID742; ACCEPTED915", continued.Text);
            Assert.IsTrue(restored.Messages[1].Contents.OfType<TextReasoningContent>().Any());
            Assert.IsFalse(generations[^1].PreparedRequest!.Messages.SelectMany(m => m.Parts).OfType<LlamaReasoningPart>().Any());
            Assert.AreEqual(1, invocations);
            Assert.IsEmpty(outputs);
            Assert.HasCount(3, generations);
            Assert.AreEqual(3, imageProcessor.Calls);
            Assert.AreEqual(3, pdfProcessor.Calls);
            foreach (ScriptedPdfDocument document in documents)
            {
                CollectionAssert.AreEqual(new[] { 2 }, document.ExtractedPages);
                Assert.AreEqual(2, document.RenderedPages.Single().Page);
                Assert.AreEqual(1, document.DisposeCalls);
            }

            Assert.IsTrue(images.All(image => image.DisposeCalls == 1));
            Assert.IsTrue(generations.All(backend => backend.Disposed));
            foreach (ScriptedMediaBackend embeddings in media)
            {
                Assert.HasCount(2, embeddings.Pixels);
                Assert.AreEqual(255, embeddings.Pixels[0][0]);
                Assert.AreEqual(42, embeddings.Pixels[1][0]);
                Assert.IsTrue(embeddings.Chunks.Disposed);
                Assert.HasCount(2, embeddings.Lifetime);
                StringAssert.Contains(embeddings.Prompt!, "red-square.png");
                StringAssert.Contains(embeddings.Prompt!, "PDF page 2");
                Assert.IsLessThan(embeddings.Prompt!.IndexOf("PDF page 2", StringComparison.Ordinal), embeddings.Prompt.IndexOf("red-square.png", StringComparison.Ordinal));
            }

            StringAssert.Contains(media[1].Prompt!, "ACCEPTED915");
            StringAssert.Contains(media[2].Prompt!, "ACCEPTED915");
        }
        finally
        {
            using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = dbPath, ForeignKeys = true }.ToString());
            SqliteConnection.ClearPool(connection);
            foreach (string suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(dbPath + suffix);
            }
        }

        ScriptedImage OwnImage(byte pixel)
        {
            ScriptedImage image = new() { RgbPixels = new byte[] { pixel, 0, 0 } };
            images.Add(image);
            return image;
        }

        Task<ChatResponse> Respond(IEnumerable<ChatMessage> messages, ChatOptions responseOptions) => streaming
            ? client.GetStreamingResponseAsync(messages, responseOptions).ToChatResponseAsync()
            : client.GetResponseAsync(messages, responseOptions);
    }
}