# Embedding model catalogs

Simulacrum.AI discovers embedding models for OpenAI, Google, and local LLaMA GGUF
files. Catalogs expose the metadata and configuration used to create embedding
generators, including local normalized sequence embeddings.

Install `Simulacrum.AI` to reference both the Simulacrum types and Microsoft's
`IEmbeddingGenerator<string, Embedding<float>>` interface. No separate Simulacrum
embedding package is needed.

## Browse the catalogs

```csharp
using Simulacrum.AI;

// Reads OPENAI_API_KEY. Creation loads a cache or performs model discovery.
using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
foreach (IEmbeddingModelInfo model in provider.SupportedEmbeddingModels)
{
    Console.WriteLine($"{model.Id}: {model.DefaultDimensions} dimensions, " +
                      $"{model.ContextLength} input tokens, reduction={model.SupportsDimensionReduction}");
}
await provider.RefreshModelsAsync();
```

`SupportedModels` remains the chat catalog. `SupportedEmbeddingModels` contains
only embedding descriptors; Azure, Anthropic, DeepSeek, and OpenRouter return an
empty embedding catalog. Initialization and refresh update both catalogs through
the same lifecycle. Previously returned collections remain unchanged after refresh;
failed or cancelled refreshes preserve both catalogs and the previous cache.

Catalog entries require known, valid metadata and are not exhaustive provider
inventories. Use `Id` as the request identifier and `Name` for display. IDs retain
their exact spelling; Google discovery removes the leading `models/` prefix.

The separate `ModelRegistry.OpenAI.AllEmbeddingModels` and
`ModelRegistry.Google.AllEmbeddingModels` collections contain these definitions:

| Publisher | Model ID | Default dimensions | Input token limit | Dimension reduction |
|---|---|---:|---:|---|
| OpenAI | `text-embedding-3-small` | 1536 | 8192 | Yes |
| OpenAI | `text-embedding-3-large` | 3072 | 8192 | Yes |
| OpenAI | `text-embedding-ada-002` | 1536 | 8192 | No |
| Google | `gemini-embedding-001` | 3072 | 2048 | Yes |

Individual definitions are available as `ModelRegistry.OpenAI.TextEmbedding3Small`,
`TextEmbedding3Large`, `TextEmbeddingAda002`, and
`ModelRegistry.Google.GeminiEmbedding001`. Existing `AllModels` collections remain
chat-only, including Azure's registry-backed catalog.

OpenAI includes only exact registered IDs returned by its model-list response.
Google classifies the exact `embedContent` action before chat actions, including
when a model advertises both. Google uses the API input token limit when supplied
and the registry limit otherwise; dimensions and reduction support require an
exact registry match. Unknown dimensions and invalid required metadata are traced
and skipped. The initial Google registry covers text-only `gemini-embedding-001`.

