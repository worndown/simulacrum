using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
using Azure.AI.Projects;
using global::Azure.Core;
using global::Azure.Identity;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.Azure;

/// <summary>
/// Azure inference with optional Foundry deployment discovery or a configured catalog.
/// </summary>
internal class AzureModelProvider : CloudModelProvider, IModelProvider
{
    private readonly Lazy<AIProjectClient>? projectClient;

    /// <summary>
    /// Initializes a provider using inference and optional project settings from the environment.
    /// </summary>
    public AzureModelProvider()
        : this(new CloudProviderOptions
        {
            FoundryProjectEndpoint = SystemUtil.GetEnvironmentVariableValue("FOUNDRY_PROJECT_ENDPOINT") is { Length: > 0 } value
                ? new Uri(value, UriKind.Absolute) : null
        })
    {
    }

    /// <summary>
    /// Initializes API-key inference without opting into discovery from the environment.
    /// </summary>
    public AzureModelProvider(string apiKey, Uri endpoint)
        : this(new CloudProviderOptions { ApiKey = apiKey, Endpoint = endpoint })
    {
    }

    /// <summary>
    /// Initializes independent inference and discovery configuration. Test dependencies remain internal.
    /// </summary>
    internal AzureModelProvider(CloudProviderOptions options, HttpClient? httpClient = null,
        TokenCredential? credential = null, PipelineTransport? discoveryTransport = null)
        : base(Provider.Azure, options, httpClient)
    {
        if (options.FoundryProjectEndpoint is { } endpoint)
        {
            ValidateProjectEndpoint(endpoint);
            this.projectClient = new Lazy<AIProjectClient>(() => new AIProjectClient(endpoint,
                credential ?? new AzureCliCredential(), new AIProjectClientOptions
                {
                    Transport = discoveryTransport ?? (httpClient is null ? null : new HttpClientPipelineTransport(httpClient))
                }));
        }
    }

    /// <summary>
    /// The SDK client and credential do not own disposable resources supplied by the caller.
    /// </summary>
    public void Dispose()
    {
    }

    private static void ValidateProjectEndpoint(Uri endpoint)
    {
        if (endpoint.IsAbsoluteUri && endpoint.Scheme == Uri.UriSchemeHttps &&
            string.IsNullOrEmpty(endpoint.UserInfo) && string.IsNullOrEmpty(endpoint.Query) && string.IsNullOrEmpty(endpoint.Fragment))
        {
            string[] segments = endpoint.AbsolutePath.TrimEnd('/').Split('/');
            if (segments.Length == 4 && segments[1] == "api" && segments[2] == "projects")
            {
                string project = Uri.UnescapeDataString(segments[3]);
                if (!string.IsNullOrWhiteSpace(project) && !project.Any(character => char.IsWhiteSpace(character) || character is '/' or '\\'))
                {
                    return;
                }
            }
        }

        throw new ArgumentException(
            "FoundryProjectEndpoint must be an absolute HTTPS project endpoint such as " +
            "https://resource.services.ai.azure.com/api/projects/project, without credentials, query strings or fragments.",
            nameof(CloudProviderOptions.FoundryProjectEndpoint));
    }

    /// <summary>
    /// Preserves deployment identifiers and raw service metadata without inferring capabilities or routing.
    /// </summary>
    internal static ModelInfo ConvertDeployment(ModelDeployment model)
    {
        if (string.IsNullOrWhiteSpace(model.Name))
        {
            throw new JsonException("Foundry model deployments must contain non-empty deployment identifiers.");
        }

        Dictionary<string, object> properties = [];
        if (model.ModelVersion is { } version) properties["modelVersion"] = version;
        if (model.ConnectionName is { } connection) properties["connectionName"] = connection;
        if (model.Capabilities is { } capabilities) properties["capabilities"] = capabilities;

        return new ModelInfo(model.Name)
        {
            Name = string.IsNullOrWhiteSpace(model.ModelName) ? model.Name : model.ModelName,
            Publisher = string.IsNullOrWhiteSpace(model.ModelPublisher) ? null : model.ModelPublisher,
            Properties = properties.Count == 0 ? null : properties
        };
    }

    /// <summary>
    /// Lists every Foundry page only when discovery is explicitly requested without a configured catalog.
    /// </summary>
    protected override async Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        if (this.projectClient is null)
        {
            throw new NotSupportedException(
                "Azure discovery requires CloudProviderOptions.FoundryProjectEndpoint and Azure CLI authentication (az login), " +
                "or an explicitly configured CloudProviderOptions.Models catalog.");
        }

        try
        {
            List<ModelInfo> models = [];
            await foreach (AIProjectDeployment deployment in this.projectClient.Value.Deployments
                .GetDeploymentsAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (deployment is ModelDeployment model)
                {
                    models.Add(ConvertDeployment(model));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return models;
        }
        catch (AuthenticationFailedException error)
        {
            throw new InvalidOperationException(
                "Foundry discovery could not authenticate with Azure CLI. Install Azure CLI, run az login to sign in or renew " +
                "an expired login, and select the correct account with az account set --subscription <subscription>.", error);
        }
        catch (ClientResultException error) when (error.Status == 401)
        {
            throw new InvalidOperationException(
                "Foundry discovery authentication was rejected (401). Install Azure CLI if needed, run az login again, " +
                "and select the correct tenant/account for this project.", error);
        }
        catch (ClientResultException error) when (error.Status == 403)
        {
            throw new InvalidOperationException(
                "Foundry discovery was forbidden (403). The Azure CLI account needs permission to list deployments in this project. " +
                "Check project access and the account selected by az login and az account set --subscription <subscription>.", error);
        }
    }
}
