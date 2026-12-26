using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.EmbeddingCompatibilityFixture;

// Only public package APIs are used. LegacyImplementations.cs is copied unchanged
// from the pre-embedding source fixture and supplies no embedding/reranking/operation members.
using IAIProvider legacy = new LegacyProvider();
IModelInfo legacyModel = legacy.SupportedModels.Single();
Check(legacyModel.Operations == ModelOperations.Chat, "Legacy model chat default");
Check(legacy.SupportedEmbeddingModels.Count == 0, "Legacy provider empty embedding default");
Check(legacy.SupportedRerankingModels.Count == 0, "Legacy provider empty reranking default");
await legacy.RefreshModelsAsync();
Check(((LegacyProvider)legacy).RefreshCount == 1, "Legacy provider original dispatch");

Dictionary<string, object> properties = new() { ["source"] = "consumer" };
EmbeddingModelInfo embedding = new("OpenAI", "text-embedding-3-small", "Consumer display name",
    contextLength: 8192, defaultDimensions: 1536, supportsDimensionReduction: true, properties: properties);
properties["source"] = "changed";
IEmbeddingModelInfo specialized = embedding;
IModelInfo baseModel = specialized;
Check(baseModel.Operations == ModelOperations.Embeddings, "Embedding operation through base interface");
Check(specialized.DefaultDimensions == 1536 && specialized.SupportsDimensionReduction, "Embedding dimensions");
Check(baseModel.MaxTokens == 0 && baseModel.Features == Features.None &&
      baseModel.Reasoning == ReasoningCapabilities.None, "Embedding feature invariants");
Check(baseModel.InputModality == Modalities.Text && baseModel.OutputModality == Modalities.Vector &&
      (int)Modalities.Vector == 64, "Embedding modalities");
Check((string)embedding.Properties!["source"] == "consumer", "Copied properties");
ExpectException<NotSupportedException>(() => ((IDictionary<string, object>)embedding.Properties).Clear());
ExpectException<ArgumentOutOfRangeException>(() => new EmbeddingModelInfo("Publisher", "id", "Name", 0, 384));
ExpectException<ArgumentOutOfRangeException>(() => new EmbeddingModelInfo("Publisher", "id", "Name", 512, 0));

LLamaEmbeddingOptions defaults = new();
Check(defaults.ContextSize is null && defaults.BatchSize is null && defaults.MicroBatchSize is null &&
      defaults.GpuLayerCount == -1, "Execution option defaults");
LLamaEmbeddingOptions execution = new()
{
    ContextSize = 512,
    GpuLayerCount = 0,
    BatchSize = 512,
    MicroBatchSize = 512
};
Check((int)ModelOperations.None == 0 && (int)ModelOperations.Chat == 1 &&
      (int)ModelOperations.Embeddings == 2 && (int)ModelOperations.Reranking == 4, "Public operation values");

// Microsoft's interfaces and options must be available through the sole AI package reference.
EmbeddingGenerationOptions requested = new() { Dimensions = 512 };
Embedding<float> vector = new(new float[] { 1, 0 });
Check(requested.Dimensions == 512 && vector.Vector.Length == 2, "Microsoft embedding metadata");
Func<IEmbeddingModelInfo, IEmbeddingGenerator<string, Embedding<float>>> factory = legacy.GetEmbeddingGenerator;
ExpectException<NotSupportedException>(() => factory(specialized));
ExpectException<NotSupportedException>(() => legacy.GetEmbeddingGenerator(specialized, execution));

RerankingModelInfo reranking = new("Consumer", "Qwen3-Reranker-consumer", "Qwen3 Reranker consumer",
    contextLength: 40960, properties: properties);
IRerankingModelInfo specializedRank = reranking;
IModelInfo baseRank = specializedRank;
Check(baseRank.Operations == ModelOperations.Reranking && baseRank.MaxTokens == 0 &&
      baseRank.Features == Features.None && baseRank.Reasoning == ReasoningCapabilities.None,
    "Reranking operation and feature invariants");