Cloud caches keep their version-1 envelopes and raw responses. Updated decoders
can expose newly registered embeddings from an existing valid cache without a
network request. See [provider configuration and caching](packages.md#supported-providers).

## Metadata and compatibility

`IEmbeddingModelInfo` extends `IModelInfo` with `DefaultDimensions` and
`SupportsDimensionReduction`. It reports `ModelOperations.Embeddings` even through
`IModelInfo`. Legacy `IModelInfo` implementations and `ModelInfo` report `Chat`.
Built-in descriptors have one operation; `Reranking` and combined operations are
reserved for later work.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Core;

EmbeddingModelInfo model = new(
    publisher: "OpenAI",
    id: "text-embedding-3-small",
    name: "Text Embedding 3 Small",
    contextLength: 8192,
    defaultDimensions: 1536,
    supportsDimensionReduction: true);
IModelInfo baseModel = model;
Console.WriteLine(baseModel.Operations); // Embeddings
EmbeddingGenerationOptions requested = new() { Dimensions = 512 };
```

`EmbeddingModelInfo` requires a nonblank publisher and ID and positive context
length and dimensions. It reports text input, `Modalities.Vector` output (value
64), `MaxTokens = 0`, `Features.None`, and `ReasoningCapabilities.None`. It copies
supplied properties into a read-only dictionary. Equality and hashing use the
existing publisher-and-ID identity; display names, dimensions, and operations do
not change identity. The `ModelInfo` constructor and its positive token-limit
validation are unchanged.

`DefaultDimensions` describes the normal vector width. Microsoft's existing
`EmbeddingGenerationOptions.Dimensions` expresses a requested width. Dimension
requests for local generators must match the model's advertised width.

Existing provider implementations need no new members: `IAIProvider` defaults to
an empty embedding catalog and `NotSupportedException` for both metadata-based
embedding factory overloads. Existing source implementations and a frozen pre-change
binary are covered by compatibility checks.

## Factory behavior

All factory overloads return the Microsoft
`IEmbeddingGenerator<string, Embedding<float>>` type and accept embedding metadata:

| Provider | `GetEmbeddingGenerator(IEmbeddingModelInfo)` | Metadata + `LLamaEmbeddingOptions` |
|---|---|---|
| OpenAI, Google, Azure | Creates a generator | `NotSupportedException` |
| LLaMA | Creates a generator with default execution settings | Creates a generator with validated execution settings |
| Anthropic, DeepSeek, OpenRouter | `NotSupportedException` | `NotSupportedException` |

For an initialized OpenAI provider, create a generator from registered metadata:

```csharp
using IEmbeddingGenerator<string, Embedding<float>> generator =
    provider.GetEmbeddingGenerator(ModelRegistry.OpenAI.TextEmbedding3Small);
GeneratedEmbeddings<Embedding<float>> vectors = await generator.GenerateAsync(["Hello"]);
```

Provider creation can perform discovery. Cloud generators accept model metadata
independently of catalog completeness. LLaMA requires discovered metadata, including
the model file path, validates execution settings, and loads local weights during
generator construction.

## Local discovery and execution options

See [local embedding configuration](llama.md#embedding-models) for sidecar and
programmatic examples, classification rules, dimension resolution, and cache behavior.
Discovery is metadata-only and needs no native model loading. Use the existing
`Properties["path"]` to distinguish duplicate filename IDs. Local dimension
reduction defaults to false.

`LLamaModelOptions.Operations` and `EmbeddingDimensions` configure **discovery**.
`LLamaEmbeddingOptions` configures local **execution** settings:

```csharp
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
using IEmbeddingGenerator<string, Embedding<float>> generator =
    provider.GetEmbeddingGenerator(discoveredModel, execution);
GeneratedEmbeddings<Embedding<float>> vectors = await generator.GenerateAsync(["Hello"]);
```

| Property | Default | Execution behavior |
|---|---|---|
| `ContextSize` | `null` | Maximum input context in tokens; null uses the model context length |
| `GpuLayerCount` | `-1` | All layers on GPU; `0` for CPU or a positive layer count |
| `BatchSize` | `null` | Logical batch size; null retains the SDK default, currently 512 |
| `MicroBatchSize` | `null` | Physical micro-batch size; null independently retains the SDK default, currently 512 |
| `Pooling` | `Auto` | Inherit native settings; explicit values: `Mean`, `Cls`, `Last` |
| `Attention` | `Auto` | Inherit native settings; explicit values: `Causal`, `NonCausal` |
| `Normalize` | `true` | Use the SDK's L2 normalization; false is unsupported |

Explicit sizes must be positive, context size must not exceed the advertised model
context length, GPU layer count must be at least -1, and enum values must be recognized.
Resolved batch and micro-batch sizes must be equal: setting only one to 128 leaves
the other at its SDK default of 512 and is rejected. Unequal resolved batches and
`Normalize = false` throw `NotSupportedException` before native initialization or
weight loading. The public options contain no LLamaSharp types.

Every local input must fit in both the configured context and one resolved batch:
`maximum input tokens = min(ContextSize, BatchSize)`, after resolving null defaults.
Token counts use the model tokenizer and include special tokens. This limit applies
to all pooling and attention modes, including causal decoders using `Last` pooling.
For example, with a model context of at least 2048 tokens:

```csharp
// A larger context alone still accepts at most 512 tokens per input.
LLamaEmbeddingOptions largerContext = new() { ContextSize = 2048 };
// Raising both batch sizes accepts up to 1024 tokens per input.
LLamaEmbeddingOptions largerInputs = largerContext with
{
    BatchSize = 1024,
    MicroBatchSize = 1024
};
```

Inputs exceeding either limit throw `ArgumentException` with parameter name
`values`, the input index, token count, and limit. Context overflow is checked first.
Batch overflow can be resolved by increasing `BatchSize` and `MicroBatchSize` together,
subject to the configured context limit. Inputs are processed in order; an offending
input is rejected before embedding, and a failed request returns no partial result.

`Auto` pooling and attention map to native `Unspecified` settings. A temporary live
context verifies that effective pooling is `Mean`, `CLS`, or `Last`. Per-token, rank,
and unknown pooling are rejected; a model that inherits per-token pooling needs an
explicit supported sequence-pooling option. Each input must return exactly one
vector with `DefaultDimensions` components, or generation throws
`InvalidOperationException`. The SDK normalizes each vector once. Requests on a
generator are serialized, including token counting and input-limit validation.

## Offline validation

The Verify workflow runs cloud/contract tests in `Simulacrum.Tests.slnx` and runs
the LLaMA project separately with `tests/LLama.Tests/offline.runsettings`. That
setting selects `TestCategory=Unit` and enables guards against model loading and
default HTTP requests. Native and local-fixture tests remain opt-in. Dependency
restore can access NuGet; test execution requires no cloud credentials or weights.

From the repository root, validate a unique local prerelease package and a freshly
copied consumer without publishing:

```powershell
./scripts/Test-EmbeddingPackageConsumer.ps1
./scripts/Test-JournalPackageConsumer.ps1
```

The standalone embedding check validates the bundled assemblies, symbols,
documentation, dependencies, legacy interface defaults, Microsoft embedding types,
the two metadata factory overloads, registries, and cold/warm GGUF discovery using
metadata-only fixtures. Local factory checks verify missing-path and execution-option
validation before native initialization: zero context size, unequal batch sizes, and
disabled normalization are rejected. These fixtures contain no native-loadable weights.
The journal check runs the same embedding consumer against its freshly packed AI
package as well as the journal and Markdown backup consumer.

Multimodal embedding inputs, dual-operation built-in models, reranking execution, and retrieval storage
remain follow-up work.
