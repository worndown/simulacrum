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
    public void AzureCatalog_ReusesOpenAIRegistryDefinitions()
    {
        using ModelCacheTestDirectory cache = new();
        using AzureProvider provider = new("test-key", new Uri("https://azure.invalid/"), cache.Path);
        Assert.AreEqual(Provider.Azure, provider.Type);
        CollectionAssert.AreEqual(ModelRegistry.OpenAI.AllModels.ToArray(), provider.SupportedModels.ToArray());
        Assert.AreSame(ModelRegistry.OpenAI.Gpt54Mini, provider.SupportedModels.Single(m => m.Id == "gpt-5.4-mini"));
    }

    [TestMethod]
    [DataRow(ModelPublishers.OpenAI, typeof(OpenAIResponsesChatClient), "openai/v1/")]
    [DataRow(ModelPublishers.Anthropic, typeof(AnthropicMessagesChatClient), "anthropic/v1/")]
    [DataRow(ModelPublishers.DeepSeek, typeof(OpenAICompletionsChatClient), "openai/v1/")]
    public void Azure_RoutesCustomDeploymentByPublisher(string publisher, Type clientType, string path)
    {
        using ModelCacheTestDirectory cache = new();
        Uri endpoint = new("https://azure.invalid/resource/");
        using AzureProvider provider = new("test-key", endpoint, cache.Path);
        IModelInfo model = Model(publisher, "my-production-deployment");
        using IChatClient client = provider.GetChatClient(model);
        Assert.AreEqual(clientType, client.GetType());
        Assert.AreSame(model, client.GetService(typeof(IModelInfo)));
        ChatClientMetadata metadata = (ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!;
        Assert.AreEqual("Azure", metadata.ProviderName);
        Assert.AreEqual(new Uri(endpoint, path), metadata.ProviderUri);
        Assert.AreEqual(model.Id, metadata.DefaultModelId);
    }

    [TestMethod]
    public void Azure_AcceptsOtherPublisherRegistryEntriesAndRejectsUnsupportedPublisher()
    {
        using ModelCacheTestDirectory cache = new();
        using AzureProvider provider = new("test-key", new Uri("https://azure.invalid/"), cache.Path);
        using IChatClient anthropic = provider.GetChatClient(ModelRegistry.Anthropic.ClaudeSonnet55);
        using IChatClient deepSeek = provider.GetChatClient(ModelRegistry.DeepSeek.DeepSeek4Flash);
        Assert.IsInstanceOfType<AnthropicMessagesChatClient>(anthropic);
        Assert.IsInstanceOfType<OpenAICompletionsChatClient>(deepSeek);
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetChatClient(Model(ModelPublishers.Unknown, "gpt-deployment")));
    }

    [TestMethod]
    public void OpenAI_AcceptsHandWrittenDefinitionsOutsideDiscoveredCatalog()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[]}""");
        using HttpClient http = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenAIProvider provider = new("test-key", http, cache.Path);
        IModelInfo model = Model("OpenAI", "unregistered-model");
        using IChatClient client = provider.GetChatClient(model);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.AreSame(model, client.GetService(typeof(IModelInfo)));
        Assert.AreEqual("OpenAI", ((ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!).ProviderName);
        Assert.ThrowsExactly<ArgumentException>(() => provider.GetChatClient(Model(ModelPublishers.Anthropic, model.Id)));
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public void OpenRouter_PreservesRequestIdsAndAcceptsArbitraryPublishers()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson("""{"data":[{"id":"openai/custom-model","context_length":8192},{"id":"unqualified-model","context_length":4096}]}""");
        using HttpClient http = new(handler);
        using ModelCacheTestDirectory cache = new();
        using OpenRouterProvider provider = new("test-key", http, cache.Path);
        Assert.AreEqual("openai", provider.SupportedModels[0].Publisher);
        Assert.AreEqual("openai/custom-model", provider.SupportedModels[0].Id);
        Assert.AreEqual(ModelPublishers.Unknown, provider.SupportedModels[1].Publisher);
        IModelInfo custom = Model("new-publisher", "new-publisher/outside-catalog");
        using IChatClient client = provider.GetChatClient(custom);
        ChatClientMetadata metadata = (ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!;
        Assert.AreEqual("OpenRouter", metadata.ProviderName);
        Assert.AreEqual(custom.Id, metadata.DefaultModelId);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public void ProtocolClient_AttributesCustomHostIndependentlyOfPublisher()
    {
        IModelInfo model = Model(ModelPublishers.DeepSeek, "custom-model");
        using OpenAICompletionsChatClient client = new(new Uri("https://custom.invalid/v1/"), "test-key", model);
        Assert.AreEqual("custom.invalid", ((ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!).ProviderName);
        Assert.AreSame(model, client.GetService(typeof(IModelInfo)));
        Assert.IsNull(new SimulacrumChatException(model).Provider);
        Assert.AreEqual(Provider.Azure, new SimulacrumChatException(model, "error", null, Provider.Azure).Provider);
    }

    private static ModelInfo Model(string publisher, string id) =>
        new(publisher, id, id, 1024, 8192, Features.None, Modalities.Text, Modalities.Text);
}