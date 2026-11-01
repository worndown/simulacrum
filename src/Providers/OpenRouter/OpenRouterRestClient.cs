using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Simulacrum.AI.Providers;

/// <summary>Sends authenticated OpenRouter requests and deserializes JSON responses.</summary>
internal sealed class OpenRouterRestClient : IDisposable
{
    private static readonly Uri BaseUri = new("https://openrouter.ai/api/v1/");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string apiKey;
    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private bool disposed;

    public OpenRouterRestClient(string apiKey, HttpClient? httpClient = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("Missing OpenRouter API key.", nameof(apiKey));
        }

        this.apiKey = apiKey;
        this.httpClient = httpClient ?? new HttpClient();
        this.ownsHttpClient = httpClient is null;
    }

    public async Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string endpoint,
        object? body = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        ArgumentNullException.ThrowIfNull(method);
        cancellationToken.ThrowIfCancellationRequested();

        using HttpRequestMessage request = new(method, this.ResolveEndpoint(endpoint));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", this.apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: JsonOptions);
        }

        using HttpResponseMessage response = await this.httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        TResponse? result = await JsonSerializer.DeserializeAsync<TResponse>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
        if (result is null || result is JsonElement { ValueKind: JsonValueKind.Null } ||
            result is JsonDocument { RootElement.ValueKind: JsonValueKind.Null })
        {
            if (result is IDisposable disposable)
            {
                disposable.Dispose();
            }

            throw new JsonException("OpenRouter returned a JSON-null response.");
        }

        return result;
    }

    internal Uri ResolveEndpoint(string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        if (!Uri.TryCreate(BaseUri, endpoint, out Uri? uri) ||
            uri.Scheme != BaseUri.Scheme ||
            uri.Host != BaseUri.Host ||
            uri.Port != BaseUri.Port ||
            uri.UserInfo.Length != 0)
        {
            throw new ArgumentException("The endpoint must resolve to the OpenRouter HTTPS origin.", nameof(endpoint));
        }

        return uri;
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        if (this.ownsHttpClient)
        {
            this.httpClient.Dispose();
        }
    }
}
