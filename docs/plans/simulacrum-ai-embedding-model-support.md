# Simulacrum.AI embedding model support

## Selected milestone

Add embedding contracts, populated model catalogs, and generator factory stubs for **OpenAI**, **Google**, and **LLaMA**. Working embedding generation is deferred. The [implementation plan](simulacrum-ai-embedding-model-support-implementation.md) defines the detailed work, acceptance criteria, and validation gates.

Keep `IAIProvider` as the entry point. `SupportedModels` remains the chat catalog; `SupportedEmbeddingModels` is a separate embedding catalog. Use Microsoft's `IEmbeddingGenerator<string, Embedding<float>>` for future generation. Each built-in model belongs to one operation in this milestone; combined operations and reranking are reserved for future work.

## Provider API and stub behavior

Add these members to `IAIProvider`:

```csharp
IReadOnlyList<IEmbeddingModelInfo> SupportedEmbeddingModels { get; }

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(string modelId);

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(IEmbeddingModelInfo modelInfo);

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(
        IEmbeddingModelInfo modelInfo,
        LLamaEmbeddingOptions options);
```

Every new member on an existing interface has a default implementation: an empty embedding catalog or `NotSupportedException` for factories. Supporting providers explicitly implement their factory stubs with the following behavior:

| Provider | String overload | Metadata overload | LLaMA options overload |
|---|---|---|---|
| OpenAI | `NotImplementedException` | `NotImplementedException` | `NotSupportedException` |
| Google | `NotImplementedException` | `NotImplementedException` | `NotSupportedException` |
| LLaMA | `NotSupportedException` | `NotImplementedException` | `NotImplementedException` |
| Azure, Anthropic, DeepSeek, OpenRouter | `NotSupportedException` | `NotSupportedException` | `NotSupportedException` |

Stubs throw immediately without resolving IDs, constructing SDK generators, loading weights, or validating runtime settings. Cloud IDs retain their exact request identifier; Google discovery continues removing the leading `models/` prefix. Cloud creation by ID will remain independent of catalog completeness when generation is implemented. LLaMA requires discovered model metadata, including its existing file path, and uses the options overload for execution settings.

## Contracts and compatibility

Add the operation flags and specialized model interface:

```csharp
[Flags]
public enum ModelOperations
{
    None = 0,
    Chat = 1,
    Embeddings = 2,
    Reranking = 4
}

// Default member added to IModelInfo:
ModelOperations Operations => ModelOperations.Chat;

public interface IEmbeddingModelInfo : IModelInfo
{
    // Default implementation also applies through IModelInfo.
    ModelOperations IModelInfo.Operations => ModelOperations.Embeddings;

    int DefaultDimensions { get; }
    bool SupportsDimensionReduction { get; }
}
```

Expose `Operations = Chat` on concrete `ModelInfo` without changing its constructor or positive token-limit validation. Add a sealed `EmbeddingModelInfo` in the Core namespace:

```csharp
EmbeddingModelInfo(
    string publisher,
    string id,
    string name,
    int contextLength,
    int defaultDimensions,
    bool supportsDimensionReduction = false,
    IReadOnlyDictionary<string, object>? properties = null);
```

Embedding metadata requires nonblank publisher and ID and positive context length and default dimensions. It reports `Operations = Embeddings`, `MaxTokens = 0`, `Features = None`, reasoning `None`, text input, and vector output. Add `Modalities.Vector = 64`, preserving all existing enum values. Identity continues using the existing publisher-and-ID comparer; operation, dimensions, and display metadata do not affect equality or hashing. Copy supplied properties into a read-only dictionary.

`DefaultDimensions` describes the normal output size; Microsoft's existing `EmbeddingGenerationOptions.Dimensions` expresses a requested size. Catalog entries require known, valid metadata and do not represent exhaustive provider inventories.

Before adding contracts, preserve a compiled fixture that implements only the original required `IAIProvider` and `IModelInfo` members. Later compatibility checks must load that frozen binary with the updated abstractions and exercise the new default members without recompiling it. The [Phase 0 fixture](../../tests/Core.Tests/Fixtures/EmbeddingCompatibility/README.md) records its provenance and validation commands.

## Local execution options

Add a public sealed `LLamaEmbeddingOptions` record with these defaults, keeping LLamaSharp types out of public contracts:

| Property | Type | Default |
|---|---|---|
| `ContextSize` | `int?` | `null` |
| `GpuLayerCount` | `int` | `-1` |
| `BatchSize` | `int?` | `null` |
| `MicroBatchSize` | `int?` | `null` |
| `Pooling` | `LLamaEmbeddingPooling` | `Auto` |
| `Attention` | `LLamaEmbeddingAttention` | `Auto` |
| `Normalize` | `bool` | `true` |

Pooling values are `Auto`, `Mean`, `Cls`, and `Last`; attention values are `Auto`, `Causal`, and `NonCausal`. Null sizes inherit model/runtime settings; explicit sizes must be positive. GPU layers follow the existing `-1`/`0`/positive convention. Normalization means L2 normalization when generation is implemented. The intended generation contract is one vector per input string; per-token pooling and rank pooling are outside it.

## Discovery and caches