Check(baseRank.InputModality == Modalities.Text && baseRank.OutputModality == Modalities.Scalar &&
      (int)Modalities.Scalar == 128, "Reranking scalar modality");
properties["source"] = "changed again";
Check((string)reranking.Properties!["source"] == "changed", "Reranking copied properties");
ExpectException<NotSupportedException>(() => ((IDictionary<string, object>)reranking.Properties).Clear());
LLamaRerankingOptions rankDefaults = new();
Check(rankDefaults.ContextSize is null && rankDefaults.BatchSize is null && rankDefaults.MicroBatchSize is null &&
      rankDefaults.GpuLayerCount == -1, "Reranking execution defaults");
Func<IRerankingModelInfo, IReranker> legacyRankFactory = legacy.GetReranker;
Func<IRerankingModelInfo, LLamaRerankingOptions, IReranker> legacyRankOptionsFactory = legacy.GetReranker;
ExpectException<NotSupportedException>(() => legacyRankFactory(specializedRank));
ExpectException<NotSupportedException>(() => legacyRankOptionsFactory(specializedRank, rankDefaults));
Check(typeof(IReranker).IsAssignableFrom(typeof(LLamaRerankerClient)), "Bundled local reranker client");

RerankOptions rankRequest = new()
{
    TopN = 2, NormalizeScores = true, Instruction = "Find relevant passages.",
    AdditionalProperties = new() { ["source"] = properties }
};
RerankOptions cloned = rankRequest.Clone();
Check(cloned.TopN == 2 && cloned.NormalizeScores && cloned.Instruction == rankRequest.Instruction &&
      !ReferenceEquals(cloned.AdditionalProperties, rankRequest.AdditionalProperties) &&
      ReferenceEquals(cloned.AdditionalProperties!["source"], properties), "Reranking options clone");
List<RerankResult> results = [new(1, 0.8f), new(0, 0.2f)];
RerankResponse rankResponse = new(results)
{
    ModelId = reranking.Id, ScoreKind = RerankScoreKind.Probability,
    Usage = new UsageDetails { InputTokenCount = 42, TotalTokenCount = 42, OutputTokenCount = 0 }
};
results.Clear();
Check(rankResponse.Results.Select(result => result.Index).SequenceEqual([1, 0]) &&
      rankResponse.Results[0].Score == 0.8f && rankResponse.IsNormalized &&
      rankResponse.Usage.InputTokenCount == 42 && rankResponse.RawRepresentation is null,
    "Reranking response snapshot and score metadata");
ExpectException<NotSupportedException>(() => ((IList<RerankResult>)rankResponse.Results).Clear());
ExpectException<ArgumentOutOfRangeException>(() => new RerankResult(-1, 0.5f));
ExpectException<ArgumentOutOfRangeException>(() => new RerankResult(0, float.NaN));
using (IReranker services = new MetadataOnlyReranker(reranking))
{
    Check(ReferenceEquals(services, services.GetRequiredService<IReranker>()) &&
          ReferenceEquals(reranking, services.GetRequiredService<IModelInfo>()) &&
          ReferenceEquals(reranking, services.GetRequiredService<IRerankingModelInfo>()), "Reranker service discovery");
    RerankerMetadata hosting = services.GetRequiredService<RerankerMetadata>();
    Check(hosting.ProviderName == "LLama" && hosting.ProviderUri is null && hosting.DefaultModelId == reranking.Id,
        "Reranker hosting metadata");
    Check(services.GetService<string>() is null && services.GetService<IReranker>("key") is null,
        "Unknown and keyed reranker services");
    ExpectException<ArgumentNullException>(() => services.GetService(null!));
    ExpectException<InvalidOperationException>(() => services.GetRequiredService<string>());
}

