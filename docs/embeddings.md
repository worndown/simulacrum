# Embedding model catalogs

Simulacrum.AI discovers embedding models for OpenAI, Google, and local LLaMA GGUF
files. This milestone delivers catalogs, metadata, configuration, and factory
contracts. **Embedding generator factories are stubs and cannot generate vectors.**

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
requests are not executed or enforced in this milestone.

Existing provider implementations need no new members: `IAIProvider` defaults to
an empty embedding catalog and `NotSupportedException` for all three embedding
factory overloads. Existing source implementations and a frozen pre-change binary
are covered by compatibility checks.

## Factory behavior in this milestone

All factory overloads return the Microsoft
`IEmbeddingGenerator<string, Embedding<float>>` type in their signatures, but
currently throw immediately:

| Provider | `GetEmbeddingGenerator(string)` | `GetEmbeddingGenerator(IEmbeddingModelInfo)` | Metadata + `LLamaEmbeddingOptions` |
|---|---|---|---|
| OpenAI | `NotImplementedException` | `NotImplementedException` | `NotSupportedException` |
| Google | `NotImplementedException` | `NotImplementedException` | `NotSupportedException` |
| LLaMA | `NotSupportedException` | `NotImplementedException` | `NotImplementedException` |
| Azure, Anthropic, DeepSeek, OpenRouter | `NotSupportedException` | `NotSupportedException` | `NotSupportedException` |

For an initialized OpenAI provider, this call demonstrates the stub:

```csharp
try
{
    using IEmbeddingGenerator<string, Embedding<float>> generator =
        provider.GetEmbeddingGenerator("text-embedding-3-small");
}
catch (NotImplementedException)
{
    Console.WriteLine("Embedding generation is deferred.");
}
```

Stubs perform no ID lookup, embedding requests, SDK generator construction, weight
loading, or execution-setting validation. Provider creation can still perform
discovery. When generation is implemented, cloud creation by ID will remain
independent of catalog completeness; LLaMA will require discovered metadata,
including the model file path.

## Local discovery and execution options

See [local embedding configuration](llama.md#embedding-models) for sidecar and
programmatic examples, classification rules, dimension resolution, and cache behavior.
Discovery is metadata-only and needs no native model loading. Use the existing
`Properties["path"]` to distinguish duplicate filename IDs. Local dimension
reduction defaults to false.

`LLamaModelOptions.Operations` and `EmbeddingDimensions` configure **discovery**.
`LLamaEmbeddingOptions` describes future **execution** settings:

```csharp
LLamaEmbeddingOptions execution = new()
{
    ContextSize = 512,
    GpuLayerCount = 0,
    BatchSize = 512,
    MicroBatchSize = 128,
    Pooling = LLamaEmbeddingPooling.Mean,
    Attention = LLamaEmbeddingAttention.NonCausal,
    Normalize = true
};
// provider.GetEmbeddingGenerator(discoveredModel, execution) currently throws
// NotImplementedException for LLaMA.
```

| Property | Default | Intended meaning when generation is implemented |
|---|---|---|
| `ContextSize` | `null` | Maximum input context in tokens |
| `GpuLayerCount` | `-1` | All layers on GPU; `0` for CPU or a positive layer count |
| `BatchSize` | `null` | Logical batch size |
| `MicroBatchSize` | `null` | Physical micro-batch size |
| `Pooling` | `Auto` | Inherit settings; explicit values: `Mean`, `Cls`, `Last` |
| `Attention` | `Auto` | Inherit settings; explicit values: `Causal`, `NonCausal` |
| `Normalize` | `true` | L2-normalize each output vector |

Null sizes inherit model/runtime settings; explicit sizes must be positive when
generation is implemented. The public options contain no LLamaSharp types. The
intended contract is one vector per input string; per-token and rank pooling are
outside it.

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
registries, and cold/warm GGUF discovery using metadata-only fixtures. The journal
check runs the same embedding consumer against its freshly packed AI package as
well as the journal and Markdown backup consumer.

Working generators, normalization, dimension enforcement, multimodal embedding
inputs, dual-operation built-in models, reranking execution, and retrieval storage
remain follow-up work.
