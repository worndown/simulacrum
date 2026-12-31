using Simulacrum.AI.Core.Utilities;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;

namespace Simulacrum.AI.Integration.Tests.Providers.Azure;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class AzureDiscoveryTests
{
    [TestMethod]
    public async Task Models_Discovery()
    {
        string? endpoint = SystemUtil.GetEnvironmentVariableValue("FOUNDRY_PROJECT_ENDPOINT");
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            Assert.Inconclusive("FOUNDRY_PROJECT_ENDPOINT is required for live Azure discovery. Install Azure CLI and run az login.");
        }

        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(
            Provider.Azure,
            new CloudProviderOptions
            {
                FoundryProjectEndpoint = new Uri(endpoint)
            });

        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(60));
        IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync(cancellationToken: cancellation.Token).ConfigureAwait(false);
        AssertValidCatalog(models);
    }
}
