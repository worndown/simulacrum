using System.Text.Json;
using Google.GenAI;
using Google.GenAI.Types;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.Google;
using static Simulacrum.AI.Integration.Tests.Providers.DiscoveryTestSupport;
using GoogleModel = Google.GenAI.Types.Model;

namespace Simulacrum.AI.Integration.Tests.Providers.Google;

[TestClass]
[TestCategory("Integration")]
[TestCategory("CloudIntegration")]
public sealed class GoogleDiscoveryTests
{
    [TestMethod]
    public async Task Models_RefreshSupportedCloudMetadataAndRestoreOffline()
    {
        string apiKey = RequireApiKey("GEMINI_API_KEY");
        using ModelCacheTestDirectory directory = new();
        using GoogleProvider provider = new(apiKey, directory.Path, () => new Client(
            vertexAI: false,
            apiKey: apiKey,
            httpOptions: new HttpOptions { RetryOptions = new HttpRetryOptions { Attempts = 1 } },
            clientOptions: new ClientOptions
            {
                HttpClientFactory = () => new HttpClient { Timeout = TimeSpan.FromSeconds(30) }
            }));
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(30));
        await provider.RefreshModelsAsync(cancellation.Token);
        AssertValidCatalog(provider);

        GoogleModel[] sources = ReadCachePayload(directory).Deserialize<GoogleModel[]>(ModelCatalogCache.JsonOptions)!;
        foreach (IModelInfo model in provider.SupportedModels)
        {
            GoogleModel source = sources.Single(entry => entry.Name == "models/" + model.Id || entry.Name == model.Id);
            IModelInfo? registered = Core.ModelRegistry.Google.AllModels.FirstOrDefault(entry => entry.Id == model.Id);
            Assert.IsTrue(source.SupportedActions!.Contains("generateContent", StringComparer.Ordinal));
            Assert.IsFalse(model.Id.Contains("preview", StringComparison.Ordinal));
            Assert.IsFalse(model.Id.Contains("embedding", StringComparison.Ordinal));
            Assert.AreEqual(string.IsNullOrWhiteSpace(source.DisplayName) ? model.Id : source.DisplayName, model.Name);
            Assert.AreEqual(source.InputTokenLimit ?? registered!.ContextLength, model.ContextLength);
            Assert.AreEqual(source.OutputTokenLimit ?? registered!.MaxTokens, model.MaxTokens);
        }

        using GoogleProvider restored = new(apiKey, directory.Path,
            () => throw new AssertFailedException("A usable cache must not create an SDK client."));
        AssertRestoredCatalog(provider, restored);
    }
}