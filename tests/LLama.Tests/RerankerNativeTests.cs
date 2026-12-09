using System.Text;
using System.Text.Json;
using LLama;
using LLama.Common;
using LLama.Native;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class RerankerNativeTests
{
    private static IRerankingModelInfo Model()
    {
        string? path = Environment.GetEnvironmentVariable("LLAMA_RERANKING_MODEL_PATH");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            Assert.Inconclusive("Set LLAMA_RERANKING_MODEL_PATH to a complete Qwen3 reranker GGUF. Models are never downloaded.");
        path = Path.GetFullPath(path);
        using LLamaProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = Path.GetDirectoryName(path) });
        return provider.SupportedRerankingModels.Single(model => string.Equals((string)model.Properties!["path"], path, StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProviderFactories_CreateCallerOwnedRerankersOutsideTheCatalog(bool explicitOptions)
    {
        IRerankingModelInfo discovered = Model();
        // Keep the default factory's context bounded while exercising independently supplied metadata.
        IRerankingModelInfo model = new RerankingModelInfo("External publisher", discovered.Id + "-external",
            discovered.Name, 512, discovered.Properties);
        using IAIProvider provider = AIProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = Path.GetDirectoryName((string)model.Properties!["path"])
        });
        IReadOnlyList<IRerankingModelInfo> catalog = provider.SupportedRerankingModels;
        Assert.IsFalse(catalog.Any(candidate => candidate.Id == model.Id));
        using IReranker reranker = explicitOptions
            ? provider.GetReranker(model, new LLamaRerankingOptions
            { ContextSize = 256, GpuLayerCount = 0, BatchSize = 32, MicroBatchSize = 16 })
            : provider.GetReranker(model);

        Assert.IsInstanceOfType<LLamaRerankerClient>(reranker);
        Assert.AreSame(model, reranker.GetRequiredService<IRerankingModelInfo>());
        Assert.AreSame(model, reranker.GetRequiredService<IModelInfo>());
        RerankerMetadata metadata = reranker.GetRequiredService<RerankerMetadata>();
        Assert.AreEqual("LLama", metadata.ProviderName);
        Assert.AreEqual(model.Id, metadata.DefaultModelId);
        Assert.IsNull(metadata.ProviderUri);
        Assert.AreSame(catalog, provider.SupportedRerankingModels);

        provider.Dispose();
        RerankResponse response = await reranker.RerankAsync("What is a panda?",
            ["A bicycle has two wheels.", "The giant panda is a bear species endemic to China."]);
        Assert.AreEqual(model.Id, response.ModelId);
        Assert.AreEqual(RerankScoreKind.Probability, response.ScoreKind);
        CollectionAssert.AreEqual(new[] { 1, 0 }, response.Results.Select(result => result.Index).ToArray());
        Assert.AreEqual(169L, response.Usage!.InputTokenCount);
        Assert.AreEqual(169L, response.Usage.TotalTokenCount);
        Assert.AreEqual(0L, response.Usage.OutputTokenCount);
        Assert.IsTrue(response.Results.All(result => result.Score >= 0 && result.Score <= 1));
        reranker.Dispose();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => reranker.RerankAsync("query", ["document"]));
    }

    [TestMethod]
    public void QwenPreparation_MatchesPinnedModelAuthorTokenizerFixtures()
    {
        IRerankingModelInfo model = Model();
        string path = (string)model.Properties!["path"];
        Qwen3RerankingProfile profile = new(model, path);
        using LLamaWeights weights = LLamaWeights.LoadFromFile(new ModelParams(path) { GpuLayerCount = 0, VocabOnly = true });
        ScriptedRerankingBackend tokenizer = new() { Tokenizer = text => weights.Tokenize(text, false, true, Encoding.UTF8) };
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "reranking", "qwen3-reference.json")));
        foreach (JsonElement pair in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            string query = pair.GetProperty("query").GetString()!;
            string document = pair.GetProperty("document").GetString()!;
            string? instruction = pair.GetProperty("instruction").GetString();
            int[] expected = pair.GetProperty("tokens").EnumerateArray().Select(token => token.GetInt32()).ToArray();
            CollectionAssert.AreEqual(expected, profile.Prepare(tokenizer, query, document, instruction).Select(token => (int)token).ToArray());
            Assert.AreEqual(pair.GetProperty("prompt").GetString(), new LLamaRerankTemplate((string)model.Properties["tokenizer.chat_template.rerank"]).Render(query, document, instruction));
        }
    }

    [TestMethod]
    public async Task QwenExactContextAndCancellation_RejectBeforeScoringAndRecover()
    {
        IRerankingModelInfo model = Model();
        string path = (string)model.Properties!["path"];
        Qwen3RerankingProfile profile = new(model, path);
        LLamaRerankerClient.ExecutionParameters settings = LLamaRerankerClient.ValidateOptions(model,
            new() { ContextSize = 256, GpuLayerCount = 0, BatchSize = 32, MicroBatchSize = 16 });
        using CancellationTokenSource cancellation = new();
        ObservedBackend backend = new(new LLamaNativeRerankingBackend(settings, profile), cancellation);
        using LLamaRerankerClient client = new(model, backend, profile);
        const string query = "What is a panda?";
        string exact = "";
        for (int i = 0; i < 256; i++)
        {
            if (profile.Prepare(backend, query, exact, null).Length == 256) break;
            exact += " a";
        }
        Assert.HasCount(256, profile.Prepare(backend, query, exact, null));
        Assert.HasCount(257, profile.Prepare(backend, query, exact + " a", null));
        ArgumentException overflow = await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RerankAsync(query, ["valid", exact + " a"]));
        StringAssert.Contains(overflow.Message, "index 1");
        StringAssert.Contains(overflow.Message, "257 prepared tokens");
        Assert.AreEqual(0, backend.Evaluations);
        Assert.AreEqual(256L, (await client.RerankAsync(query, [exact])).Usage!.InputTokenCount);
        backend.CancelAfterChunk = true;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => client.RerankAsync(query, [exact], cancellationToken: cancellation.Token));
        backend.CancelAfterChunk = false;
        RerankResponse recovered = await client.RerankAsync(query, ["The giant panda is a bear species endemic to China."]);
        Assert.AreEqual(RerankScoreKind.Probability, recovered.ScoreKind);
        Assert.HasCount(1, recovered.Results);
    }

    private sealed class ObservedBackend(ILLamaRerankingBackend inner, CancellationTokenSource cancellation) : ILLamaRerankingBackend
    {
        internal bool CancelAfterChunk { get; set; }
        internal int Evaluations { get; private set; }
        public int ContextSize => inner.ContextSize;
        public int BatchSize => inner.BatchSize;
        public LLamaToken[] Tokenize(string text) => inner.Tokenize(text);
        public async Task EvaluateAsync(ReadOnlyMemory<LLamaToken> tokens, int position, bool final, CancellationToken cancellationToken)
        {
            this.Evaluations++;
            await inner.EvaluateAsync(tokens, position, final, cancellationToken);
            if (this.CancelAfterChunk) cancellation.Cancel();
        }
        public float[] ReadOutput() => inner.ReadOutput();
        public void Reset() => inner.Reset();
        public void Dispose() => inner.Dispose();
    }

    [TestMethod]
    public async Task QwenRankHead_MatchesIndependentFullPromptReferenceAndCausalChunks()
    {
        IRerankingModelInfo model = Model();
        string path = (string)model.Properties!["path"];
        Assert.AreEqual(LLamaRerankTemplate.Reference, model.Properties["tokenizer.chat_template.rerank"]);
        CollectionAssert.AreEqual(new[] { "yes", "no" }, ((IEnumerable<string>)model.Properties["qwen3.classifier.output_labels"]).ToArray());
        ModelParams parameters = new(path)
        {
            GpuLayerCount = 0, ContextSize = 512, BatchSize = 512, UBatchSize = 512,
            Embeddings = true, PoolingType = LLamaPoolingType.Rank, AttentionType = LLamaAttentionType.Causal, SeqMax = 1,
            NoKqvOffload = true, OpOffload = false, FlashAttention = false,
            TypeK = GGMLType.GGML_TYPE_F32, TypeV = GGMLType.GGML_TYPE_F32
        };
        using LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
        Assert.IsTrue(weights.NativeHandle.HasDecoder);
        Assert.IsFalse(weights.NativeHandle.HasEncoder);
        Assert.IsFalse(weights.Vocab.ShouldAddBOS);
        using LLamaContext context = weights.CreateContext(parameters);
        Assert.AreEqual(LLamaPoolingType.Rank, context.NativeHandle.PoolingType);
        const string query = "What is a panda?";
        string[] documents = ["The giant panda is a bear species endemic to China.", "A bicycle has two wheels.",
            string.Concat(Enumerable.Repeat("Pandas eat mostly bamboo. ", 25))];
        List<float> reference = [];
        long usage = 0;
        // Independently spell out the model-author format and segmentation (Qwen3 model card).
        const string prefix = "<|im_start|>system\nJudge whether the Document meets the requirements based on the Query and the Instruct provided. Note that the answer can only be \"yes\" or \"no\".<|im_end|>\n<|im_start|>user\n";
        const string suffix = "<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";
        Qwen3RerankingProfile profile = new(model, path);
        foreach (string document in documents)
        {
            string body = $"<Instruct>: Given a web search query, retrieve relevant passages that answer the query\n<Query>: {query}\n<Document>: {document}";
            LLamaToken[] tokens = [.. weights.Tokenize(prefix, false, true, Encoding.UTF8),
                .. weights.Tokenize(body, false, true, Encoding.UTF8), .. weights.Tokenize(suffix, false, true, Encoding.UTF8)];
            ScriptedRerankingBackend tokenizer = new() { Tokenizer = text => weights.Tokenize(text, false, true, Encoding.UTF8) };
            CollectionAssert.AreEqual(tokens, profile.Prepare(tokenizer, query, document, null));
            CollectionAssert.AreEqual(tokens, weights.Tokenize(prefix + body + suffix, false, true, Encoding.UTF8));
            usage += tokens.Length;
            Assert.IsTrue(tokens.Length > 32 && tokens.Length <= 512);
            context.NativeHandle.MemoryClear();
            LLamaBatch batch = new();
            for (int i = 0; i < tokens.Length; i++) batch.Add(tokens[i], i, (LLamaSeqId)0, i == tokens.Length - 1);
            Assert.AreEqual(DecodeResult.Ok, await context.DecodeAsync(batch));
            float[] probabilities = context.NativeHandle.GetEmbeddingsSeq((LLamaSeqId)0)[..2].ToArray();
            Assert.IsTrue(probabilities.All(p => float.IsFinite(p) && p >= 0 && p <= 1));
            Assert.AreEqual(1f, probabilities.Sum(), 0.0001f);
            reference.Add(probabilities[0]);
            Console.WriteLine($"Reference LLamaSharp 0.30.0, export {Path.GetFileName(path)}, bytes {new FileInfo(path).Length}, tokens [{string.Join(',', tokens.Select(t => (int)t))}], yes={probabilities[0]:R}, no={probabilities[1]:R}");
        }
        Assert.IsGreaterThan(reference[1], reference[0], "Relevant and unrelated candidates should have the expected semantic ordering.");
        foreach ((int batch, int micro) in new[] { (512, 512), (32, 32), (64, 16) })
        {
            using LLamaRerankerClient client = new(model, new LLamaRerankingOptions
            { ContextSize = 512, GpuLayerCount = 0, BatchSize = batch, MicroBatchSize = micro });
            foreach (bool normalize in new[] { false, true })
            {
                RerankResponse response = await client.RerankAsync(query, documents, new() { NormalizeScores = normalize });
                Assert.AreEqual(RerankScoreKind.Probability, response.ScoreKind);
                Assert.AreEqual(usage, response.Usage!.InputTokenCount);
                Assert.AreEqual(usage, response.Usage.TotalTokenCount);
                Assert.AreEqual(0L, response.Usage.OutputTokenCount);
                foreach (RerankResult result in response.Results)
                    Assert.AreEqual(reference[result.Index], result.Score, 0.0001f, $"Full/chunked rank output differs for batch={batch}, micro={micro}.");
            }
            ArgumentException overflow = await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RerankAsync(query,
                [documents[0], string.Concat(Enumerable.Repeat("bamboo ", 600))]));
            StringAssert.Contains(overflow.Message, "index 1");
            Assert.AreEqual("documents", overflow.ParamName);
            Assert.HasCount(1, (await client.RerankAsync(query, [documents[0]])).Results);
        }
    }
}
