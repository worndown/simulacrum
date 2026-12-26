using System.Text.Json;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Integration.Tests.Providers;

internal static class DiscoveryTestSupport
{
    internal static string RequireApiKey(string variable)
    {
        string? apiKey = SystemUtil.GetEnvironmentVariableValue(variable);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Assert.Inconclusive($"{variable} is required for live model discovery.");
        }

        return apiKey;
    }

    internal static void AssertValidCatalog(IModelProvider provider)
    {
        Assert.IsNotEmpty(provider.SupportedModels);
        foreach (IModelInfo model in provider.SupportedModels)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(model.Publisher));
            Assert.IsFalse(string.IsNullOrWhiteSpace(model.Id));
            Assert.IsFalse(string.IsNullOrWhiteSpace(model.Name));
            Assert.IsTrue(model.ContextLength > 0);
            Assert.IsTrue(model.MaxTokens > 0);
            ReasoningValidation.ValidateModel(model);
        }
    }

    // Compare converted metadata with the exact pages returned during this refresh.
    internal sealed class DiscoveryHandler() : DelegatingHandler(new HttpClientHandler())
    {
        internal List<JsonElement> Pages { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            try
            {
                if (response.IsSuccessStatusCode)
                {
                    byte[] content = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                    this.Pages.Add(JsonSerializer.Deserialize<JsonElement>(content));
                }

                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }
}
