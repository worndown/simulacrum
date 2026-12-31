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

// Reads OPENAI_API_KEY.
using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.OpenAI);
IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
foreach (ModelInfo model in models.Where(model => model.Supports(ModelOperations.Embeddings) == true))
{
    Console.WriteLine($"{model.Id}: {model.Embedding?.DefaultDimensions} dimensions, " +
                      $"{model.ContextLength} input tokens, reduction={model.Embedding?.SupportsDimensionReduction}");
}
```

`GetModelsAsync()` returns one immutable snapshot of all discovered descriptors.
Use `model.Supports(ModelOperations.Embeddings) == true` for confirmed embedding support.
Use `model.Supports(ModelOperations.Chat) != false` for chat candidates, labeling unknown support. Anthropic, DeepSeek, and OpenRouter
discover no embedding descriptors. Azure supports arbitrary embedding deployment IDs
and can list Foundry deployments or use an explicitly configured catalog. Foundry
leaves typed embedding support unknown, so a confirmed-support filter excludes those
deployments; select a known embedding deployment ID or supply a descriptor yourself.
The first call discovers models;
subsequent calls reuse the cached snapshot, including empty results. Pass `refresh: true`
to repeat discovery. Previously returned snapshots remain unchanged, and failed
or cancelled discovery preserves the previous snapshot.

Catalog metadata can be unknown; discovery does not guarantee access or exhaust provider inventories. Use `Id` as the request identifier and `Name` for display. IDs retain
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
chat-only. Azure catalogs use `CloudProviderOptions.Models` when supplied, including
empty catalogs, otherwise optional `FoundryProjectEndpoint` discovery. See
[Azure configuration](packages.md#azure-configuration) for discovery-only, inference-only,
combined, and configured catalog examples. Discovery uses Azure CLI and a project
endpoint; embedding generation uses an API key and resource endpoint, appending
`openai/v1/embeddings`. API-key embeddings require no Azure CLI installation or login.
Use the exact deployment `Id`, rather than the underlying model `Name`. Foundry raw
capabilities are retained in `Properties["capabilities"]`; operation support, token
limits, reasoning and dimensions remain unknown.

OpenAI preserves all valid listed IDs with unknown operation support; it does not enrich
models from the registry. Google maps `embedContent` and `generateContent` independently.
A model advertising both appears once and can be passed to both factories on a host that
implements them. Missing dimensions and reduction support remain unknown. Token limits
come from the API; optional metadata is not filled from registry definitions.

See [provider discovery and refresh](packages.md#model-discovery) for the full lifecycle.

## Metadata and compatibility

The breaking API replaces operation-specific interfaces and concrete subtypes with one
immutable `ModelInfo`. Recompile custom providers with the shared descriptor signatures;
replace subtype filters and `MaxTokens` as described in [consumer migration](packages.md#migrating-model-consumers).
Operation flags are independently nullable. `model.Embedding?.DefaultDimensions` and
`model.Embedding?.SupportsDimensionReduction` are optional and do not imply support.
Local built-in models still require one operation; rerankers return scalar scores rather
than vectors. See [reranking](reranking.md).

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

ModelInfo model = new("text-embedding-3-small")
{
    Publisher = ModelPublishers.OpenAI,
    Name = "Text Embedding 3 Small",
    ContextLength = 8192,
    Capabilities = new() { Embeddings = true },
    Embedding = new() { DefaultDimensions = 1536, SupportsDimensionReduction = true }
};
Console.WriteLine(model.Supports(ModelOperations.Embeddings)); // True
EmbeddingGenerationOptions requested = new() { Dimensions = 512 };
```

`ModelInfo` requires a nonblank exact ID. Supplied token limits and dimensions must be
positive; omitted values stay null. Properties are copied into read-only collections.
Record equality includes metadata; `ModelInfoEqualityComparer.Instance` from
`Simulacrum.AI` compares publisher and exact ID. Preserve distinct catalog records when
IDs repeat. `ModelInfo.MaxOutputTokens` describes capacity and never supplies a request budget.

Custom providers implement unified discovery and their supported factories. Optional
embedding, reranking, and ID-only factory methods default to `NotSupportedException`.
The minimal provider fixture is recompiled against the fresh package to verify the contract.

## Factory behavior

All factory overloads return the Microsoft
`IEmbeddingGenerator<string, Embedding<float>>` type and accept embedding metadata:

| Provider | `GetEmbeddingGenerator(ModelInfo)` | Metadata + `LLamaEmbeddingOptions` |
|---|---|---|
| OpenAI, Google, Azure | Creates a generator | `NotSupportedException` |
| LLaMA | Creates a generator with default execution settings | Creates a generator with validated execution settings |
| Anthropic, DeepSeek, OpenRouter | `NotSupportedException` | `NotSupportedException` |

For an initialized OpenAI provider, create a generator from registered metadata:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Core;

using IEmbeddingGenerator<string, Embedding<float>> generator =
    provider.GetEmbeddingGenerator(ModelRegistry.OpenAI.TextEmbedding3Small);
