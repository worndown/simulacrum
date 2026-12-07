using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.GgufTestFiles;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class GgufMetadataReaderTests
{
    [TestMethod]
    [DataRow(2u)]
    [DataRow(3u)]
    public void RelevantMetadata_IsReadBeforeTensorDescriptors(uint version)
    {
        using MemoryStream stream = new();
        WriteMetadata(stream, [
            String("general.architecture", "llama"), String("general.name", "模型 🦙"),
            String("general.basename", "Model-Embedding"),
            String("general.author", "Example Developer"), UInt("general.file_type", 32), Int("llama.context_length", 4096), Bool("clip.has_vision_encoder", true),
            Int("llama.embedding_length", 4096), UInt("llama.embedding_length_out", 1024),
            Int("llama.pooling_type", 3), Bool("llama.attention.causal", true),
            String("tokenizer.chat_template", "{{ messages }}"), String("irrelevant", "ignored")
        ], version);
        long metadataEnd = stream.Position;
        stream.Write([0xff, 0xff, 0xff]);
        stream.Position = 0;
        IReadOnlyDictionary<string, string> metadata = GgufMetadataReader.Read(stream);
        Assert.AreEqual(metadataEnd, stream.Position);
        Assert.AreEqual("模型 🦙", metadata["general.name"]);
        Assert.AreEqual("Model-Embedding", metadata["general.basename"]);
        Assert.AreEqual("Example Developer", metadata["general.author"]);
        Assert.AreEqual("32", metadata["general.file_type"]);
        Assert.AreEqual("4096", metadata["llama.context_length"]);
        Assert.AreEqual("True", metadata["clip.has_vision_encoder"]);
        Assert.AreEqual("4096", metadata["llama.embedding_length"]);
        Assert.AreEqual("1024", metadata["llama.embedding_length_out"]);
        Assert.AreEqual("3", metadata["llama.pooling_type"]);
        Assert.AreEqual("True", metadata["llama.attention.causal"]);
        Assert.IsFalse(metadata.ContainsKey("irrelevant"));
        Assert.IsTrue(stream.CanRead);
    }

    [TestMethod]
    public void ScalarTypes_AreAllSupported()
    {
        Action<BinaryWriter>[] writes =
        [
            w => w.Write((byte)7), w => w.Write((sbyte)-7), w => w.Write((ushort)7),
            w => w.Write((short)-7), w => w.Write(7u), w => w.Write(-7), w => w.Write(1.5f), w => w.Write(true),
            w => w.Write(7UL), w => w.Write(-7L), w => w.Write(1.5)
        ];
        uint[] types = [0, 1, 2, 3, 4, 5, 6, 7, 10, 11, 12];
        string[] expected = ["7", "-7", "7", "-7", "7", "-7", "1.5", "True", "7", "-7", "1.5"];
        for (int i = 0; i < types.Length; i++)
        {
            using MemoryStream stream = new();
            WriteMetadata(stream, [new GgufEntry("general.file_type", types[i], writes[i])]);
            stream.Position = 0;
            Assert.AreEqual(expected[i], GgufMetadataReader.Read(stream)["general.file_type"]);
        }
    }

    [TestMethod]
    public void LargeNumericArrays_AreSkippedBySeeking()
    {
        using ReadCountingStream stream = new();
        const int count = 8_000_000;
        WriteMetadata(stream,
        [
            new GgufEntry("tokenizer.ggml.scores", 9, writer =>
            {
                writer.Write(6u);
                writer.Write((ulong)count);
                writer.BaseStream.Seek(count * 4L, SeekOrigin.Current);
            }),
            String("general.architecture", "llama")
        ]);
        stream.Position = 0;
        IReadOnlyDictionary<string, string> result = GgufMetadataReader.Read(stream);
        Assert.HasCount(1, result);
        Assert.AreEqual("llama", result["general.architecture"]);
        Assert.IsLessThan(1024L, stream.BytesRead);
    }

    [TestMethod]
    [DataRow("llama.embedding_length_out")]
    [DataRow("llama.pooling_type")]
    public void ClassificationArrays_RetainInvalidDeclarationsWithoutReadingTheirContents(string key)
    {
        using ReadCountingStream stream = new();
        const int count = 8_000_000;
        WriteMetadata(stream,
        [
            new GgufEntry(key, 9, writer =>
            {
                writer.Write(4u);
                writer.Write((ulong)count);
                writer.BaseStream.Seek(count * 4L, SeekOrigin.Current);
            }),
            String("general.basename", "after-array")
        ]);
        long metadataEnd = stream.Position;
        stream.WriteByte(0xff);
        stream.Position = 0;
        IReadOnlyDictionary<string, string> result = GgufMetadataReader.Read(stream);
        Assert.AreEqual(string.Empty, result[key]);
        Assert.AreEqual("after-array", result["general.basename"]);
        Assert.AreEqual(metadataEnd, stream.Position);
        Assert.IsLessThan(1024L, stream.BytesRead);
    }

    [TestMethod]
    public void StringArraysAndUnwantedLargeStrings_AreSkipped()
    {
        using ReadCountingStream stream = new();
        WriteMetadata(stream,
        [
            new GgufEntry("tokenizer.ggml.tokens", 9, writer =>
            {
                writer.Write(8u);
                writer.Write(10_000UL);
                for (int i = 0; i < 10_000; i++)
                {
                    WriteString(writer, "not retained");
                }
            }),
            String("unwanted", new string('x', 100_000)), String("general.name", "after arrays")
        ]);
        stream.Position = 0;
        Assert.AreEqual("after arrays", GgufMetadataReader.Read(stream)["general.name"]);
        Assert.IsLessThan(90_000L, stream.BytesRead);
    }

    [TestMethod]
    public void TruncatedMetadata_IsRejectedAtEveryBoundary()
    {
        using MemoryStream original = new();
        WriteMetadata(original, [
            String("general.architecture", "llama"),
            new GgufEntry("tokens", 9, w =>
            {
                w.Write(8u);
                w.Write(2UL);
                WriteString(w, "one");
                WriteString(w, "two");
            }),
            Int("llama.context_length", 4096)
        ]);
        byte[] bytes = original.ToArray();
        for (int i = 0; i < bytes.Length; i++)
        {
            using MemoryStream truncated = new(bytes[..i]);
            Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(truncated), $"Length {i}");
        }
    }

    [TestMethod]
    [DataRow(0u)]
    [DataRow(1u)]
    [DataRow(4u)]
    public void UnsupportedVersions_AreRejected(uint version)
    {
        using MemoryStream stream = new();
        WriteMetadata(stream, [], version);
        stream.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(stream));
    }

    [TestMethod]
    public void BadMagicEntryCountsAndInvalidUtf8_AreRejected()
    {
        using MemoryStream stream = new();
        WriteMetadata(stream, []);
        stream.Position = 0;
        stream.WriteByte(0);
        stream.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(stream));
        stream.Position = 0;
        WriteMetadata(stream, []);
        stream.Position = 16;
        using BinaryWriter writer = new(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(ulong.MaxValue);
        stream.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(stream));

        stream.SetLength(0);
        WriteMetadata(stream, [
            new GgufEntry("general.name", 8, w =>
            {
                w.Write(1UL);
                w.Write((byte)0xff);
            })
        ]);
        stream.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(stream));
    }

    [TestMethod]
    [DataRow(9u)]
    [DataRow(13u)]
    [DataRow(uint.MaxValue)]
    public void NestedArraysAndUnknownElementTypes_AreRejected(uint elementType)
    {
        using MemoryStream stream = new();
        WriteMetadata(stream, [
            new GgufEntry("tokens", 9, w =>
            {
                w.Write(elementType);
                w.Write(0UL);
            })
        ]);
        stream.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(stream));
    }

    [TestMethod]
    public void OverflowedArraySizesAndUnboundedStrings_AreRejected()
    {
        GgufEntry[] malformed =
        [
            new("tokens", 9, w =>
            {
                w.Write(12u);
                w.Write(ulong.MaxValue);
            }),
            new("tokens", 9, w =>
            {
                w.Write(8u);
                w.Write(ulong.MaxValue);
            }),
            new("general.name", 8, w => w.Write(ulong.MaxValue)),
            new("unknown", 8, w => w.Write(ulong.MaxValue)),
            new(new string('k', 4097), 4, w => w.Write(1u)),
            new("general.name", 8, w => { w.Write(4_194_305UL); }),
            new("bool", 7, w => w.Write((byte)2)), new("unknown", 42, w => w.Write(1u))
        ];
        foreach (GgufEntry entry in malformed)
        {
            using MemoryStream stream = new();
            WriteMetadata(stream, [entry]);
            stream.Position = 0;
            Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(stream));
        }
    }

    [TestMethod]
    public void DuplicateRelevantKeys_AreRejected()
    {
        using MemoryStream stream = new();
        WriteMetadata(stream, [String("general.name", "one"), String("general.name", "two")]);
        stream.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => GgufMetadataReader.Read(stream));
    }

    private sealed class ReadCountingStream : MemoryStream
    {
        internal long BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            this.BytesRead += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            long previous = this.BytesRead;
            int read = base.Read(buffer);
            this.BytesRead = previous + read;
            return read;
        }

        public override int ReadByte()
        {
            int value = base.ReadByte();
            if (value >= 0)
            {
                this.BytesRead++;
            }

            return value;
        }
    }
}