Check(ModelRegistry.OpenAI.AllEmbeddingModels.Select(model => model.Id).SequenceEqual(
    ["text-embedding-ada-002", "text-embedding-3-small", "text-embedding-3-large"]), "OpenAI embedding registry");
Check(ModelRegistry.OpenAI.TextEmbedding3Small.Equals(embedding), "Publisher/ID identity ignores display metadata");
Check(ModelRegistry.OpenAI.TextEmbedding3Large.DefaultDimensions == 3072 &&
      !ModelRegistry.OpenAI.TextEmbeddingAda002.SupportsDimensionReduction, "OpenAI registry metadata");
Check(ModelRegistry.Google.AllEmbeddingModels.Single().Equals(ModelRegistry.Google.GeminiEmbedding001) &&
      ModelRegistry.Google.GeminiEmbedding001.DefaultDimensions == 3072, "Google embedding registry");
Check(ModelRegistry.OpenAI.AllModels.Concat(ModelRegistry.Google.AllModels)
    .All(model => model.Operations == ModelOperations.Chat), "Chat registries remain separate");

string fixtures = Path.GetFullPath(args.Single());
Directory.CreateDirectory(fixtures);
// The recorded DLL must resolve dependencies from the fresh package, never frozen abstractions.
string compatibilityDirectory = Path.Combine(fixtures, "legacy-compatibility");
string compatibilityPath = Path.Combine(compatibilityDirectory, "Simulacrum.AI.EmbeddingCompatibilityFixture.dll");
using (JsonDocument baseline = JsonDocument.Parse(File.ReadAllText(Path.Combine(compatibilityDirectory, "baseline.json"))))
{
    Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(compatibilityPath))) ==
          baseline.RootElement.GetProperty("fixtureSha256").GetString(), "Frozen legacy binary hash");
}
var compatibilityAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(compatibilityPath);
Type providerType = compatibilityAssembly.GetType("Simulacrum.AI.EmbeddingCompatibilityFixture.LegacyProvider", throwOnError: true)!;
using (IAIProvider frozen = (IAIProvider)Activator.CreateInstance(providerType)!)
{
    Check(providerType.GetInterfaces().Single(type => type.Name == nameof(IAIProvider)) == typeof(IAIProvider) &&
          providerType.GetProperty("SupportedRerankingModels") is null &&
          !providerType.GetMethods().Any(method => method.Name == "GetReranker"), "Frozen provider uses packaged abstractions and defaults");
    Check(frozen.SupportedModels.Single().Operations == ModelOperations.Chat &&
          frozen.SupportedEmbeddingModels.Count == 0 && frozen.SupportedRerankingModels.Count == 0,
        "Frozen provider legacy catalogs");
    ExpectException<NotSupportedException>(() => frozen.GetReranker(reranking));
    ExpectException<NotSupportedException>(() => frozen.GetReranker(reranking, rankDefaults));
    await frozen.RefreshModelsAsync();
    Check((int)providerType.GetProperty("RefreshCount")!.GetValue(frozen)! == 1, "Frozen provider original dispatch");
}
// These files contain only GGUF metadata, no vocabulary, tensors, or native-loadable weights.
string chatPath = WriteGguf("chat.gguf", "llama", 4096);
string encoderPath = WriteGguf("encoder.gguf", "bert", 512, hiddenWidth: 768, outputWidth: 384, pooling: 1);
string decoderPath = WriteGguf("decoder.gguf", "llama", 2048, hiddenWidth: 1024);
string automaticDecoderPath = WriteGguf("pooled-decoder.gguf", "qwen3", 32768, hiddenWidth: 1024, pooling: 3);
const string rerankTemplate = "<|im_start|>system\nJudge whether the Document meets the requirements based on the Query and the Instruct provided. Note that the answer can only be \"yes\" or \"no\".<|im_end|>\n<|im_start|>user\n<Instruct>: Given a web search query, retrieve relevant passages that answer the query\n<Query>: {query}\n<Document>: {document}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";
string[] rankPaths = new[] { "0.6B", "4B", "8B" }.Select(size => WriteGguf(
    $"Qwen3-Reranker-{size}-BF16.gguf", "qwen3", 40960, pooling: 4,
    name: $"Qwen3 Reranker {size}", template: rerankTemplate, labels: ["yes", "no"], causal: true)).ToArray();
