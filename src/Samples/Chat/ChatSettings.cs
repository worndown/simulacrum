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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ChatProtocol? ChatProtocol { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxOutputTokens { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelInfo? Model { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelsDirectoryPath { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelPath { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ContextSize { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GpuLayerCount { get; init; }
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

    public static string GetDefaultPath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "Simulacrum.AI", "Chat", "settings.json");
    }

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
}

internal static class ChatSettingsValidator
{
    public static IReadOnlyList<string> Validate(ChatSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        List<string> errors = new();

        if (!Enum.IsDefined(settings.Provider))
        {
            errors.Add("Unknown provider.");
        }

        if (string.IsNullOrWhiteSpace(settings.ModelId))
        {
            errors.Add("Model id is required.");
        }

        if (settings.MaxOutputTokens is <= 0)
        {
            errors.Add("Max output tokens must be positive.");
        }

        if (settings.Provider == Provider.LLama)
        {
            if (string.IsNullOrWhiteSpace(settings.ModelsDirectoryPath) || !Directory.Exists(settings.ModelsDirectoryPath))
            {
                errors.Add("Models directory must identify an existing directory.");
            }

            if (string.IsNullOrWhiteSpace(settings.ModelPath) || !File.Exists(settings.ModelPath))
            {
                errors.Add("Selected GGUF model file does not exist.");
            }

            if (settings.ContextSize is null or <= 0)
            {
                errors.Add("Context size must be positive.");
            }

            if (settings.GpuLayerCount is null or < -1)
            {
                errors.Add("GPU layers must be -1, 0, or a positive integer.");
            }

            return errors;
        }

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            errors.Add("API key is required.");
        }

        if (settings.Provider == Provider.Azure && string.IsNullOrWhiteSpace(settings.Endpoint))
        {
            errors.Add("Endpoint is required for Azure.");
        }

        if (settings.ChatProtocol is { } protocol && !Enum.IsDefined(protocol))
        {
            errors.Add("Unknown chat protocol. Use --chat-protocol responses, chat-completions, messages, or generate-content.");
        }

        if ((settings.ChatProtocol == ChatProtocol.Messages ||
             (settings.ChatProtocol is null && settings.Provider is Provider.Anthropic or Provider.OpenRouter)) &&
            settings.MaxOutputTokens is null)
        {
            errors.Add("Messages requires an output budget. Run `Chat config --max-output-tokens <positive-tokens>`; the budget also applies to enabled title generation.");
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

        if (settings.Provider == Provider.LLama)
        {
            string? directory = string.IsNullOrWhiteSpace(settings.ModelsDirectoryPath) ? null : Path.GetFullPath(settings.ModelsDirectoryPath.Trim());
            return settings with
            {
                ModelId = settings.ModelId?.Trim() ?? string.Empty, ApiKey = string.Empty, Endpoint = null,
                ChatProtocol = null, Model = null,
                ModelsDirectoryPath = directory,
                ModelPath = string.IsNullOrWhiteSpace(settings.ModelPath) ? null : Path.GetFullPath(settings.ModelPath.Trim(), directory ?? Environment.CurrentDirectory)
            };
        }

        string? endpoint = string.IsNullOrWhiteSpace(settings.Endpoint)
            ? null
            : settings.Endpoint.Trim();

        if (settings.Provider == Provider.Google)
        {
            endpoint = null;
        }

        return settings with
        {
            ModelId = settings.ModelId ?? string.Empty,
            Model = settings.Model?.Id == settings.ModelId ? settings.Model : null,
            ApiKey = settings.ApiKey?.Trim() ?? string.Empty,
            Endpoint = endpoint,
            ModelsDirectoryPath = null, ModelPath = null, ContextSize = null, GpuLayerCount = null
        };
    }
}
