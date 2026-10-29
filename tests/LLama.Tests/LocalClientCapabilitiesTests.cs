using Microsoft.Extensions.AI;
using Simulacrum.AI;

namespace Llama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class LocalClientCapabilitiesTests
{
    [TestMethod]
    public async Task LoadedTextClientVerifiesCapabilitiesRefreshesCatalogAndGeneratesInBothModes()
    {
        Util.ConfigureLogging();
        using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.LLama);
        IModelInfo discovery = provider.SupportedModels.Single(m => m.Id == "Llama-3.2-3B-Instruct-bf16");
        IReadOnlyList<IModelInfo> oldCatalog = provider.SupportedModels;
        using IChatClient client = provider.GetChatClient(discovery, 4096, gpuLayerCount: -1);
        IModelInfo effective = (IModelInfo)client.GetService(typeof(IModelInfo))!;
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        Assert.AreSame(effective.Properties!["llama.capabilities"], report);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Text.Verification);
        Assert.IsTrue(report.Text.IsSupported);
        Assert.IsFalse(report.Image.IsSupported);
        Assert.AreSame(effective, provider.SupportedModels.Single(m => m.Id == discovery.Id));
        Assert.AreNotSame(oldCatalog, provider.SupportedModels);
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

    private static async Task<List<ChatResponseUpdate>> Collect(IAsyncEnumerable<ChatResponseUpdate> stream)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in stream) updates.Add(update);
        return updates;
    }
}
