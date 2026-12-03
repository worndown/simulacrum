using System.Text.Json;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal sealed class ModelCacheTestDirectory : IDisposable
{
    internal ModelCacheTestDirectory() => Directory.CreateDirectory(this.Path);
    internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "simulacrum-model-cache-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(this.Path, recursive: true);

    internal void SeedResponses(ModelCatalogCache cache, params string[] responses)
        => cache.Store(JsonSerializer.SerializeToElement(new { responses }, ModelCatalogCache.JsonOptions));
}