GeneratedEmbeddings<Embedding<float>> vectors = await generator.GenerateAsync(["Hello"]);
```

Cloud generators also accept an exact ID without discovery or dimension metadata:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IEmbeddingGenerator<string, Embedding<float>> generator =
    provider.GetEmbeddingGenerator("new-embedding-id");
GeneratedEmbeddings<Embedding<float>> vectors = await generator.GenerateAsync(["Hello"]);
ModelInfo? metadata = generator.GetService(typeof(ModelInfo)) as ModelInfo;
Console.WriteLine(vectors[0].Vector.Length); // Actual service output width.
```

The same discovered record can be used for chat and embeddings without casts:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
ModelInfo[] candidates = models.Where(model => model.Supports(ModelOperations.Chat) == true &&
    model.Supports(ModelOperations.Embeddings) == true).ToArray();
int selectedIndex = 0; // Choose a position, preserving distinct entries with repeated IDs.
ModelInfo selected = candidates[selectedIndex];
using IChatClient client = provider.GetChatClient(selected);
using IEmbeddingGenerator<string, Embedding<float>> generator = provider.GetEmbeddingGenerator(selected);
GeneratedEmbeddings<Embedding<float>> vectors = await generator.GenerateAsync(["Hello"]);
```

Cloud generators accept model metadata independently of catalog completeness. They forward
only caller-selected dimensions and return the actual service output width. Metadata lookup
is optional for ID-only clients. LLaMA requires a complete descriptor with confirmed
embedding support, positive context capacity and dimensions, and the model file path.
It validates execution settings and loads local weights during generator construction.

## Local discovery and execution options

See [local embedding configuration](llama.md#embedding-models) for sidecar and
programmatic examples, classification rules, dimension resolution, and refresh behavior.
Discovery is metadata-only and needs no native model loading. Use the existing
`Properties["path"]` to distinguish duplicate filename IDs. Local models report
`SupportsDimensionReduction = true` when `DefaultDimensions > 64`.

For local generation, `EmbeddingGenerationOptions.Dimensions` accepts any integer
from 64 through `DefaultDimensions`, inclusive. Omitted dimensions use the default;
explicit default dimensions preserve the full-width output. Every explicit request
must satisfy the range, including for models with a default width below 64.
Requests for positive dimensions outside this range throw `ArgumentException`
naming `options` before inputs are enumerated, tokenized, or embedded. Microsoft's
options type rejects zero and negative dimensions when the property is assigned.

Reduced output contains the first requested number of components, L2-normalized
again; a zero-norm prefix remains zero. LLamaSharp still computes the full native
embedding, so reduction saves vector storage and downstream work without reducing
native inference work. This capability is available for all local sequence-embedding
models without a GGUF capability marker. Retrieval quality at reduced widths depends
on the model's training; Qwen3-VL-Embedding-2B and -8B support Matryoshka reduction.

`LLamaModelOptions.Operations` and `EmbeddingDimensions` configure **discovery**.
`LLamaEmbeddingOptions` configures local **execution** settings:

```csharp
LLamaEmbeddingOptions execution = new()
{
    ContextSize = 512,
    GpuLayerCount = 0,
    BatchSize = 512,
    MicroBatchSize = 512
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

Explicit sizes must be positive, context size must not exceed the advertised model
context length, and GPU layer count must be at least -1.
Resolved batch and micro-batch sizes must be equal: setting only one to 128 leaves
the other at its SDK default of 512 and is rejected. Unequal resolved batches
throw `NotSupportedException` before native initialization or
weight loading. The public options contain no LLamaSharp types.

Every local input must fit in both the configured context and one resolved batch:
`maximum input tokens = min(ContextSize, BatchSize)`, after resolving null defaults.
Token counts use the model tokenizer and include special tokens. This limit applies
regardless of the model's effective pooling and attention.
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

Pooling and attention use model/native defaults; their `ModelParams` settings remain
unset. Native initialization resolves effective pooling even when pooling metadata
is missing; the application supplies no fallback. A temporary live context verifies
that effective pooling is `Mean`, `CLS`, or `Last`. Per-token, rank, unspecified, and
unknown results throw `NotSupportedException`: supported model-default sequence
pooling is required. Each input must return exactly one
vector with `DefaultDimensions` components, or generation throws
`InvalidOperationException`, even when fewer dimensions are requested.
LLamaSharp unconditionally L2-normalizes each full vector; the generator only adds
a normalization pass when reducing its width. Requests on a
generator are serialized, including token counting and input-limit validation.

## Offline validation

The Verify workflow runs cloud/contract tests in `Simulacrum.Tests.slnx` and runs
the LLaMA project separately with `tests/LLama.Tests/offline.runsettings`. That
setting selects `TestCategory=Unit` and enables guards against model loading and
default HTTP requests. Native and local-fixture tests remain opt-in. Dependency
restore can access NuGet; test execution requires no cloud credentials or weights.

The [package consumer checks](packages.md#verifying-packages) verify Microsoft
embedding types, ID and descriptor factories, shared-record operation dispatch,
registries, and repeated discovery using metadata-only GGUF fixtures. They also
exercise missing-path and invalid execution-option handling before native initialization.

Multimodal embedding inputs, dual-operation built-in local models, and retrieval storage
remain follow-up work. Local reranking execution is available through `IReranker`;
its causal Qwen evaluation can span batches within context, while embedding inputs
retain the single-batch limit described above.
