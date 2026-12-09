using System.Text;

namespace Simulacrum.AI.LLama.Tests;

internal sealed record GgufEntry(string Key, uint Type, Action<BinaryWriter> WriteValue);

/// <summary>Metadata-only GGUF fixtures have no vocabulary, tensors, or native-loadable weights.</summary>
internal sealed class GgufTestFiles : IDisposable
{
    internal GgufTestFiles() => Directory.CreateDirectory(this.DirectoryPath);
    internal string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "simulacrum-gguf-" + Guid.NewGuid().ToString("N"));
    internal string CacheDirectory => Path.Combine(this.DirectoryPath, ".model-cache");

    public void Dispose() => Directory.Delete(this.DirectoryPath, recursive: true);

    internal static void WriteMetadata(Stream stream, IEnumerable<GgufEntry> entries, uint version = 3)
    {
        GgufEntry[] values = entries.ToArray();
        using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x46554747u);
        writer.Write(version);
        writer.Write(123UL); // Deliberately no tensor descriptors/data follow the metadata.
        writer.Write((ulong)values.Length);
        foreach (GgufEntry entry in values)
        {
            WriteString(writer, entry.Key);
            writer.Write(entry.Type);
            entry.WriteValue(writer);
        }
    }

    internal static void WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((ulong)bytes.Length);
        writer.Write(bytes);
    }

    internal static GgufEntry String(string key, string value) => new(key, 8, writer => WriteString(writer, value));
    internal static GgufEntry Int(string key, int value) => new(key, 5, writer => writer.Write(value));
    internal static GgufEntry UInt(string key, uint value) => new(key, 4, writer => writer.Write(value));
    internal static GgufEntry Bool(string key, bool value) => new(key, 7, writer => writer.Write(value));
    internal static GgufEntry StringArray(string key, params string[] values) => new(key, 9, writer =>
    {
        writer.Write(8u);
        writer.Write((ulong)values.Length);
        foreach (string value in values) WriteString(writer, value);
    });

    internal string Write(string relativePath, params GgufEntry[] entries)
    {
        string path = Path.GetFullPath(relativePath, this.DirectoryPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream stream = File.Create(path);
        WriteMetadata(stream, entries);
        return path;
    }

    internal string Model(string relativePath = "model.gguf", string? name = "Test Model", uint? fileType = 32,
        string? template = "{{ messages }}", string architecture = "llama", int contextLength = 4096,
        params GgufEntry[] additionalMetadata)
    {
        List<GgufEntry> entries = [String("general.architecture", architecture), Int(architecture + ".context_length", contextLength)];
        if (name is not null)
        {
            entries.Add(String("general.name", name));
        }

        if (fileType is not null)
        {
            entries.Add(UInt("general.file_type", fileType.Value));
        }

        if (template is not null)
        {
            entries.Add(String("tokenizer.chat_template", template));
        }

        entries.AddRange(additionalMetadata);
        return this.Write(relativePath, entries.ToArray());
    }

    internal string Embedding(string relativePath = "embedding.gguf", string architecture = "bert",
        int contextLength = 512, int? dimensions = 768, int? outputDimensions = null,
        int? pooling = 1, bool? causal = false)
    {
        List<GgufEntry> entries = [];
        if (dimensions is { } width) entries.Add(Int($"{architecture}.embedding_length", width));
        if (outputDimensions is { } output) entries.Add(Int($"{architecture}.embedding_length_out", output));
        if (pooling is { } type) entries.Add(Int($"{architecture}.pooling_type", type));
        if (causal is { } attention) entries.Add(Bool($"{architecture}.attention.causal", attention));
        return this.Model(relativePath, template: null, architecture: architecture,
            contextLength: contextLength, additionalMetadata: entries.ToArray());
    }

    internal string Projector(string relativePath = "projector.gguf", bool vision = true, bool audio = false) =>
        this.Write(relativePath, String("general.architecture", "clip"), Bool("clip.has_vision_encoder", vision), Bool("clip.has_audio_encoder", audio));
}
