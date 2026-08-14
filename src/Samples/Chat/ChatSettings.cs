using System.Text.Json;
using System.Text.Json.Serialization;
using Simulacrum.AI;

namespace Chat;

internal sealed record ChatSettings
{
    public Provider Provider { get; init; }

    public string ModelId { get; init; } = string.Empty;

    public string ApiKey { get; init; } = string.Empty;

    public string? Endpoint { get; init; }
}

internal sealed class ChatSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    public ChatSettingsStore(string? settingsPath = null)
    {
        this.SettingsPath = settingsPath ?? GetDefaultPath();
    }

    public string SettingsPath { get; }

    public async Task<ChatSettings?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(this.SettingsPath))
        {
            return null;
        }

        await using FileStream stream = File.OpenRead(this.SettingsPath);
        return await JsonSerializer.DeserializeAsync<ChatSettings>(stream, SerializerOptions, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAsync(ChatSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string directory = Path.GetDirectoryName(this.SettingsPath)
            ?? throw new InvalidOperationException("Settings path does not have a parent directory.");
        Directory.CreateDirectory(directory);

        await using FileStream stream = new(
            this.SettingsPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None);

        await JsonSerializer.SerializeAsync(stream, settings, SerializerOptions, cancellationToken).ConfigureAwait(false);
    }

    public static string GetDefaultPath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "Simulacrum.AI", "Chat", "settings.json");
    }
}

internal static class ChatSettingsValidator
{
    public static IReadOnlyList<string> Validate(ChatSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        List<string> errors = new();

        if (string.IsNullOrWhiteSpace(settings.ModelId))
        {
            errors.Add("Model id is required.");
        }

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            errors.Add("API key is required.");
        }

        if (settings.Provider == Provider.Azure && string.IsNullOrWhiteSpace(settings.Endpoint))
        {
            errors.Add("Endpoint is required for Azure.");
        }

        if (!ChatModelCatalog.TryGetModel(settings.Provider, settings.ModelId, out _))
        {
            errors.Add($"Model '{settings.ModelId}' is not valid for provider '{settings.Provider}'.");
        }

        if (!string.IsNullOrWhiteSpace(settings.Endpoint))
        {
            if (!Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out Uri? endpoint))
            {
                errors.Add("Endpoint must be an absolute URI.");
            }
            else if (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)
            {
                errors.Add("Endpoint must use http or https.");
            }
        }

        return errors;
    }

    public static ChatSettings Normalize(ChatSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? endpoint = string.IsNullOrWhiteSpace(settings.Endpoint)
            ? null
            : settings.Endpoint.Trim();

        if (settings.Provider == Provider.Google)
        {
            endpoint = null;
        }

        return settings with
        {
            ModelId = settings.ModelId.Trim(),
            ApiKey = settings.ApiKey.Trim(),
            Endpoint = endpoint
        };
    }
}