string sidecarPath = decoderPath + ".simulacrum.json";
File.WriteAllText(sidecarPath, """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":256}""");
LLamaProviderOptions discovery = new()
{
    ModelsDirectoryPath = fixtures,
    ModelOverrides = new Dictionary<string, LLamaModelOptions>
    {
        // Non-null programmatic dimensions override the sidecar independently of operations.
        ["decoder.gguf"] = new() { EmbeddingDimensions = 128 }
    }
};
using IAIProvider provider = AIProviderFactory.Default.CreateLLamaProvider(discovery);
Check(provider.SupportedModels.Count == 0 && provider.SupportedEmbeddingModels.Count == 0 &&
      provider.SupportedRerankingModels.Count == 0, "New provider starts empty");
await provider.RefreshModelsAsync();
Check(provider.SupportedModels.Single().Id == "chat", "Packaged chat discovery");
Check(provider.SupportedEmbeddingModels.Count == 3, "Packaged embedding discovery");
Check(provider.SupportedRerankingModels.Count == 3, "Packaged Qwen reranking discovery");
foreach (IRerankingModelInfo rank in provider.SupportedRerankingModels)
{
    Check(rank.Operations == ModelOperations.Reranking && rank.ContextLength == 40960 &&
          rankPaths.Contains((string)rank.Properties!["path"]) && (string)rank.Properties["arch"] == "qwen3" &&
          (string)rank.Properties["llama.reranking_detection"] == "rank-pooling" &&
          (string)rank.Properties["tokenizer.chat_template.rerank"] == rerankTemplate &&
          ((IEnumerable<string>)rank.Properties["qwen3.classifier.output_labels"]).SequenceEqual(["yes", "no"]) &&
          ((LLamaModelOptions)rank.Properties["llama.options"]).Operations == ModelOperations.Reranking,
        "Automatic Qwen metadata without embedding width or overrides");
}
IEmbeddingModelInfo encoder = provider.SupportedEmbeddingModels.Single(model => model.Id == "encoder");
IEmbeddingModelInfo decoder = provider.SupportedEmbeddingModels.Single(model => model.Id == "decoder");
IEmbeddingModelInfo automaticDecoder = provider.SupportedEmbeddingModels.Single(model => model.Id == "pooled-decoder");
Check(encoder.DefaultDimensions == 384 && encoder.ContextLength == 512 &&
      encoder.SupportsDimensionReduction && (string)encoder.Properties!["path"] == encoderPath,
    "Automatic encoder/output width discovery");
Check(decoder.DefaultDimensions == 128 && decoder.SupportsDimensionReduction &&
      ((LLamaModelOptions)decoder.Properties!["llama.options"]).Operations == ModelOperations.Embeddings,
    "Sidecar/programmatic precedence");
Check(automaticDecoder.DefaultDimensions == 1024 && automaticDecoder.SupportsDimensionReduction && automaticDecoder.ContextLength == 32768 &&
      (string)automaticDecoder.Properties!["qwen3.pooling_type"] == "3" &&
      !automaticDecoder.Properties.ContainsKey("qwen3.embedding_length_out") &&
      ((LLamaModelOptions)automaticDecoder.Properties["llama.options"]).Operations == ModelOperations.Embeddings,
    "Automatic decoder/hidden width discovery without operation overrides");
Check((string)encoder.Properties!["bert.embedding_length"] == "768" &&
      (string)encoder.Properties["bert.attention.causal"] == "False", "Retained GGUF metadata");
