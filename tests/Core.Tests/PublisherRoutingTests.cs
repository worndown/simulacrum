using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.Azure;
using Simulacrum.AI.Providers.OpenAI;
using Simulacrum.AI.Providers.OpenRouter;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class PublisherRoutingTests
{
    [TestMethod]
    public async Task AzureCatalog_RequiresExplicitDeploymentDefinitions()
    {
        using AzureModelProvider provider = new("test-key", new Uri("https://azure.invalid/"));
        NotSupportedException error = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => provider.GetModelsAsync());
        StringAssert.Contains(error.Message, "CloudProviderOptions.Models");
        using IChatClient client = provider.GetChatClient(Model(ModelPublishers.Anthropic, "production-deployment"));
        Assert.IsInstanceOfType<OpenAIResponsesChatClient>(client);
    }

    [TestMethod]
    public void OpenAI_AcceptsHandWrittenDefinitionsOutsideDiscoveredCatalog()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient http = new(handler);
        using OpenAIModelProvider provider = new("test-key", http);
        ModelInfo model = Model("OpenAI", "unregistered-model");
        using IChatClient client = provider.GetChatClient(model);
        Assert.AreSame(model, client.GetService(typeof(ModelInfo)));
        Assert.AreEqual("OpenAI", ((ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!).ProviderName);
        using IChatClient conflicting = provider.GetChatClient(Model(ModelPublishers.Anthropic, model.Id));
        Assert.IsInstanceOfType<OpenAIResponsesChatClient>(conflicting);
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public async Task OpenRouter_PreservesRequestIdsAndAcceptsArbitraryPublishers()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[{"id":"openai/custom-model","context_length":8192},{"id":"unqualified-model","context_length":4096}]}""");
        using HttpClient http = new(handler);
        using OpenRouterModelProvider provider = new("test-key", http);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.AreEqual("openai", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0].Publisher);
        Assert.AreEqual("openai/custom-model", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0].Id);
        Assert.AreEqual(ModelPublishers.Unknown, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[1].Publisher);
        ModelInfo custom = Model("new-publisher", "new-publisher/outside-catalog");
        using IChatClient client = provider.GetChatClient(custom);
        ChatClientMetadata metadata = (ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!;
        Assert.AreEqual("OpenRouter", metadata.ProviderName);
        Assert.AreEqual(custom.Id, metadata.DefaultModelId);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public void ProtocolClient_AttributesCustomHostIndependentlyOfPublisher()
    {
        ModelInfo model = Model(ModelPublishers.DeepSeek, "custom-model");
        using OpenAICompletionsChatClient client = new(new Uri("https://custom.invalid/v1/"), "test-key", model);
        Assert.AreEqual("custom.invalid", ((ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!).ProviderName);
        Assert.AreSame(model, client.GetService(typeof(ModelInfo)));
        Assert.IsNull(new SimulacrumChatException(model).Provider);
        Assert.AreEqual(Provider.Azure, new SimulacrumChatException(model, "error", null, Provider.Azure).Provider);
    }

    private static ModelInfo Model(string publisher, string id) =>
        new ModelInfo(id)
        {
            Publisher = publisher,
            Name = id,
            MaxOutputTokens = 1024,
            ContextLength = 8192,
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Capabilities = new ModelCapabilities { Chat = true, Functions = false },
            Reasoning = ReasoningCapabilities.None
        };
}