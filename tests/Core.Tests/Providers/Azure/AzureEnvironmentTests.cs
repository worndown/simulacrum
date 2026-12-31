using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Tests.Converters;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests.Providers.Azure;

[TestClass]
[TestCategory("Unit")]
[DoNotParallelize]
public sealed class AzureEnvironmentTests
{
    [TestMethod]
    public async Task OnlyParameterlessFactory_ReadsProjectEnvironment()
    {
        using EnvironmentSettings environment = new("https://foundry.invalid/api/projects/environment");
        using IModelProvider automatic = ModelProviderFactory.Default.CreateProvider(Provider.Azure);
        using IChatClient chat = automatic.GetChatClient("id");
        Assert.AreEqual("environment.invalid", ((ChatClientMetadata)chat.GetService(typeof(ChatClientMetadata))!).ProviderUri!.Host);

        foreach (IModelProvider explicitProvider in new[]
        {
            ModelProviderFactory.Default.CreateProvider(Provider.Azure, new CloudProviderOptions()),
            ModelProviderFactory.Default.CreateProvider(Provider.Azure, "explicit-key", new Uri("https://explicit.invalid/"))
        })
        {
            using (explicitProvider)
            {
                NotSupportedException error = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => explicitProvider.GetModelsAsync());
                StringAssert.Contains(error.Message, "FoundryProjectEndpoint");
                StringAssert.Contains(error.Message, "CloudProviderOptions.Models");
            }
        }

        // An invalid project variable proves the parameterless factory reads it without invoking authentication.
        Environment.SetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT", "https://resource.invalid/");
        Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider(Provider.Azure));
        using IModelProvider explicitProject = ModelProviderFactory.Default.CreateProvider(Provider.Azure, new CloudProviderOptions
        {
            FoundryProjectEndpoint = new Uri("https://foundry.invalid/api/projects/explicit"), Models = []
        });
        Assert.IsEmpty(await explicitProject.GetModelsAsync());
    }

    [TestMethod]
    public void ParameterlessFactory_AllowsDiscoveryWithoutApiKey()
    {
        using EnvironmentSettings environment = new("https://foundry.invalid/api/projects/environment");
        Environment.SetEnvironmentVariable("AZURE_OPENAI_API_KEY", " ");
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.Azure);
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetChatClient("id"));
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetEmbeddingGenerator("id"));
        Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider(Provider.Azure, new CloudProviderOptions()));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task InferenceOptions_OverrideIndividualEnvironmentFallbacks(bool explicitKey, bool explicitEndpoint)
    {
        using EnvironmentSettings environment = new("invalid-and-ignored");
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(CloudRequestTests.Success("Responses", false)));
        using HttpClient http = new(handler);
        using IModelProvider provider = ((ModelProviderFactory)ModelProviderFactory.Default).CreateProvider(Provider.Azure, new CloudProviderOptions
        {
            ApiKey = explicitKey ? "explicit-key" : null,
            Endpoint = explicitEndpoint ? new Uri("https://explicit.invalid/") : null
        }, http);
        using IChatClient chat = provider.GetChatClient("deployment");
        await chat.GetResponseAsync([new(ChatRole.User, "hello")]);
        Assert.AreEqual(explicitEndpoint ? "explicit.invalid" : "environment.invalid", handler.Requests.Single().Uri!.Host);
        Assert.AreEqual("Bearer " + (explicitKey ? "explicit-key" : "environment-key"), handler.Requests.Single().Authorization);
    }

    [TestMethod]
    public void MissingInferenceCredentials_StillFailAtConstructionWithoutProject()
    {
        using EnvironmentSettings environment = new(null);
        Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider(Provider.Azure,
            new CloudProviderOptions { ApiKey = "", Endpoint = new Uri("https://resource.invalid/") }));
        using IModelProvider incomplete = ModelProviderFactory.Default.CreateProvider(Provider.Azure, new CloudProviderOptions
        {
            ApiKey = "", FoundryProjectEndpoint = new Uri("https://foundry.invalid/api/projects/project"), Models = []
        });
        Assert.ThrowsExactly<InvalidOperationException>(() => incomplete.GetChatClient("id"));
    }

    private sealed class EnvironmentSettings : IDisposable
    {
        private readonly Dictionary<string, string?> previous = new[]
        {
            "FOUNDRY_PROJECT_ENDPOINT", "AZURE_OPENAI_API_KEY", "AZURE_OPENAI_ENDPOINT"
        }.ToDictionary(variable => variable, Environment.GetEnvironmentVariable);

        internal EnvironmentSettings(string? project)
        {
            Environment.SetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT", project);
            Environment.SetEnvironmentVariable("AZURE_OPENAI_API_KEY", "environment-key");
            Environment.SetEnvironmentVariable("AZURE_OPENAI_ENDPOINT", "https://environment.invalid/");
        }

        public void Dispose()
        {
            foreach ((string variable, string? value) in this.previous) Environment.SetEnvironmentVariable(variable, value);
        }
    }
}