// Bind both public metadata signatures and exercise validation before native initialization.
Func<IEmbeddingModelInfo, IEmbeddingGenerator<string, Embedding<float>>> localFactory = provider.GetEmbeddingGenerator;
Func<IEmbeddingModelInfo, LLamaEmbeddingOptions, IEmbeddingGenerator<string, Embedding<float>>> localOptionsFactory =
    provider.GetEmbeddingGenerator;
EmbeddingModelInfo withoutPath = new(encoder.Publisher, encoder.Id, encoder.Name,
    encoder.ContextLength, encoder.DefaultDimensions);
ExpectException<InvalidOperationException>(() => localFactory(withoutPath));
ExpectException<ArgumentOutOfRangeException>(() => localOptionsFactory(encoder, execution with { ContextSize = 0 }));
ExpectException<NotSupportedException>(() => localOptionsFactory(encoder, execution with { MicroBatchSize = 128 }));

Func<IRerankingModelInfo, IReranker> localRankFactory = provider.GetReranker;
Func<IRerankingModelInfo, LLamaRerankingOptions, IReranker> localRankOptionsFactory = provider.GetReranker;
IRerankingModelInfo discoveredRank = provider.SupportedRerankingModels.Single(model => model.Id == "Qwen3-Reranker-0.6B-BF16");
RerankingModelInfo rankWithoutPath = new(discoveredRank.Publisher, discoveredRank.Id, discoveredRank.Name,
    discoveredRank.ContextLength);
ExpectException<ArgumentException>(() => localRankFactory(rankWithoutPath));
ExpectException<ArgumentException>(() => localRankOptionsFactory(rankWithoutPath, rankDefaults));
RerankingModelInfo missingRank = new(discoveredRank.Publisher, discoveredRank.Id, discoveredRank.Name,
    discoveredRank.ContextLength, new Dictionary<string, object> { ["path"] = Path.Combine(fixtures, "missing.gguf") });
ExpectException<FileNotFoundException>(() => localRankFactory(missingRank));
foreach (LLamaRerankingOptions invalid in new LLamaRerankingOptions[]
{
    new() { ContextSize = 0 }, new() { ContextSize = 40961 }, new() { GpuLayerCount = -2 },
    new() { BatchSize = 0 }, new() { MicroBatchSize = 0 },
    new() { BatchSize = 64 }, new() { BatchSize = 64, MicroBatchSize = 65 }
})
    ExpectException<ArgumentOutOfRangeException>(() => localRankOptionsFactory(discoveredRank, invalid));
// Valid execution settings still reject these header-only fixtures at head validation, before native loading.
Check(ExpectException<NotSupportedException>(() => localRankFactory(discoveredRank)).Message.Contains("cls.output.weight") &&
      ExpectException<NotSupportedException>(() => localRankOptionsFactory(discoveredRank,
          new() { ContextSize = 2048, GpuLayerCount = 0, BatchSize = 64, MicroBatchSize = 16 }))
          .Message.Contains("cls.output.weight"), "Both reranking factories validate the required head before native loading");

using IAIProvider other = AIProviderFactory.Default.CreateLLamaProvider(discovery);
Check(other.SupportedModels.Count == 0 && other.SupportedEmbeddingModels.Count == 0 &&
      other.SupportedRerankingModels.Count == 0, "Provider instances have independent catalogs");
await other.RefreshModelsAsync();
Check(other.SupportedModels.Single().Id == "chat", "Independent chat discovery");
Check(other.SupportedEmbeddingModels.Select(model => (model.Id, model.ContextLength, model.DefaultDimensions, model.SupportsDimensionReduction))
    .SequenceEqual(provider.SupportedEmbeddingModels.Select(model => (model.Id, model.ContextLength, model.DefaultDimensions, model.SupportsDimensionReduction))),
    "Independent embedding equivalence");
Check(other.SupportedRerankingModels.Select(model => (model.Id, model.ContextLength))
    .SequenceEqual(provider.SupportedRerankingModels.Select(model => (model.Id, model.ContextLength))),
    "Independent reranking equivalence");
