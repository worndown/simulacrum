using System.Collections.ObjectModel;
using System.Text;

namespace Simulacrum.AI.Core.Utilities;

/// <summary>
/// Reads bounded GGUF v2/v3 metadata and tensor descriptors, never tensor values or native code.
/// </summary>
internal static class GgufTensorDescriptorReader
{
    private const long MaxHeaderBytes = 256L * 1024 * 1024;
    private const ulong MaxEntries = 65_536;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static IReadOnlyDictionary<string, IReadOnlyList<ulong>> Read(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Read(stream);
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<ulong>> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("GGUF descriptors require a readable, seekable stream.", nameof(stream));
        }

        using BinaryReader reader = new(stream, Utf8, leaveOpen: true);
        long limit = stream.Position + Math.Min(stream.Length - stream.Position, MaxHeaderBytes);

        try
        {
            Ensure(24);
            if (reader.ReadUInt32() != 0x46554747 || reader.ReadUInt32() is not (2 or 3))
            {
                throw new InvalidDataException("Expected little-endian GGUF v2/v3.");
            }

            ulong tensors = reader.ReadUInt64(), entries = reader.ReadUInt64();
            if (tensors > MaxEntries || entries > MaxEntries)
            {
                throw new InvalidDataException("GGUF header entry count exceeds the descriptor limit.");
            }

            for (ulong i = 0; i < entries; i++)
            {
                _ = ReadString(4096);
                Ensure(4);
                SkipValue(reader.ReadUInt32());
            }

            Dictionary<string, IReadOnlyList<ulong>> result = new(StringComparer.Ordinal);
            for (ulong i = 0; i < tensors; i++)
            {
                string name = ReadString(4096);
                Ensure(4);
                uint dimensions = reader.ReadUInt32();
                if (dimensions is < 1 or > 4)
                {
                    throw new InvalidDataException($"Invalid GGUF tensor dimensions for '{name}'.");
                }

                Ensure(dimensions * 8L + 12);
                ulong[] shape = new ulong[dimensions];
                for (int j = 0; j < shape.Length; j++)
                {
                    shape[j] = reader.ReadUInt64();
                    if (shape[j] is 0 or > int.MaxValue)
                    {
                        throw new InvalidDataException($"Invalid GGUF tensor shape for '{name}'.");
                    }
                }

                _ = reader.ReadUInt32(); // Tensor type; no tensor values are required.
                _ = reader.ReadUInt64(); // Offset into the tensor data section.
                if (!result.TryAdd(name, Array.AsReadOnly(shape)))
                {
                    throw new InvalidDataException($"Duplicate GGUF tensor '{name}'.");
                }
            }

            return new ReadOnlyDictionary<string, IReadOnlyList<ulong>>(result);
        }
        catch (Exception ex) when (ex is EndOfStreamException or OverflowException or DecoderFallbackException)
        {
            throw new InvalidDataException("Truncated or malformed GGUF tensor descriptors.", ex);
        }

        void Ensure(long bytes)
        {
            if (bytes < 0 || bytes > limit - stream.Position)
            {
                throw new InvalidDataException("Truncated GGUF header or descriptor read limit exceeded.");
            }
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

        ulong Length()
        {
            Ensure(8);
            return reader.ReadUInt64();
        }

        string ReadString(int maxBytes)
        {
            ulong length = Length();
            if (length > (ulong)maxBytes)
            {
                throw new InvalidDataException("GGUF name exceeds the descriptor limit.");
            }

            Ensure((long)length);
            return Utf8.GetString(reader.ReadBytes((int)length));
        }

        void SkipValue(uint type)
        {
            if (type == 8)
            {
                Skip(Length());
            }
            else if (type == 9)
            {
                Ensure(12);
                uint elementType = reader.ReadUInt32();
                ulong count = reader.ReadUInt64();
                if (elementType == 8)
                {
                    if (count > 1_048_576)
                    {
                        throw new InvalidDataException("GGUF string array exceeds the descriptor limit.");
                    }

                    for (ulong j = 0; j < count; j++)
                    {
                        Skip(Length());
                    }
                }
                else
                {
                    Skip(checked(count * (ulong)ScalarSize(elementType)));
                }
            }
            else
            {
                Skip((ulong)ScalarSize(type));
            }
        }
    }

    private static int ScalarSize(uint type) => type switch
    {
        0 or 1 or 7 => 1,
        2 or 3 => 2,
        4 or 5 or 6 => 4,
        10 or 11 or 12 => 8,
        _ => throw new InvalidDataException($"Invalid GGUF scalar/array element type {type}.")
    };
}
