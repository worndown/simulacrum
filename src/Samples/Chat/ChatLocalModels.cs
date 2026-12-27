using System.Globalization;
using Simulacrum.AI;

namespace Chat;

internal static class ChatLocalModels
{
    internal static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static string ModelPath(ModelInfo model) => model.Properties?.GetValueOrDefault("path") as string
                                                          ?? throw new InvalidOperationException($"Local model '{model.Id}' has no file path.");

    internal static ModelInfo[] Catalog(IReadOnlyList<ModelInfo> models, string directory) => models
        .Where(model => model.Supports(ModelOperations.Chat) == true)
        .OrderBy(model => Path.GetRelativePath(directory, ModelPath(model)), PathComparer).ToArray();

    internal static ModelInfo? FindByPath(IReadOnlyList<ModelInfo> models, string? path) => path is null
        ? null
        : models.SingleOrDefault(model => model.Supports(ModelOperations.Chat) == true && PathComparer.Equals(ModelPath(model), path));

    internal static ModelInfo Select(IReadOnlyList<ModelInfo> models, string directory, string value, bool allowNumber)
    {
        value = value.Trim();
        if (value.Length == 0)
        {
            throw new InvalidOperationException("Select a model number, unique ID, or GGUF path.");
        }

        if (allowNumber && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= 1 && number <= models.Count)
        {
            return models[number - 1];
        }

        // Paths preserve identity even when files in different directories have the same ID.
        ModelInfo? file = null;
        try
        {
            file = FindByPath(models, Path.GetFullPath(value, directory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        if (file is not null)
        {
            return file;
        }

        ModelInfo[] matches = models.Where(model => model.Id.Equals(value, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 1)
        {
            return matches[0];
        }

        if (matches.Length > 1)
        {
            throw new InvalidOperationException($"Model ID '{value}' is ambiguous. Select a GGUF path: {string.Join(", ", matches.Select(model => Path.GetRelativePath(directory, ModelPath(model))))}.");
        }

        throw new InvalidOperationException($"Model '{value}' is not in the models directory. Select a listed ID or GGUF path.");
    }

    internal static void ValidateContext(ModelInfo model, int contextSize)
    {
        int contextLength = model.ContextLength
            ?? throw new InvalidOperationException($"Local model '{model.Id}' has no known context length.");
        if (contextSize <= 0 || contextSize > contextLength)
        {
            throw new InvalidOperationException($"Context size must be between 1 and {model.ContextLength} for model '{model.Id}'.");
        }
    }
}