Publish chat and embedding catalogs through one immutable internal snapshot and the existing refresh gate. Refresh failure or cancellation preserves both previously published catalogs and the previous cache. Previously returned collections remain unchanged, and LLaMA chat capability updates preserve embedding entries. Providers outside this milestone keep empty embedding catalogs.

Cloud registries gain separate `AllEmbeddingModels` collections; existing `AllModels` collections remain chat-only, including Azure's usage. Seed these definitions:

| Publisher | Model ID | Default dimensions | Input token limit | Dimension reduction |
|---|---|---:|---:|---|
| OpenAI | `text-embedding-3-small` | 1536 | 8192 | Yes |
| OpenAI | `text-embedding-3-large` | 3072 | 8192 | Yes |
| OpenAI | `text-embedding-ada-002` | 1536 | 8192 | No |
| Google | `gemini-embedding-001` | 3072 | 2048 | Yes |

OpenAI matches enumerated IDs against both registries using exact ordinal matches, includes only returned models, and preserves response order and malformed-response behavior. Google classifies `embedContent` before other actions, uses supplied API input limits or registry fallback limits, and obtains dimensions and reduction support from exact registry matches. Skip entries with unknown or invalid required embedding metadata and trace the reason. Other Google models retain chat conversion and preview filtering. The initial Google embedding registry is text-only.

Cloud caches retain envelope version 1 and raw responses; updated decoders reconstruct both catalogs from existing responses without another network request.

LLaMA discovery remains metadata-only. Retain `<arch>.embedding_length`, `<arch>.embedding_length_out`, `<arch>.pooling_type`, and `<arch>.attention.causal`. Add nullable `Operations` and `EmbeddingDimensions` overrides to `LLamaModelOptions` and the schema-version-1 sidecar. Sidecars use string operation names; programmatic non-null values override sidecar fields individually. Accept only `None`, `Chat`, or `Embeddings`, and require readable, non-projector GGUF files and positive dimension overrides. Configuration errors identify the affected path.

Apply these local classification rules before chat-specific tool/profile/projector configuration:

1. Exclude projectors and rank-pooling models from both catalogs. Explicit chat or embedding overrides for rank pooling fail.
2. Automatically classify `bert`, `nomic-bert`, and `jina-bert-v2` as embeddings only with positive context length, known positive dimensions, and mean, CLS, or last sequence pooling. Recognized encoders with insufficient metadata stay out of the chat catalog.
3. Allow explicit `Embeddings` for ambiguous models, including decoder-based embedding models, with positive context length and dimensions. Hidden width alone never establishes embedding classification.
4. Preserve the positive-context chat fallback for remaining files; native chat creation still verifies decoder compatibility. `None` excludes a model.

Resolve dimensions from an explicit override, then declared output width, then hidden width. An invalid declared output width must not silently fall back to hidden width. Embedding descriptors reuse existing publisher, name, quantization, architecture, and file-path conventions, preserve resolved options and retained metadata in read-only properties, and default dimension reduction to false. Duplicate filename IDs retain file-path metadata. Automatic projector pairing counts only eligible chat models.

The LLaMA metadata snapshot now uses version 3, retaining embedding metadata and resolved operation configuration. Version-2 snapshots trigger rediscovery. Cold and warm restoration share classification rules; warm version-3 loading avoids reading GGUF and sidecar contents. New overrides participate in cache scope identity, and existing model, sidecar, and projector manifest validation is preserved. Snapshots hold discovery metadata rather than runtime-verified capabilities. All phases are implemented and validated; the [implementation plan](simulacrum-ai-embedding-model-support-implementation.md) records the completed acceptance checks and reproducible validation commands.

## Delivery phases and deferred work

0. Record these decisions, preserve the compiled compatibility fixture, and confirm the existing **89 core/provider** and **68 LLaMA discovery/cache** test baseline.
1. Add contracts, model types, and local options; validate source and binary compatibility.
2. Publish both catalogs and add provider stubs with the exception matrix above.
3. Add cloud embedding discovery and compatible raw-response cache decoding.
4. Add LLaMA metadata classification and explicit configuration.
5. Upgrade local cache restoration and scope identity.
6. Add usage documentation and offline CI coverage, build a local prerelease package, and validate a fresh consumer without publishing.

Phase 6 delivers the packaged [embeddings guide](../embeddings.md), README/package/LLaMA/changelog updates, and explicit offline LLaMA restore/build/test steps in Verify CI. The [embedding package check](../../scripts/Test-EmbeddingPackageConsumer.ps1) compiles the original-member legacy fixture source and every new public embedding type, including Microsoft's interface, against a freshly packed prerelease; it verifies metadata-only cold/warm discovery and stub exceptions. The existing journal check runs the same embedding consumer against its local AI package. Final validation passed with **4,587 offline solution tests**, **913 offline LLaMA tests**, zero-warning Release builds, and both package-consumer workflows. No package was published.

Working generators, runtime normalization, dimension-request enforcement, multimodal embedding inputs, dual-operation built-in models, reranking execution, and retrieval storage remain follow-up work. Future generators must uphold one vector per input string and Microsoft's concurrency contract. Phase 0 establishes the decisions and compatibility baseline; subsequent phases deliver the public API and catalogs.
