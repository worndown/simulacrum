using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Simulacrum.AI.Providers.LLama;

/// <summary>
/// Reads only the GGUF v2/v3 header and metadata. Never reads tensors or initializes native code.
/// </summary>
internal static class GgufMetadataReader
{
    private const ulong MaxEntries = 65_536;
    private const int MaxKeyBytes = 4096;
    private const int MaxValueBytes = 4 * 1024 * 1024;
    private const int MaxRetainedBytes = 16 * 1024 * 1024;
    private const long MaxMetadataBytes = 256L * 1024 * 1024;
    private const ulong MaxStringArrayElements = 1_048_576;
    private const ulong MaxClassifierLabels = 1024;
    private const int MaxClassifierLabelBytes = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>
    /// Reads discovery-relevant metadata from a GGUF file without reading tensors.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Read(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Read(stream);
    }

    /// <summary>
    /// Reads and validates GGUF metadata at the stream's current position, leaving the stream open.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("GGUF metadata requires a readable, seekable stream.", nameof(stream));
        }

        using BinaryReader reader = new(stream, Utf8, leaveOpen: true);
        long start = stream.Position;
        long limit = start + Math.Min(stream.Length - start, MaxMetadataBytes);
        Dictionary<string, string> metadata = new(StringComparer.Ordinal);
        int retainedBytes = 0;

        try
        {
            Ensure(24);
            if (reader.ReadUInt32() != 0x46554747)
            {
                throw new InvalidDataException("Invalid GGUF magic (little-endian GGUF required).");
            }

            uint version = reader.ReadUInt32();
            if (version is not (2 or 3))
            {
                throw new InvalidDataException($"Unsupported GGUF version {version}; expected 2 or 3.");
            }

            _ = reader.ReadUInt64(); // Tensor count; tensor descriptors and data are deliberately not read.
            ulong entries = reader.ReadUInt64();
            if (entries > MaxEntries)
            {
                throw new InvalidDataException("GGUF metadata entry count exceeds the discovery limit.");
            }

            for (ulong i = 0; i < entries; ++i)
            {
                string key = ReadString(MaxKeyBytes);
                Ensure(4);
                uint type = reader.ReadUInt32();
                bool keep = IsRelevant(key);
                string? value = null;
                if (type == 9)
                {
                    if (IsClassifierLabels(key))
                    {
                        value = ReadClassifierLabels();
                    }
                    else
                    {
                        SkipArray();
                    }
                    // Preserve invalid declarations so classification cannot fall back to hidden width or chat.
                    if (keep && (key.EndsWith(".embedding_length_out", StringComparison.Ordinal) ||
                                 key.EndsWith(".pooling_type", StringComparison.Ordinal) ||
                                 key == "tokenizer.chat_template.rerank"))
                    {
                        value = string.Empty;
                    }
                }
                else if (type == 8)
                {
                    if (keep)
                    {
                        value = ReadString(MaxValueBytes);
                        if (IsClassifierLabels(key))
                        {
                            value = string.Empty;
                        }
                    }
                    else
                    {
                        SkipString();
                    }
                }
                else
                {
                    Ensure(ScalarSize(type));
                    object scalar = type switch
                    {
                        0 => reader.ReadByte(),
                        1 => reader.ReadSByte(),
                        2 => reader.ReadUInt16(),
                        3 => reader.ReadInt16(),
                        4 => reader.ReadUInt32(),
                        5 => reader.ReadInt32(),
                        6 => reader.ReadSingle(),
                        7 => ReadBoolean(),
                        10 => reader.ReadUInt64(),
                        11 => reader.ReadInt64(),
                        12 => reader.ReadDouble(),
                        _ => throw new InvalidDataException($"Invalid GGUF value type {type}.")
                    };

                    if (keep)
                    {
                        value = key == "tokenizer.chat_template.rerank" || IsClassifierLabels(key)
                            ? string.Empty
                            : Convert.ToString(scalar, CultureInfo.InvariantCulture);
                    }
                }

                if (keep && value is not null)
                {
                    retainedBytes = checked(retainedBytes + Utf8.GetByteCount(key) + Utf8.GetByteCount(value));
                    if (retainedBytes > MaxRetainedBytes)
                    {
                        throw new InvalidDataException("GGUF retained metadata exceeds the discovery limit.");
                    }

                    if (!metadata.TryAdd(key, value))
                    {
                        throw new InvalidDataException($"Duplicate GGUF metadata key '{key}'.");
                    }
                }
            }

            return new ReadOnlyDictionary<string, string>(metadata);
        }
        catch (Exception ex) when (ex is EndOfStreamException or OverflowException or DecoderFallbackException)
        {
            throw new InvalidDataException("Truncated or malformed GGUF metadata.", ex);
        }

        void Ensure(long bytes)
        {
            if (bytes < 0 || bytes > limit - stream.Position)
            {
                throw new InvalidDataException("Truncated GGUF metadata or metadata exceeds the discovery limit.");
            }
        }

        ulong ReadLength()
        {
            Ensure(8);
            return reader.ReadUInt64();
        }

        string ReadString(int maxBytes)
        {
            ulong length = ReadLength();
            if (length > (ulong)maxBytes)
            {
                throw new InvalidDataException("GGUF string exceeds the discovery limit.");
            }

            Ensure((long)length);
            byte[] bytes = reader.ReadBytes((int)length);
            if (bytes.Length != (int)length)
            {
                throw new EndOfStreamException();
            }

            return Utf8.GetString(bytes);
        }

        void Skip(ulong bytes)
        {
            if (bytes > long.MaxValue)
            {
                throw new InvalidDataException("Invalid GGUF value length.");
            }

            Ensure((long)bytes);
            stream.Seek((long)bytes, SeekOrigin.Current);
        }

        void SkipString() => Skip(ReadLength());

        string ReadClassifierLabels()
        {
            Ensure(12);
            uint elementType = reader.ReadUInt32();
            ulong count = reader.ReadUInt64();
            if (count > MaxClassifierLabels)
            {
                throw new InvalidDataException("GGUF classifier label array exceeds the discovery limit.");
            }

            if (elementType != 8)
            {
                SkipArrayContents(elementType, count);
                return string.Empty;
            }

            string[] labels = new string[(int)count];
            for (int j = 0; j < labels.Length; j++)
            {
                labels[j] = ReadString(MaxClassifierLabelBytes);
            }

            return JsonSerializer.Serialize(labels);
        }

        void SkipArray()
        {
            Ensure(12);
            uint elementType = reader.ReadUInt32();
            ulong count = reader.ReadUInt64();
            SkipArrayContents(elementType, count);
        }

        void SkipArrayContents(uint elementType, ulong count)
        {
            if (elementType == 8)
            {
                if (count > MaxStringArrayElements)
                {
                    throw new InvalidDataException("GGUF string array exceeds the discovery limit.");
                }

                for (ulong j = 0; j < count; j++)
                {
                    SkipString();
                }
            }
            else
            {
                Skip(checked(count * (ulong)ScalarSize(elementType)));
            }
        }

        bool ReadBoolean() => reader.ReadByte() switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Invalid GGUF boolean value.")
        };
    }

    /// <summary>
    /// Returns the byte size of a GGUF scalar type, rejecting unsupported type identifiers.
    /// </summary>
    private static int ScalarSize(uint type) => type switch
    {
        0 or 1 or 7 => 1,
        2 or 3 => 2,
        4 or 5 or 6 => 4,
        10 or 11 or 12 => 8,
        _ => throw new InvalidDataException($"Invalid GGUF scalar/array element type {type}.")
    };

    /// <summary>
    /// Determines whether a metadata key is needed for model discovery or capability inference.
    /// </summary>
    private static bool IsRelevant(string key)
        => key is "general.architecture" or "general.name" or "general.basename" or "general.author" or "general.type" or "general.file_type" or
               "tokenizer.chat_template" or "tokenizer.chat_template.rerank" or "clip.has_vision_encoder" or "clip.has_audio_encoder" ||
           IsClassifierLabels(key) ||
           key.EndsWith(".context_length", StringComparison.Ordinal) ||
           key.EndsWith(".embedding_length", StringComparison.Ordinal) ||
           key.EndsWith(".embedding_length_out", StringComparison.Ordinal) ||
           key.EndsWith(".pooling_type", StringComparison.Ordinal) ||
           key.EndsWith(".attention.causal", StringComparison.Ordinal) ||
           key.EndsWith(".organization", StringComparison.Ordinal);

    private static bool IsClassifierLabels(string key) => key.EndsWith(".classifier.output_labels", StringComparison.Ordinal);
}
