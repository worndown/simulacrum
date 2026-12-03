using System.Text.Json;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal sealed class ModelCacheTestDirectory : IDisposable
{
    internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "simulacrum-model-cache-" + Guid.NewGuid().ToString("N"));

    internal ModelCacheTestDirectory() => Directory.CreateDirectory(this.Path);

    internal void SeedResponses(ModelCatalogCache cache, params string[] responses)
        => cache.Store(JsonSerializer.SerializeToElement(new { responses }, ModelCatalogCache.JsonOptions));

    public void Dispose() => Directory.Delete(this.Path, recursive: true);
}
