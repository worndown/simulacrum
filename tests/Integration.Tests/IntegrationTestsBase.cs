using Simulacrum.AI.Extensions;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Integration.Tests;

public abstract class IntegrationTestsBase
{
    internal readonly TestResources Resources = new TestResources();

    /// <summary>
    /// Creates chat client using specified provider and model.
    /// </summary>
    /// <param name="provider">Requested provider.</param>
    /// <param name="modelId">Requested model id.</param>
    /// <returns>IChatClient instance.</returns>
    protected IChatClient CreateChatClient(Provider provider, string modelId)
    {
        using IAIProvider aiProvider = AIProviderFactory.Default.CreateProvider(provider);
        IModelInfo? modelInfo = aiProvider.SupportedModels.FirstOrDefault(model => model.Id == modelId);
        Assert.IsNotNull(modelInfo);
        IChatClient client = aiProvider.GetChatClient(modelInfo);
        Assert.IsNotNull(client.ModelInfo);
        return client;
    }
}

