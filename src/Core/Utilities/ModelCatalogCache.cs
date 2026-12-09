using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulacrum.AI.Core.Utilities;

/// <summary>
/// Provider-scoped storage; decoding never depends on a constructed provider.
/// </summary>
internal sealed class ModelCatalogCache
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Func<JsonElement, IReadOnlyList<IModelInfo>> decode;
    private readonly Provider provider;

    /// <summary>
    /// Initializes provider-scoped model storage with a payload decoder and a cache path derived from the scope.
    /// </summary>
    internal ModelCatalogCache(
        Provider provider,
        string scope,
        Func<JsonElement, IReadOnlyList<IModelInfo>> decode,
        string? cacheDirectory = null)
    {
        this.provider = provider;
        this.decode = decode;
        string root = cacheDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        if (cacheDirectory is null)
        {
            root = Path.Combine(root, "Simulacrum.AI", "Models");
        }

        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        this.FilePath = Path.Combine(Path.GetFullPath(root), $"{provider.ToString().ToLowerInvariant()}-{hash}.models.json");
    }

    /// <summary>
    /// Gets the cache file path, or null when no cache storage directory is available.
    /// </summary>
    internal string? FilePath { get; }

    /// <summary>
    /// Returns an endpoint URI whose path ends with a single slash.
    /// </summary>
    internal static Uri NormalizeEndpoint(Uri endpoint)
    {
        return new UriBuilder(endpoint)
        {
            Path = endpoint.AbsolutePath.TrimEnd('/') + "/"
        }.Uri;
    }

    /// <summary>
    /// Creates a cloud model cache scoped to the provider, endpoint, and credentials.
    /// </summary>
    internal static ModelCatalogCache Cloud(
        Provider provider,
        Uri endpoint,
        string? credentials,
        Func<JsonElement, IReadOnlyList<IModelInfo>> decode,
        string? cacheDirectory = null)
    {
        return new ModelCatalogCache(
            provider,
            JsonSerializer.Serialize(
                new[]
                {
                    endpoint.AbsoluteUri,
                    credentials
                }),
            decode,
            cacheDirectory);
    }

    /// <summary>
    /// Creates a registry-backed cache that validates cached identifiers against the current built-in model list.
    /// </summary>
    internal static ModelCatalogCache Registry(
        Provider provider,
        Uri endpoint,
        string? credentials,
        Func<IReadOnlyList<IModelInfo>> getModels,
        string? cacheDirectory = null)
    {
        return Cloud(
            provider,
            endpoint,
            credentials,
            payload =>
            {
                string[] ids = payload.Deserialize<string[]>(JsonOptions) ?? throw new JsonException("Missing registry model IDs.");
                IReadOnlyList<IModelInfo> models = getModels();
                if (!ids.SequenceEqual(models.Select(model => model.Id), StringComparer.Ordinal))
                {
                    throw new JsonException("The registered model catalog has changed.");
                }

                return models;
            },
            cacheDirectory);
    }

    /// <summary>
    /// Creates a catalog with the supplied models and their ordered identifiers as the cached payload.
    /// </summary>
    internal static ModelCatalog RegistryCatalog(IReadOnlyList<IModelInfo> models)
    {
        return new ModelCatalog(models, JsonSerializer.SerializeToElement(models.Select(model => model.Id).ToArray(), JsonOptions));
    }

    /// <summary>
    /// Tries to load and validate cached models, returning false when the cache is unavailable or invalid.
    /// </summary>
    internal bool TryLoad(out IReadOnlyList<IModelInfo> models)
    {
        models = [];
        if (this.FilePath is null)
        {
            return false;
        }

        try
        {
            using FileStream stream = File.OpenRead(this.FilePath);
            Envelope envelope = JsonSerializer.Deserialize<Envelope>(stream, JsonOptions) ?? throw new JsonException("Missing model cache envelope.");
            if (envelope.Version != 1 ||
                envelope.Provider != this.provider ||
                envelope.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                throw new JsonException("Incompatible model cache.");
            }

            models = this.decode(envelope.Payload);
            if (models.Any(m => m is null || string.IsNullOrWhiteSpace(m.Publisher) || string.IsNullOrWhiteSpace(m.Id)))
            {
                throw new JsonException("The cached models must have publisher and model identifiers.");
            }

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            Trace.TraceWarning("Cannot load {0} model cache: {1}", this.provider, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Writes a versioned catalog payload through an atomic file replacement and traces storage failures.
    /// Refresh publication requests failure propagation so a failed write cannot publish a new snapshot.
    /// </summary>
    internal void Store(JsonElement payload, bool throwOnFailure = false)
    {
        if (this.FilePath is null)
        {
            return;
        }

        string temporary = this.FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(this.FilePath)!);
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Envelope(1, this.provider, payload), JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, this.FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Cannot write {0} model cache: {1}", this.provider, ex.Message);
            if (throwOnFailure)
            {
                throw;
            }
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Cannot remove temporary {0} model cache: {1}", this.provider, ex.Message);
            }
        }
    }

    /// <summary>
    /// Contains the cache format version, provider identity, and serialized catalog payload.
    /// </summary>
    /// <param name="Version">The model cache format version.</param>
    /// <param name="Provider">The provider whose model catalog is cached.</param>
    /// <param name="Payload">The serialized model catalog payload.</param>
    private sealed record Envelope(
        [property: JsonRequired] int Version,
        [property: JsonRequired] Provider Provider,
        [property: JsonRequired] JsonElement Payload);
}

/// <summary>
/// Contains chat, embedding, and reranking discovery descriptors and their cacheable JSON payload.
/// </summary>
/// <param name="Models">The decoded descriptors, partitioned by operation when published.</param>
/// <param name="Payload">The JSON payload to persist in the model cache.</param>
internal sealed record ModelCatalog(IReadOnlyList<IModelInfo> Models, JsonElement Payload);
