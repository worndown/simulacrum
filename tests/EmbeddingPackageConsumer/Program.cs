using System.Text;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Core;
using Simulacrum.AI.EmbeddingCompatibilityFixture;

// Only public package APIs are used. LegacyImplementations.cs is copied unchanged
// from the pre-embedding source fixture and supplies no embedding/operation members.
using IAIProvider legacy = new LegacyProvider();
IModelInfo legacyModel = legacy.SupportedModels.Single();
Check(legacyModel.Operations == ModelOperations.Chat, "Legacy model chat default");
Check(legacy.SupportedEmbeddingModels.Count == 0, "Legacy provider empty embedding default");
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
      defaults.GpuLayerCount == -1 && defaults.Pooling == LLamaEmbeddingPooling.Auto &&
      defaults.Attention == LLamaEmbeddingAttention.Auto && defaults.Normalize, "Execution option defaults");
LLamaEmbeddingOptions execution = new()
{
    ContextSize = 512,
    GpuLayerCount = 0,
    BatchSize = 512,
    MicroBatchSize = 512,
    Pooling = LLamaEmbeddingPooling.Mean,
    Attention = LLamaEmbeddingAttention.NonCausal,
    Normalize = true
};
Check(Enum.GetValues<LLamaEmbeddingPooling>().SequenceEqual(
    [LLamaEmbeddingPooling.Auto, LLamaEmbeddingPooling.Mean, LLamaEmbeddingPooling.Cls, LLamaEmbeddingPooling.Last]),
    "Public pooling values");
Check(Enum.GetValues<LLamaEmbeddingAttention>().SequenceEqual(
    [LLamaEmbeddingAttention.Auto, LLamaEmbeddingAttention.Causal, LLamaEmbeddingAttention.NonCausal]),
    "Public attention values");
Check((int)ModelOperations.None == 0 && (int)ModelOperations.Chat == 1 &&
      (int)ModelOperations.Embeddings == 2 && (int)ModelOperations.Reranking == 4, "Public operation values");

// Microsoft's interfaces and options must be available through the sole AI package reference.
EmbeddingGenerationOptions requested = new() { Dimensions = 512 };
Embedding<float> vector = new(new float[] { 1, 0 });
Check(requested.Dimensions == 512 && vector.Vector.Length == 2, "Microsoft embedding metadata");
Func<IEmbeddingModelInfo, IEmbeddingGenerator<string, Embedding<float>>> factory = legacy.GetEmbeddingGenerator;
ExpectException<NotSupportedException>(() => factory(specialized));
ExpectException<NotSupportedException>(() => legacy.GetEmbeddingGenerator(specialized, execution));

Check(ModelRegistry.OpenAI.AllEmbeddingModels.Select(model => model.Id).SequenceEqual(
    ["text-embedding-3-small", "text-embedding-3-large", "text-embedding-ada-002"]), "OpenAI embedding registry");
Check(ModelRegistry.OpenAI.TextEmbedding3Small.Equals(embedding), "Publisher/ID identity ignores display metadata");
Check(ModelRegistry.OpenAI.TextEmbedding3Large.DefaultDimensions == 3072 &&
      !ModelRegistry.OpenAI.TextEmbeddingAda002.SupportsDimensionReduction, "OpenAI registry metadata");
Check(ModelRegistry.Google.AllEmbeddingModels.Single().Equals(ModelRegistry.Google.GeminiEmbedding001) &&
      ModelRegistry.Google.GeminiEmbedding001.DefaultDimensions == 3072, "Google embedding registry");
Check(ModelRegistry.OpenAI.AllModels.Concat(ModelRegistry.Google.AllModels)
    .All(model => model.Operations == ModelOperations.Chat), "Chat registries remain separate");

