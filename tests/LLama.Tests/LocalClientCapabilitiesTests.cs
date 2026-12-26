using System.Text;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class LocalClientCapabilitiesTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PhiReasoning_SeparatesReasoningAndAnswer(bool streaming)
    {
        Util.ConfigureLogging();
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IModelInfo discovery = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == "Phi-4-mini-reasoning-BF16");
        using IChatClient client = provider.GetChatClient(discovery, 8192, gpuLayerCount: -1);
        IModelInfo effective = (IModelInfo)client.GetService(typeof(IModelInfo))!;
        Assert.AreEqual("phi3", effective.Properties!["arch"]);

        ChatMessage[] messages = [new(ChatRole.User, "There are three sisters in the room: Mary, Kathy and Kim. Mary is reading a book. Kathy is playing chess. What Kim is doing?")];
        ChatOptions options = new() { MaxOutputTokens = discovery.MaxTokens, Seed = 42 };

        ChatResponse response = streaming
            ? (await Collect(client.GetStreamingResponseAsync(messages, options))).ToChatResponseWithRawRepresentation()
            : await client.GetResponseAsync(messages, options);
        Assert.HasCount(1, response.Messages);
        ChatMessage message = response.Messages[0];
        Assert.HasCount(2, message.Contents);
        Assert.IsInstanceOfType<TextReasoningContent>(message.Contents[0]);
        Assert.IsInstanceOfType<TextContent>(message.Contents[1]);
        Assert.IsFalse(string.IsNullOrWhiteSpace(message.ReasoningText));
        Assert.IsFalse(string.IsNullOrWhiteSpace(message.Text));
        Assert.IsFalse(message.Text.Contains("<think>", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(message.Text.Contains("</think>", StringComparison.OrdinalIgnoreCase));
        string raw = (string)message.RawRepresentation!;
        StringAssert.Contains(raw, "<think>");
        StringAssert.Contains(raw, "</think>");
    }

    [TestMethod]
    public async Task LoadedTextClient_VerifiesCapabilitiesAndGeneratesInBothModes()
    {
        Util.ConfigureLogging();
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IModelInfo discovery = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == "Llama-3.2-3B-Instruct-BF16");
        IReadOnlyList<IModelInfo> oldCatalogSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<IModelInfo> oldCatalog = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).ToArray();
        using IChatClient client = provider.GetChatClient(discovery, 4096, gpuLayerCount: -1);
        IModelInfo effective = (IModelInfo)client.GetService(typeof(IModelInfo))!;
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        Assert.AreSame(effective.Properties!["llama.capabilities"], report);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Text.Verification);
        Assert.IsTrue(report.Text.IsSupported);
        Assert.IsFalse(report.Image.IsSupported);
        Assert.AreSame(effective, (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == discovery.Id));
        Assert.AreNotSame(oldCatalogSnapshot, (await provider.GetModelsAsync()));
        Assert.AreEqual(LLamaVerificationStatus.Unverified, ((LLamaCapabilityReport)discovery.Properties!["llama.capabilities"]).Text.Verification);
        foreach (bool streaming in new[] { false, true })
        {
            ChatMessage[] messages = [new(ChatRole.User, "Say hello.")];
            ChatOptions options = new() { MaxOutputTokens = 1, Temperature = 0, Seed = 42 };
            ChatResponse response = streaming
                ? (await Collect(client.GetStreamingResponseAsync(messages, options))).ToChatResponseWithRawRepresentation()
                : await client.GetResponseAsync(messages, options);
            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
            Assert.AreEqual(1L, response.Usage!.OutputTokenCount);
            Assert.IsGreaterThan(0L, response.Usage.InputTokenCount!.Value);
        }
    }

    [TestMethod]
    public async Task TextAttachments_MatchRenderedTextInBothModes()
    {
        Util.ConfigureLogging();
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IModelInfo model = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == "Llama-3.2-3B-Instruct-BF16");
        using IChatClient client = provider.GetChatClient(model, 4096, gpuLayerCount: -1);
        ChatMessage attachment = new(ChatRole.User,
        [
            new TextContent("Which city is listed? Answer with the city name. "),
            new DataContent(Encoding.UTF8.GetBytes("city,country\nSeattle,USA"), "text/csv") { Name = "cities.csv" }
        ]);
        const string rendered = "Which city is listed? Answer with the city name. \n\n[Attachment: \"cities.csv\" (text/csv)]\ncity,country\nSeattle,USA\n[End attachment: \"cities.csv\"]\n\n";
        ChatOptions options = new() { MaxOutputTokens = 16, Temperature = 0, Seed = 42 };
        ChatResponse? baseline = null;
        foreach (bool streaming in new[] { false, true })
        {
            ChatResponse attached = streaming
                ? (await Collect(client.GetStreamingResponseAsync([attachment], options))).ToChatResponseWithRawRepresentation()
                : await client.GetResponseAsync([attachment], options);
            ChatResponse text = streaming
                ? (await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, rendered)], options))).ToChatResponseWithRawRepresentation()
                : await client.GetResponseAsync([new ChatMessage(ChatRole.User, rendered)], options);
            StringAssert.Contains(attached.Text, "Seattle");
            Assert.AreEqual(text.Messages[0].RawRepresentation, attached.Messages[0].RawRepresentation);
            Assert.AreEqual(text.Usage!.InputTokenCount, attached.Usage!.InputTokenCount);
            Assert.AreEqual(text.Usage.OutputTokenCount, attached.Usage.OutputTokenCount);
            Assert.AreEqual(text.FinishReason, attached.FinishReason);
            if (baseline is not null)
            {
                Assert.AreEqual(baseline.Messages[0].RawRepresentation, attached.Messages[0].RawRepresentation);
                Assert.AreEqual(baseline.Usage!.InputTokenCount, attached.Usage.InputTokenCount);
                Assert.AreEqual(baseline.Usage.OutputTokenCount, attached.Usage.OutputTokenCount);
            }

            baseline = attached;
        }
    }

    [TestMethod]
    public async Task TextOnlyPdf_MatchesExpandedPromptAndRejectsScannedPages()
    {
        Util.ConfigureLogging();
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IModelInfo model = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == "Llama-3.2-3B-Instruct-BF16");
        using IChatClient client = provider.GetChatClient(model, 4096, gpuLayerCount: -1);
        const string question = "What is the delivery city? Answer with the city name only. ";
        ChatMessage attachment = new(ChatRole.User, [new TextContent(question), PdfTestSupport.Pdf(new[] { 1 }, PdfTestSupport.Fixture())]);
        IModelInfo effective = (IModelInfo)client.GetService(typeof(IModelInfo))!;
        ScriptedBackend prepared = PdfTestSupport.Backend(new LLamaPdfProcessor(16_000_000));
        using (ILLamaPreparedPrompt prompt = prepared.PreparePrompt(LLamaRequest.Create(effective, [attachment]), default))
        {
        }

        string rendered = prepared.FormattedHistory!.Messages[0].Content;
        ChatOptions options = new() { MaxOutputTokens = 32, Temperature = 0, Seed = 42 };
        ChatResponse? baseline = null;
        foreach (bool streaming in new[] { false, true })
        {
            ChatResponse pdf = streaming
                ? (await Collect(client.GetStreamingResponseAsync([attachment], options))).ToChatResponseWithRawRepresentation()
                : await client.GetResponseAsync([attachment], options);
            ChatResponse text = streaming
                ? (await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, rendered)], options))).ToChatResponseWithRawRepresentation()
                : await client.GetResponseAsync([new ChatMessage(ChatRole.User, rendered)], options);
            StringAssert.Contains(pdf.Text, "Seattle");
            Assert.AreEqual(text.Messages[0].RawRepresentation, pdf.Messages[0].RawRepresentation);
            Assert.AreEqual(text.Usage!.InputTokenCount, pdf.Usage!.InputTokenCount);
            Assert.AreEqual(text.Usage.OutputTokenCount, pdf.Usage.OutputTokenCount);
            Assert.AreEqual(text.FinishReason, pdf.FinishReason);
            if (baseline is not null)
            {
                Assert.AreEqual(baseline.Messages[0].RawRepresentation, pdf.Messages[0].RawRepresentation);
                Assert.AreEqual(baseline.Usage!.InputTokenCount, pdf.Usage.InputTokenCount);
                Assert.AreEqual(baseline.Usage.OutputTokenCount, pdf.Usage.OutputTokenCount);
            }

            baseline = pdf;
            SimulacrumChatException error = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(async () =>
            {
                ChatMessage[] scanned = [new(ChatRole.User, [PdfTestSupport.Pdf(new[] { 2 }, PdfTestSupport.Fixture())])];
                if (streaming)
                {
                    await Collect(client.GetStreamingResponseAsync(scanned, options));
                }
                else
                {
                    await client.GetResponseAsync(scanned, options);
                }
            });
            StringAssert.Contains(error.Message, "require vision");
            Console.WriteLine($"Text-only PDF: {pdf.Text}; usage: {pdf.Usage.InputTokenCount}/{pdf.Usage.OutputTokenCount}; finish: {pdf.FinishReason}; scanned rejection: {error.Message}");
        }
    }

    private static async Task<List<ChatResponseUpdate>> Collect(IAsyncEnumerable<ChatResponseUpdate> stream)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in stream)
        {
            updates.Add(update);
        }

        return updates;
    }
}