foreach (IRerankingModelInfo rank in other.SupportedRerankingModels)
{
    Check((string)rank.Properties!["tokenizer.chat_template.rerank"] == rerankTemplate &&
          ((IEnumerable<string>)rank.Properties["qwen3.classifier.output_labels"]).SequenceEqual(["yes", "no"]) &&
          (string)rank.Properties["llama.reranking_detection"] == "rank-pooling" &&
          rankPaths.Contains((string)rank.Properties["path"]) &&
          ((LLamaModelOptions)rank.Properties["llama.options"]).Operations == ModelOperations.Reranking,
        "Rediscovered reranking template, labels, path, and detection");
}

WriteGguf("additional.gguf", "llama", 4096);
await provider.RefreshModelsAsync();
Check(provider.SupportedModels.Count == 2 && other.SupportedModels.Count == 1, "Explicit rediscovery is isolated");

Console.WriteLine("Fresh embedding and reranking package consumer passed: public APIs, services, both metadata factory overloads, execution/head validation, source and frozen-binary legacy defaults, registries, and three in-memory GGUF catalogs. No native weights were loaded.");

string WriteGguf(string filename, string architecture, int context, int? hiddenWidth = null, int? outputWidth = null,
    int? pooling = null, string? name = null, string? template = null, string[]? labels = null, bool causal = false)
{
    string path = Path.Combine(fixtures, filename);
    List<(string Key, object Value)> metadata =
    [
        ("general.architecture", architecture),
        ("general.organization", "Consumer"),
        ($"{architecture}.context_length", context)
    ];
    if (hiddenWidth is { } hidden) metadata.Add(($"{architecture}.embedding_length", hidden));
    if (outputWidth is { } output) metadata.Add(($"{architecture}.embedding_length_out", output));
    if (pooling is { } type) metadata.Add(($"{architecture}.pooling_type", type));
    if (name is not null) metadata.Add(("general.name", name));
    if (template is not null) metadata.Add(("tokenizer.chat_template.rerank", template));
    if (labels is not null) metadata.Add(($"{architecture}.classifier.output_labels", labels));
    metadata.Add(($"{architecture}.attention.causal", causal));
    using BinaryWriter writer = new(File.Create(path), Encoding.UTF8);
    writer.Write(0x46554747u);
    writer.Write(3u);
    writer.Write(0UL); // Tensor count.
    writer.Write((ulong)metadata.Count);
    foreach ((string key, object value) in metadata)
    {
        WriteString(writer, key);
        switch (value)
        {
            case string text: writer.Write(8u); WriteString(writer, text); break;
            case int number: writer.Write(5u); writer.Write(number); break;
            case bool flag: writer.Write(7u); writer.Write(flag); break;
            case string[] strings:
                writer.Write(9u); writer.Write(8u); writer.Write((ulong)strings.Length);
                foreach (string item in strings) WriteString(writer, item);
                break;
            default: throw new InvalidOperationException("Unsupported fixture metadata value.");
        }
    }
    return path;
}

static void WriteString(BinaryWriter writer, string text)
{
    byte[] bytes = Encoding.UTF8.GetBytes(text);
    writer.Write((ulong)bytes.Length);
    writer.Write(bytes);
}

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException($"Package acceptance failed: {name}");
}

static T ExpectException<T>(Action action) where T : Exception
{
    try { action(); }
    catch (Exception exception) when (exception.GetType() == typeof(T)) { return (T)exception; }
    throw new InvalidOperationException($"Expected exactly {typeof(T).Name}.");
}

// Exercises public metadata/service composition only; scoring acceptance belongs to the native suite.
sealed class MetadataOnlyReranker(IRerankingModelInfo model) : RerankerBase(model, Provider.LLama)
{
    public override Task<RerankResponse> RerankAsync(string query, IEnumerable<string> documents,
        RerankOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This consumer checks service discovery without native inference.");

    public override void Dispose() { }
}
