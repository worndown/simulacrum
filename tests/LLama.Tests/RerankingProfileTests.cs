using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingProfileTests
{
    [TestMethod]
    public void QwenTemplate_PreservesExactWhitespaceAndSubstitutesInputsOnlyOnce()
    {
        const string reference = "<|im_start|>system\nJudge whether the Document meets the requirements based on the Query and the Instruct provided. Note that the answer can only be \"yes\" or \"no\".<|im_end|>\n<|im_start|>user\n<Instruct>: Given a web search query, retrieve relevant passages that answer the query\n<Query>: {query}\n<Document>: {document}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";
        Assert.AreEqual(reference, LLamaRerankTemplate.Reference);
        LLamaRerankTemplate template = new(reference);
        Assert.AreEqual(reference.Replace("{query}", "QUERY").Replace("{document}", "DOC"), template.Render("QUERY", "DOC", null));
        string rendered = template.Render("{document}", "{query}", "custom {query}");
        StringAssert.Contains(rendered, "<Instruct>: custom {query}\n<Query>: {document}\n<Document>: {query}");
        StringAssert.EndsWith(rendered, "</think>\n\n");
        Assert.AreEqual(template.Render("q", "d", null), new LLamaRerankTemplate(null).Render("q", "d", null));
        foreach (string unsupported in new[] { reference.TrimEnd(), "{{ messages }}", reference.Replace("{query}", "{other}"),
            reference.Replace("<Instruct>: ", "<Task>: "), reference.Replace("Given a web", "{{ instruction }} a web"), "" })
            Assert.ThrowsExactly<NotSupportedException>(() => new LLamaRerankTemplate(unsupported));
        LLamaRerankTemplate modelDefault = new(reference.Replace(LLamaRerankTemplate.DefaultInstruction, "The model's own task"));
        StringAssert.Contains(modelDefault.Render("q", "d", null), "<Instruct>: The model's own task\n");
        StringAssert.Contains(modelDefault.Render("q", "d", "override"), "<Instruct>: override\n");
    }

    [TestMethod]
    public async Task QwenLabelOrderAndProbabilityOutput_AreValidatedWithoutDoubleNormalization()
    {
        using GgufTestFiles files = new();
        foreach (string[] labels in new[] { new[] { "yes", "no" }, new[] { "no", "yes" } })
        foreach (bool normalize in new[] { false, true })
        {
            Qwen3RerankingProfile profile = RerankerTestSupport.Qwen(files, labels);
            var (client, backend) = RerankerTestSupport.Client(profile: profile);
            using (client)
            {
                backend.Outputs.Enqueue(labels[0] == "yes" ? [0.9f, 0.1f] : [0.1f, 0.9f]);
                RerankResponse response = await client.RerankAsync("q", ["d"], new() { NormalizeScores = normalize });
                Assert.AreEqual(0.9f, response.Results[0].Score);
                Assert.AreEqual(RerankScoreKind.Probability, response.ScoreKind);
                Assert.AreEqual(9L, response.Usage!.InputTokenCount);
                Assert.HasCount(3, backend.Prompts);
                Assert.AreEqual(LLamaRerankTemplate.Prefix, backend.Prompts[0]);
                Assert.AreEqual(LLamaRerankTemplate.Suffix, backend.Prompts[2]);
            }
        }
        Qwen3RerankingProfile qwen = RerankerTestSupport.Qwen(files);
        foreach (float[] output in new float[][] { [1], [float.NaN, 0], [float.PositiveInfinity, 0], [-0.1f, 1.1f], [0.5f, 0.3f], [2, -1] })
        {
            var (client, backend) = RerankerTestSupport.Client(profile: qwen);
            using (client)
            {
                backend.Outputs.Enqueue(output);
                StringAssert.Contains((await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.RerankAsync("q", ["d"]))).Message, "index 0");
            }
        }
        Assert.AreEqual(1f, qwen.ReadScore([1, 0]));
        Assert.AreEqual(0f, qwen.ReadScore([0, 1]));
        foreach (string[] labels in new[] { new[] { "yes" }, new[] { "yes", "yes" }, new[] { "positive", "negative" } })
            Assert.ThrowsExactly<NotSupportedException>(() => RerankerTestSupport.Qwen(files, labels));
    }

    [TestMethod]
    public void ProfileAndExecutionValidation_PrecedeNativeInitialization()
    {
        using GgufTestFiles files = new();
        string path = RerankerTestSupport.HeadFile(files, 1024, 2);
        IRerankingModelInfo model = RerankerTestSupport.Model(properties: new() { ["path"] = path, ["arch"] = "qwen3", ["qwen3.classifier.output_labels"] = new[] { "yes", "no" } });
        LLamaRerankerClient.ExecutionParameters defaults = LLamaRerankerClient.ValidateOptions(model, null);
        Assert.AreEqual(512, defaults.BatchSize);
        Assert.AreEqual(512, defaults.MicroBatchSize);
        Assert.AreEqual(-1, defaults.GpuLayerCount);
        foreach (LLamaRerankingOptions options in new[]
        {
            new LLamaRerankingOptions { ContextSize = 0 }, new() { ContextSize = 4097 }, new() { GpuLayerCount = -2 },
            new() { BatchSize = 0 }, new() { MicroBatchSize = 0 }, new() { BatchSize = 32 }, new() { MicroBatchSize = 513 }
        }) Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new LLamaRerankerClient(model, options));
        Assert.AreEqual(16, LLamaRerankerClient.ValidateOptions(model, new() { BatchSize = 64, MicroBatchSize = 16 }).MicroBatchSize);
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaRerankerClient(RerankerTestSupport.Model()));
        Assert.ThrowsExactly<FileNotFoundException>(() => new LLamaRerankerClient(RerankerTestSupport.Model(properties: new() { ["path"] = path + ".missing" })));
        Assert.ThrowsExactly<NotSupportedException>(() => new LLamaRerankerClient(RerankerTestSupport.Model(properties: new() { ["path"] = path, ["arch"] = "nemotron" })));
        foreach (ulong[] shape in new ulong[][] { [1024, 3], [1024], [1024, 2, 1], [1, 2] })
        {
            RerankerTestSupport.HeadFile(files, shape);
            Assert.ThrowsExactly<NotSupportedException>(() => new Qwen3RerankingProfile(model, path));
        }
        RerankerTestSupport.HeadFile(files, 1024, 2);
        Assert.AreEqual(1024, new Qwen3RerankingProfile(model, path).HeadInputWidth);
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaRerankerClient(new InvalidDescriptor(ModelOperations.Chat, 4096)));
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaRerankerClient(new InvalidDescriptor(ModelOperations.Embeddings, 4096)));
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaRerankerClient(new InvalidDescriptor(ModelOperations.Reranking, 0)));
    }

    [TestMethod]
    [DataRow("qwen3", "Qwen3-Reranker", 1024)]
    [DataRow("qwen3vl", "Qwen3-VL-Reranker", 2048)]
    public void QwenArchitecture_RequiresMatchingRerankerIdentityLabelsAndCausalAttention(string architecture, string identity, int width)
    {
        using GgufTestFiles files = new();
        string path = RerankerTestSupport.HeadFile(files, (ulong)width, 2);
        Dictionary<string, object> metadata = new()
        {
            ["path"] = path, ["arch"] = architecture,
            [$"{architecture}.classifier.output_labels"] = new[] { "no", "yes" },
            [$"{architecture}.attention.causal"] = "true",
            ["tokenizer.chat_template.rerank"] = LLamaRerankTemplate.Reference
        };
        IRerankingModelInfo Model(string name) => new RerankingModelInfo(ModelPublishers.Unknown, name, name, 4096, metadata);
        Qwen3RerankingProfile profile = new(Model(identity), path);
        Assert.AreEqual(architecture, profile.Architecture);
        Assert.AreEqual(width, profile.HeadInputWidth);
        Assert.AreEqual(0.9f, profile.ReadScore([0.1f, 0.9f]));
        ScriptedRerankingBackend tokenizer = new();
        Assert.HasCount(9, profile.Prepare(tokenizer, "query", "document", null));
        CollectionAssert.AreEqual(new[] { LLamaRerankTemplate.Prefix,
            "<Instruct>: Given a web search query, retrieve relevant passages that answer the query\n<Query>: query\n<Document>: document",
            LLamaRerankTemplate.Suffix }, tokenizer.Prompts);

        foreach (string wrongIdentity in new[] { "Qwen3-VL-2B-Instruct", "Qwen3-Embedding", architecture == "qwen3" ? "Qwen3-VL-Reranker" : "Qwen3-Reranker" })
            Assert.ThrowsExactly<NotSupportedException>(() => new LLamaRerankerClient(Model(wrongIdentity)));
        metadata[$"{architecture}.attention.causal"] = "false";
        Assert.ThrowsExactly<NotSupportedException>(() => new LLamaRerankerClient(Model(identity)));
        metadata[$"{architecture}.attention.causal"] = "true";
        metadata.Remove($"{architecture}.classifier.output_labels");
        metadata[$"{(architecture == "qwen3" ? "qwen3vl" : "qwen3")}.classifier.output_labels"] = new[] { "yes", "no" };
        Assert.ThrowsExactly<NotSupportedException>(() => new LLamaRerankerClient(Model(identity)));
    }

    private sealed class InvalidDescriptor(ModelOperations operations, int context) : IRerankingModelInfo
    {
        public string Publisher => ModelPublishers.Unknown;
        public string Id => "invalid";
        public string Name => "invalid";
        public ModelOperations Operations => operations;
        public int ContextLength => context;
        public int MaxTokens => 0;
        public Features Features => Features.None;
        public Modalities InputModality => Modalities.Text;
        public Modalities OutputModality => Modalities.Scalar;
        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;
        public IReadOnlyDictionary<string, object>? Properties => null;
        public bool Equals(IModelInfo? other) => ReferenceEquals(this, other);
    }

    [TestMethod]
    public void TensorDescriptors_AreBoundedAndTruncationIsRejected()
    {
        using GgufTestFiles files = new();
        string path = RerankerTestSupport.HeadFile(files, 1024, 2);
        CollectionAssert.AreEqual(new ulong[] { 1024, 2 }, GgufTensorDescriptorReader.Read(path)["cls.output.weight"].ToArray());
        byte[] bytes = File.ReadAllBytes(path);
        for (int length = 0; length < bytes.Length; length++)
        {
            using MemoryStream truncated = new(bytes[..length]);
            Assert.ThrowsExactly<InvalidDataException>(() => GgufTensorDescriptorReader.Read(truncated));
        }
        foreach (ulong[] shape in new ulong[][] { [], [0, 2], [ulong.MaxValue, 2], [1, 2, 3, 4, 5] })
        {
            RerankerTestSupport.HeadFile(files, shape);
            Assert.ThrowsExactly<InvalidDataException>(() => GgufTensorDescriptorReader.Read(path));
        }
        using MemoryStream hugeCount = new();
        using (BinaryWriter writer = new(hugeCount, System.Text.Encoding.UTF8, true))
        { writer.Write(0x46554747u); writer.Write(3u); writer.Write(ulong.MaxValue); writer.Write(0UL); }
        hugeCount.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => GgufTensorDescriptorReader.Read(hugeCount));
        string metadataOnly = files.Model();
        Assert.ThrowsExactly<InvalidDataException>(() => GgufTensorDescriptorReader.Read(metadataOnly));
    }

    [TestMethod]
    public void TensorDescriptors_SkipMetadataStopBeforeValuesAndRejectDuplicateAndInvalidTypes()
    {
        foreach (uint version in new uint[] { 2, 3 })
        {
            using MemoryStream stream = new();
            long descriptorEnd;
            using (BinaryWriter writer = new(stream, System.Text.Encoding.UTF8, true))
            {
                GgufEntry[] entries = [GgufTestFiles.String("general.name", "Qwen3 Reranker"),
                    GgufTestFiles.StringArray("tokenizer.ggml.tokens", "yes", "no", "Unicode café"),
                    GgufTestFiles.UInt("qwen3.embedding_length", 1024)];
                writer.Write(0x46554747u); writer.Write(version); writer.Write(1UL); writer.Write((ulong)entries.Length);
                foreach (GgufEntry entry in entries)
                {
                    GgufTestFiles.WriteString(writer, entry.Key); writer.Write(entry.Type); entry.WriteValue(writer);
                }
                GgufTestFiles.WriteString(writer, "cls.output.weight");
                writer.Write(2u); writer.Write(1024UL); writer.Write(2UL); writer.Write(30u); writer.Write(0UL);
                descriptorEnd = stream.Position;
                writer.Write(new byte[1024]); // Tensor values must remain unread.
            }
            stream.Position = 0;
            Assert.HasCount(2, GgufTensorDescriptorReader.Read(stream)["cls.output.weight"]);
            Assert.AreEqual(descriptorEnd, stream.Position);
            Assert.IsTrue(stream.CanRead, "The caller retains ownership of the input stream.");
        }

        using GgufTestFiles files = new();
        byte[] one = File.ReadAllBytes(RerankerTestSupport.HeadFile(files, 1024, 2));
        using MemoryStream duplicate = new();
        duplicate.Write(one); duplicate.Write(one.AsSpan(24));
        duplicate.Position = 8;
        using (BinaryWriter writer = new(duplicate, System.Text.Encoding.UTF8, true)) writer.Write(2UL);
        duplicate.Position = 0;
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => GgufTensorDescriptorReader.Read(duplicate)).Message, "Duplicate");
        foreach ((uint type, uint element) in new[] { (99u, 0u), (9u, 9u), (9u, 99u) })
        {
            using MemoryStream invalid = new();
            using (BinaryWriter writer = new(invalid, System.Text.Encoding.UTF8, true))
            {
                writer.Write(0x46554747u); writer.Write(3u); writer.Write(0UL); writer.Write(1UL);
                GgufTestFiles.WriteString(writer, "invalid"); writer.Write(type);
                if (type == 9) { writer.Write(element); writer.Write(0UL); }
            }
            invalid.Position = 0;
            Assert.ThrowsExactly<InvalidDataException>(() => GgufTensorDescriptorReader.Read(invalid));
        }
    }
}