// These files contain only GGUF metadata, no vocabulary, tensors, or native-loadable weights.
string fixtures = Path.GetFullPath(args.Single());
Directory.CreateDirectory(fixtures);
string chatPath = WriteGguf("chat.gguf", "llama", 4096);
string encoderPath = WriteGguf("encoder.gguf", "bert", 512, hiddenWidth: 768, outputWidth: 384, pooling: 1);
string decoderPath = WriteGguf("decoder.gguf", "llama", 2048, hiddenWidth: 1024);
string automaticDecoderPath = WriteGguf("pooled-decoder.gguf", "qwen3", 32768, hiddenWidth: 1024, pooling: 3);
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
using IAIProvider cold = AIProviderFactory.Default.CreateLLamaProvider(discovery);
Check(cold.SupportedModels.Single().Id == "chat", "Packaged chat discovery");
Check(cold.SupportedEmbeddingModels.Count == 3, "Packaged embedding discovery");
IEmbeddingModelInfo encoder = cold.SupportedEmbeddingModels.Single(model => model.Id == "encoder");
IEmbeddingModelInfo decoder = cold.SupportedEmbeddingModels.Single(model => model.Id == "decoder");
IEmbeddingModelInfo automaticDecoder = cold.SupportedEmbeddingModels.Single(model => model.Id == "pooled-decoder");
Check(encoder.DefaultDimensions == 384 && encoder.ContextLength == 512 &&
      !encoder.SupportsDimensionReduction && (string)encoder.Properties!["path"] == encoderPath,
    "Automatic encoder/output width discovery");
Check(decoder.DefaultDimensions == 128 &&
      ((LLamaModelOptions)decoder.Properties!["llama.options"]).Operations == ModelOperations.Embeddings,
    "Sidecar/programmatic precedence");
Check(automaticDecoder.DefaultDimensions == 1024 && automaticDecoder.ContextLength == 32768 &&
      (string)automaticDecoder.Properties!["qwen3.pooling_type"] == "3" &&
      !automaticDecoder.Properties.ContainsKey("qwen3.embedding_length_out") &&
      ((LLamaModelOptions)automaticDecoder.Properties["llama.options"]).Operations == ModelOperations.Embeddings,
    "Automatic decoder/hidden width discovery without operation overrides");
Check((string)encoder.Properties!["bert.embedding_length"] == "768" &&
      (string)encoder.Properties["bert.attention.causal"] == "False", "Retained GGUF metadata");
// Bind both public metadata signatures and exercise validation before native initialization.
Func<IEmbeddingModelInfo, IEmbeddingGenerator<string, Embedding<float>>> localFactory = cold.GetEmbeddingGenerator;
Func<IEmbeddingModelInfo, LLamaEmbeddingOptions, IEmbeddingGenerator<string, Embedding<float>>> localOptionsFactory =
    cold.GetEmbeddingGenerator;
EmbeddingModelInfo withoutPath = new(encoder.Publisher, encoder.Id, encoder.Name,
    encoder.ContextLength, encoder.DefaultDimensions);
ExpectException<InvalidOperationException>(() => localFactory(withoutPath));
ExpectException<ArgumentOutOfRangeException>(() => localOptionsFactory(encoder, execution with { ContextSize = 0 }));
ExpectException<NotSupportedException>(() => localOptionsFactory(encoder, execution with { MicroBatchSize = 128 }));
ExpectException<NotSupportedException>(() => localOptionsFactory(encoder, execution with { Normalize = false }));

// On Windows, denying all input reads makes rediscovery fail: success proves warm cache restoration.
List<FileStream> locks = [];
try
{
    foreach (string path in new[] { chatPath, encoderPath, decoderPath, automaticDecoderPath, sidecarPath })
        locks.Add(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None));
    using IAIProvider warm = AIProviderFactory.Default.CreateLLamaProvider(discovery);
    Check(warm.SupportedModels.Single().Id == "chat", "Warm chat restoration");
    Check(warm.SupportedEmbeddingModels.Select(model => (model.Id, model.ContextLength, model.DefaultDimensions))
        .SequenceEqual(cold.SupportedEmbeddingModels.Select(model => (model.Id, model.ContextLength, model.DefaultDimensions))),
        "Cold/warm embedding equivalence");
}
finally
{
    foreach (FileStream stream in locks) stream.Dispose();
}

Console.WriteLine("Fresh embedding package consumer passed: public API, two metadata factory overloads, execution validation, legacy defaults, registries, and cold/warm GGUF discovery.");

string WriteGguf(string filename, string architecture, int context, int? hiddenWidth = null, int? outputWidth = null, int? pooling = null)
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
    metadata.Add(($"{architecture}.attention.causal", false));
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

static void ExpectException<T>(Action action) where T : Exception
{
    try { action(); }
    catch (Exception exception) when (exception.GetType() == typeof(T)) { return; }
    throw new InvalidOperationException($"Expected exactly {typeof(T).Name}.");
}
