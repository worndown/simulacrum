# Simulacrum.AI embedding model support: implementation plan

## Finalized high-level plan

This milestone adds embedding contracts, populated model catalogs, and generator factory stubs for OpenAI, Google, and LLaMA. Working embedding generation is deferred.

The agreed design is:

- Keep `IAIProvider` as the entry point and `SupportedModels` as the chat catalog.
- Add a separate embedding catalog and use Microsoft's `IEmbeddingGenerator<string, Embedding<float>>`.
- Preserve existing implementations through default members on existing interfaces and an unchanged `ModelInfo` constructor.
- Discover local embedding models from reliable GGUF metadata, with explicit configuration for ambiguous files.
- Assign each built-in model to one operation in this milestone. Reserve combined operations and reranking for future work.
- Accept cloud model IDs through the string factory overload. Require discovered model metadata for LLaMA.
- Preserve existing LLaMA chat discovery after excluding identified encoders, embedding models, rerankers, and projectors.

**Document delivery:** Maintain the [finalized high-level plan](simulacrum-ai-embedding-model-support.md) and this expanded [implementation plan](simulacrum-ai-embedding-model-support-implementation.md).

## Public contracts and metadata

### Provider API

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

The catalog defaults to an empty collection. Each factory member defaults to throwing `NotSupportedException`.

Built-in providers use this behavior:

| Provider | String overload | Metadata overload | LLaMA options overload |
|---|---|---|---|
| OpenAI | `NotImplementedException` | `NotImplementedException` | `NotSupportedException` |
| Google | `NotImplementedException` | `NotImplementedException` | `NotSupportedException` |
| LLaMA | `NotSupportedException` | `NotImplementedException` | `NotImplementedException` |
| Azure, Anthropic, DeepSeek, OpenRouter | `NotSupportedException` | `NotSupportedException` | `NotSupportedException` |

Supporting providers explicitly implement their stubs. Stubs throw immediately without resolving IDs, constructing SDK generators, loading weights, or validating runtime settings.

Cloud IDs retain their exact request identifier. Google discovery continues removing the leading `models/` prefix. Factory creation by cloud ID will remain independent of catalog completeness when generation is implemented.

### Model information

Add:

```csharp
[Flags]
public enum ModelOperations
{
    None = 0,
    Chat = 1,
    Embeddings = 2,
    Reranking = 4
}
```

Add `Operations => ModelOperations.Chat` to `IModelInfo`. Expose the same property on concrete `ModelInfo` without changing its constructor or validation.

Add `IEmbeddingModelInfo : IModelInfo` with:

```csharp
int DefaultDimensions { get; }
bool SupportsDimensionReduction { get; }
```

Its default implementation of the inherited `IModelInfo.Operations` returns `Embeddings`, including when accessed through `IModelInfo`.

Add a sealed `EmbeddingModelInfo` implementation in the Core namespace with this constructor:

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

Its invariants are:

- Positive `ContextLength` and `DefaultDimensions`; nonblank publisher and ID.
- `Operations = Embeddings`, `MaxTokens = 0`, `Features = None`, and reasoning is `None`.
- Text input and vector output. Add `Modalities.Vector = 64`, preserving all existing enum values.
- Identity uses the existing publisher-and-ID comparer. Operations, dimensions, and display metadata do not affect equality or hashing.
- Supplied properties are copied into a read-only dictionary.
- Requested dimensions use Microsoft's existing `EmbeddingGenerationOptions.Dimensions`.

### Local execution options

Add a public sealed `LLamaEmbeddingOptions` record containing:

| Property | Type | Default |
|---|---|---|
| `ContextSize` | `int?` | `null` |
| `GpuLayerCount` | `int` | `-1` |
| `BatchSize` | `int?` | `null` |
| `MicroBatchSize` | `int?` | `null` |
| `Pooling` | `LLamaEmbeddingPooling` | `Auto` |
| `Attention` | `LLamaEmbeddingAttention` | `Auto` |
| `Normalize` | `bool` | `true` |

Define pooling values `Auto`, `Mean`, `Cls`, and `Last`; attention values `Auto`, `Causal`, and `NonCausal`. Keep LLamaSharp types out of these public contracts.

Document that null sizes inherit model/runtime settings, explicit sizes must be positive, and GPU layers use the existing `-1`/`0`/positive convention. Normalization means L2 normalization when generation is implemented.

The intended generation contract is one vector per input string. Per-token pooling and rank pooling are outside that contract.

## Implementation phases and gates

### Phase 0 — Record decisions and compatibility baseline

**Work**

- Finalize the high-level document and save the implementation document at the paths above.
- Record the selected scope, provider exception matrix, discovery rules, and deferred generation work.
- Before changing contracts, build a small compatibility fixture against the existing abstractions. It must implement the original `IAIProvider` and `IModelInfo` members without embedding additions.

**Acceptance criteria**

- Both documents agree on the milestone and public behavior.
- A pre-change fixture is available for checking previously compiled implementations against the updated assembly.

**Validation**

- Review the documents for contradictory claims about working generation.
- Preserve the existing targeted test baseline: **89 core/provider tests and 68 LLaMA discovery/cache tests passed** during this review.

**Phase 0 artifacts and recorded baseline**

- The finalized high-level plan records the same catalog-and-stub milestone, provider exception matrix, discovery/cache rules, compatibility decisions, and deferred generation work as this implementation plan. Phase 0 does not add embedding contracts or working generation.
- The [fixture source project](../../tests/EmbeddingCompatibilityFixture/EmbeddingCompatibilityFixture.csproj) was built against the unchanged abstractions at commit `07ffff80aa2be463c278c479d7720ddea69ae392`. Its original-member implementations are preserved as a frozen DLL in [the compatibility fixture directory](../../tests/Core.Tests/Fixtures/EmbeddingCompatibility/README.md).
- The [baseline manifest](../../tests/Core.Tests/Fixtures/EmbeddingCompatibility/baseline.json) records artifact and source hashes, assembly identities, SDK, and dependency version. Normal test builds copy the frozen implementation DLL and resolve its dependencies to the current abstractions; they do not rebuild the fixture or load an old abstractions copy.
- The [fixture tests](../../tests/Core.Tests/EmbeddingCompatibilityFixtureTests.cs) verify the frozen artifact and legacy dispatch, including existing default interface members. Phase 1 will extend them to exercise the new default members on the same previously compiled types.
- The documented targeted commands passed with **89 core/provider tests and 68 LLaMA discovery/cache tests**, with no failures or skips. The two fixture tests are additional to this preserved baseline. See the fixture README for the exact filters and source/binary compatibility workflow.

### Phase 1 — Add contracts and model types

**Work**

- Add the operation enum, embedding interface, vector modality, embedding model implementation, and typed local options.
- Add default implementations only to new members on existing interfaces.
- Keep the existing `ModelInfo` constructor signature and positive token-limit validation.

**Acceptance criteria**

- Legacy source implementations compile without adding embedding members.
- Legacy models report `Chat`; embedding implementations report `Embeddings` through both specialized and base interfaces.
- Embedding metadata rejects invalid dimensions and context lengths.
- Existing equality and enum behavior remain compatible.

**Validation**

- Test default interface dispatch using minimal third-party implementations.
- Test metadata invariants and equality across concrete and external implementations.
- Load the pre-change compatibility fixture with the updated abstractions and exercise the new default members.

**Phase 1 completion and validation**

- Added the embedding contracts, operation flags, vector modality, immutable embedding metadata, and typed local execution options. The existing `ModelInfo` constructor and positive token-limit validation remain unchanged.
- Minimal source implementations verify legacy chat defaults and specialized embedding defaults through both interfaces. The unchanged fixture source builds against the new abstractions, and the frozen Phase 0 DLL dispatches all new default members without recompilation.
- Metadata tests cover invalid publisher/ID values, nonpositive input limits and dimensions, property copying/read-only access, exact request IDs, and identity across chat, embedding, and external implementations. Enum tests preserve existing numeric values.
- Validation passed with no failures or skips: **130 targeted core/provider/embedding/compatibility tests**, **4,536 offline solution tests**, and **809 offline LLaMA tests**. The legacy source compatibility build and fresh journal package-consumer verification also passed. Release builds completed with zero warnings and errors after resolving test analyzer warnings.
- Reproduce the targeted Phase 1 gate with the following command after the restore/build steps below; the full offline solution, LLaMA, and package-consumer commands are listed under final validation.

```powershell
dotnet restore Simulacrum.Tests.slnx
dotnet build Simulacrum.Tests.slnx -c Release --no-restore
dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~EmbeddingContractTests|FullyQualifiedName~EmbeddingModelInfoTests|FullyQualifiedName~EmbeddingCompatibilityFixtureTests|FullyQualifiedName~ModelInfoTests|FullyQualifiedName~ModelCatalogCacheTests|FullyQualifiedName~Providers.OpenAI|FullyQualifiedName~Providers.Google"
dotnet build tests/EmbeddingCompatibilityFixture/EmbeddingCompatibilityFixture.csproj -c Release
```

Catalog publication, provider-specific factory stubs, discovery, and working generation remain outside Phase 1. The new default factory members immediately throw `NotSupportedException`.

### Phase 2 — Add catalog publication and provider stubs

**Work**

- Let the internal catalog/cache decoding path carry chat and embedding descriptors together.
- Partition descriptors into the two public catalogs by operation.
- Publish both collections through one immutable internal snapshot, using the existing refresh gate.
- Preserve the public/protected `SupportedModels` accessors. Updating chat entries after LLaMA client verification must preserve the embedding collection.
- Add factory stubs according to the exception matrix.

**Acceptance criteria**

- Provider initialization and refresh populate both catalogs through the same lifecycle.
- Previously returned collections remain unchanged after refresh.
- Cancellation or failed enumeration leaves both published catalogs and the previous cache intact.
- Providers outside this milestone retain empty embedding catalogs.
- Stub calls make no embedding requests and initialize no native resources.

**Validation**

- Test catalog partitioning, replacement, empty results, cancellation, and enumeration failure.
- Test every provider/overload combination in the exception matrix.
- Verify that LLaMA chat capability updates preserve embedding entries.

**Phase 2 completion and validation**

- The shared discovery/cache path carries chat and embedding descriptors together. Initialization from enumeration or an existing cache partitions descriptors by operation and publishes both read-only collections through one immutable internal snapshot.
- Refreshes fully enumerate and copy the new collections before committing the cache and snapshot. Tests cover replacement, empty and single-operation results, retained prior collections, mutable discovery inputs, enumeration failure, cancellation before publication and during partitioning, and cancellation while waiting for the refresh gate.
- The public getter and protected setter for `SupportedModels` remain available. Chat capability updates use the same refresh gate and preserve the embedding collection; an offline LLaMA client test verifies this through both the concrete provider and `IAIProvider`, while retaining discovery-only cache contents.
- OpenAI, Google, and LLaMA explicitly implement the factory exception matrix. All seven providers are tested with uncatalogued identifiers, unrelated metadata, null arguments, and invalid local settings. Stub calls make no requests and invoke no native client factory. Azure, Anthropic, DeepSeek, and OpenRouter retain empty embedding catalogs through initialization and refresh.
- Validation passed with no failures or skips: **292 targeted core/provider/embedding/compatibility tests**, **4,559 offline solution tests**, and **811 offline LLaMA tests**. Both Release builds and the unchanged legacy source compatibility build completed with zero warnings and errors. The frozen compatibility DLL tests and fresh journal package-consumer verification passed; no package was published.
- Reproduce the targeted Phase 2 gate after the solution restore/build steps above. The complete offline solution, LLaMA, and package-consumer commands remain under final validation.

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~EmbeddingCatalogTests|FullyQualifiedName~EmbeddingProviderStubTests|FullyQualifiedName~EmbeddingContractTests|FullyQualifiedName~EmbeddingModelInfoTests|FullyQualifiedName~EmbeddingCompatibilityFixtureTests|FullyQualifiedName~ModelInfoTests|FullyQualifiedName~ModelCatalogCacheTests|FullyQualifiedName~Providers"
```

Cloud and local embedding discovery remain in Phases 3–5. Phase 2 supplies catalog publication infrastructure and generator stubs; it does not yet populate built-in embedding catalogs from cloud responses or GGUF metadata, or implement embedding generation.

### Phase 3 — Add cloud embedding discovery

**Work**

Add separate `AllEmbeddingModels` registry collections. Keep existing `AllModels` collections chat-only, including their use by Azure.

Seed these definitions:

| Publisher | Model ID | Default dimensions | Input token limit | Dimension reduction |
|---|---|---:|---:|---|
| OpenAI | `text-embedding-3-small` | 1536 | 8192 | Yes |
| OpenAI | `text-embedding-3-large` | 3072 | 8192 | Yes |
| OpenAI | `text-embedding-ada-002` | 1536 | 8192 | No |
| Google | `gemini-embedding-001` | 3072 | 2048 | Yes |

For OpenAI, resolve enumerated IDs against both registries using exact ordinal matches. Include only models returned by the provider; preserve response order and existing malformed-response behavior.

For Google, route models advertising `embedContent` through embedding conversion. Use API input limits when supplied and registry limits otherwise. Dimensions and reduction support come from an exact registry match. Embedding classification takes precedence when multiple actions are advertised.

Skip embedding entries with unknown or invalid required metadata and trace the reason. Other Google models retain the existing chat conversion and preview filtering.

Keep cloud cache envelope version 1 and its raw-response payloads. Updated decoders reconstruct both catalogs from existing cached responses.

**Acceptance criteria**

- Embedding models appear only in `SupportedEmbeddingModels`.
- Display names never replace request IDs.
- Unknown dimensions never become invented catalog values.
- Cold enumeration and warm cache loading produce equivalent metadata.
- Existing cloud caches can expose newly registered embedding models without another network request.

**Validation**

- Use scripted responses containing mixed chat, embedding, unknown, and invalid models.
- Cover Google prefix normalization, action detection, token-limit fallback, missing dimensions, and pagination.
- Extend existing credential-isolation, cancellation, refresh-failure, and warm-cache tests.

**Phase 3 completion and validation**

- Added separate OpenAI and Google `AllEmbeddingModels` registries with the four seed definitions above. Existing `AllModels` collections remain chat-only, including Azure's registry-backed catalog.
- OpenAI resolves returned IDs against both registries with exact ordinal matching and preserves their response order within each catalog. Unknown IDs are omitted; malformed responses retain the existing failure behavior and preserve both previous catalogs and the cache.
- Google normalizes the leading `models/` prefix and classifies `embedContent` before chat actions. Embedding dimensions and reduction support require an exact registry match; supplied input limits take precedence over registry defaults. Unknown dimensions, invalid input limits, and missing IDs are traced and skipped. Existing chat conversion and preview filtering remain in place.
- Scripted tests cover mixed and embedding-only results, exact ID/action matching, display names, input-limit fallback, invalid metadata, pagination, catalog replacement, retained snapshots, credential isolation, cancellation, and refresh failures. Cold and warm paths produce equivalent metadata. Seeded version-1 cloud caches expose the registered embeddings without a network request or cache rewrite; cache envelopes and raw-response payload formats remain unchanged.
- Validation passed with no failures or skips: **320 targeted core/provider/embedding/compatibility tests**, **4,587 offline solution tests**, and **811 offline LLaMA tests**. Both Release builds and the unchanged legacy source compatibility build completed with zero warnings and errors. The frozen compatibility DLL tests and fresh journal package-consumer verification passed; no package was published.
- Reproduce the targeted Phase 3 gate after the solution restore/build steps above. Full offline solution, LLaMA, and package-consumer commands remain under final validation.

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~CloudEmbeddingRegistryTests|FullyQualifiedName~EmbeddingCatalogTests|FullyQualifiedName~EmbeddingProviderStubTests|FullyQualifiedName~EmbeddingContractTests|FullyQualifiedName~EmbeddingModelInfoTests|FullyQualifiedName~EmbeddingCompatibilityFixtureTests|FullyQualifiedName~ModelInfoTests|FullyQualifiedName~ModelCatalogCacheTests|FullyQualifiedName~Providers"
```

LLaMA embedding discovery and cache upgrades remain in Phases 4–5. Embedding generator factories remain immediate exception stubs; working generation is deferred.

### Phase 4 — Add LLaMA classification and configuration

**Work**

Retain these additional GGUF keys through managed metadata reading:

- `<arch>.embedding_length`
- `<arch>.embedding_length_out`
- `<arch>.pooling_type`
- `<arch>.attention.causal`

Add nullable `Operations` and `EmbeddingDimensions` fields to `LLamaModelOptions` and the existing schema-version-1 sidecar. Sidecar operations use string enum names. Programmatic non-null fields override sidecar fields individually.

Accept `None`, `Chat`, or `Embeddings`. Reject reranking, combined flags, undefined values, and nonpositive dimension overrides. Overrides must identify readable, non-projector GGUF files.

Use these classification rules:

1. Exclude projectors from both catalogs.
2. Exclude rank-pooling models from both catalogs. Explicit chat or embedding overrides for them fail with a configuration error.
3. Automatically identify `bert`, `nomic-bert`, and `jina-bert-v2` as embedding models when they have positive context length, known positive dimensions, and sequence pooling: mean, CLS, or last.
4. Keep recognized encoder models without sufficient embedding metadata out of the chat catalog.
5. Allow explicit `Embeddings` configuration for ambiguous models, including decoder-based embedding models. Require positive context length and dimensions.
6. Preserve the existing positive-context chat fallback for remaining files. Native chat creation continues verifying decoder compatibility.
7. `None` excludes the model.

Resolve dimensions from the explicit override first, then `embedding_length_out` when present, then `embedding_length`. An invalid declared output width must not silently fall back to hidden width.

Classify operations before chat-specific tool/profile/projector configuration. Automatic projector pairing counts only eligible chat models.

Embedding descriptors reuse existing publisher, name, quantization, architecture, and file-path conventions. Preserve resolved options and retained embedding metadata in read-only properties. Local dimension reduction defaults to false.

**Acceptance criteria**

- Discovery remains metadata-only and works with fixtures containing no tensors or vocabulary.
- Hidden width alone never classifies a model as an embedding model.
- Embedding-only directories produce an empty chat catalog and a populated embedding catalog.
- Duplicate filename IDs remain distinguishable by their existing file-path metadata.
- Invalid explicit configuration fails with the affected path identified.
- Adding an embedding model beside a chat model does not disrupt valid projector pairing.

**Validation**

- Extend GGUF fixtures for pooled encoders, output widths, causal attention, rank pooling, and decoder embedding overrides.
- Test sidecar/programmatic precedence, exclusion, invalid flags, missing dimensions, and overflowed metadata.
- Retain existing reader bounds, malformed-file, projector, and chat discovery tests.

**Phase 4 completion and validation**

- Managed GGUF reading retains architecture-specific hidden/output embedding widths, pooling, and causal-attention metadata without reading tensors or vocabulary. Declared invalid output widths, including overflowed values and arrays, do not fall back to hidden width.
- Added nullable operation and dimension overrides to `LLamaModelOptions` and the schema-version-1 sidecar. Sidecar operations require string enum names, and non-null programmatic fields override sidecar fields independently. Unsupported operations, nonpositive dimensions, unreadable/projector targets, and missing required embedding metadata fail with the affected model or sidecar path identified, including missing targets in empty directories.
- Discovery classifies operations before resolving chat settings. Pooled `bert`, `nomic-bert`, and `jina-bert-v2` models populate only the embedding catalog; incomplete encoders and rank-pooling models are excluded. Explicit embedding configuration supports ambiguous and decoder models with positive context and dimensions. `None` excludes a readable model, and the remaining positive-context chat fallback and native decoder verification are preserved.
- Automatic projector pairing counts only eligible chat models. Embedding descriptors preserve the existing publisher, filename ID, name, quantization, architecture, and canonical file-path conventions, plus resolved options and retained embedding metadata in read-only properties. Duplicate IDs remain distinguishable by file path; local dimension reduction defaults to false.
- The existing cache decoder now constructs either published model kind and rejects entries lacking resolved operation classification, so provider recreation cannot restore an encoder as chat. At Phase 4 completion, the metadata snapshot version remained 2; Phase 5 below delivers the formal version-3 migration and expanded cache validation gate. Generator factories remain immediate exception stubs.
- Added **71 offline embedding discovery tests** covering classification, overrides, sidecars, malformed and overflowed metadata, projector pairing, immutable snapshots, successful operation changes, and failed refresh preservation. Existing managed-reader, malformed-file, projector, chat-discovery, and cache tests remain passing.
- Validation passed with no failures or skips: **140 targeted LLaMA discovery/reader/cache tests**, **4,587 offline solution tests**, and **882 offline LLaMA tests**. Both Release builds and the unchanged legacy source compatibility build completed with zero warnings and errors; the frozen compatibility DLL tests passed as part of the solution run. Fresh journal package-consumer verification passed, and an additional temporary consumer of that local prerelease package verified the new public override fields, metadata-only discovery through `AIProviderFactory`, vector metadata, and the deferred factory stub. No package was published.
- Reproduce the targeted Phase 4 gate after the LLaMA restore/build steps under final validation:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~EmbeddingDiscoveryTests|FullyQualifiedName~GgufMetadataReaderTests|FullyQualifiedName~DiscoveryTests|FullyQualifiedName~ModelCacheTests"
```

### Phase 5 — Upgrade local cache restoration

**Work**

- Increment the LLaMA metadata snapshot version from 2 to 3.
- Store the retained embedding metadata and resolved operation configuration.
- Restore both model kinds through the same classification and construction rules used by cold discovery.
- Include new override fields in cache scope identity.
- Preserve existing model, sidecar, and projector file-manifest validation.

**Acceptance criteria**

- Version-2 snapshots trigger rediscovery because they lack the required metadata.
- Version-3 warm loading restores both catalogs without reading GGUF contents.
- Changing model metadata, sidecars, or overrides invalidates the appropriate snapshot.
- Catalog snapshots contain discovery information rather than runtime-verified capabilities.

**Validation**

- Test old-version invalidation and cold/warm equivalence.
- Test operation changes moving a file between catalogs, dimension changes, case-only renames, additions/removals, and independent override scopes.
- Verify failed rediscovery preserves the previous cache.

**Phase 5 completion and validation**

- The LLaMA metadata snapshot now uses version 3; the outer cache envelope remains version 1. All version-2 snapshots trigger rediscovery, including snapshots with unchanged file stamps or the interim Phase 4 metadata. Successful rediscovery replaces them with version-3 snapshots; failed rediscovery preserves the previous cache.
- Version-3 snapshots retain GGUF embedding metadata and resolved operation/dimension configuration through the existing metadata and options serialization. Warm restoration uses the same `LlamaModel.Classify` validation and `LlamaModel.Discover` construction rules as cold discovery. Tests deny content access to every model, sidecar, and external projector while restoring equivalent chat and embedding catalogs, retained metadata, resolved settings, and read-only properties without rewriting the cache.
- The existing full-options scope serialization includes `Operations` and `EmbeddingDimensions`. Tests independently vary each field, restore each scope while the GGUF is locked, and verify equivalent relative/canonical paths reuse the same cache. Invalid new overrides cannot reuse a valid snapshot.
- Added **31 offline embedding cache tests** covering version-2 migration, cold/warm equivalence for pooled encoders and explicitly configured decoder embeddings, output/hidden dimension changes, context/pooling/attention changes, excluded encoders becoming eligible, sidecar additions/changes/removals, operation changes between both catalogs and exclusion, duplicate filename additions/removals, case-only renames with unchanged file stamps, independent override scopes, and failed rediscovery. Existing model, sidecar, and external-projector manifest validation remains intact.
- Strengthened mixed-catalog tests verify that failed external-projector rediscovery preserves the previous cache and that runtime-verified chat capabilities never enter the discovery snapshot. Warm loading after a runtime update restores unverified discovery capabilities and the original context length while preserving embedding metadata.
- Validation passed with no failures or skips: **171 targeted LLaMA discovery/reader/cache tests**, **4,587 offline solution tests**, and **913 offline LLaMA tests**. Both Release builds and the unchanged legacy source compatibility build completed with zero warnings and errors. Frozen compatibility DLL tests passed in the solution run, and fresh journal package-consumer verification passed. No package was published.
- Reproduce the targeted Phase 5 gate after the LLaMA restore/build steps under final validation:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~EmbeddingModelCacheTests|FullyQualifiedName~EmbeddingDiscoveryTests|FullyQualifiedName~GgufMetadataReaderTests|FullyQualifiedName~DiscoveryTests|FullyQualifiedName~ModelCacheTests"
```

Phase 5 leaves usage documentation and offline CI changes to Phase 6 below. Embedding generator factories remain immediate exception stubs; working generation is deferred.

### Phase 6 — Document and validate the package

**Work**

- Add an embeddings guide and include it in the unified package.
- Update the README, LLaMA guide, and changelog with catalog usage and configuration examples.
- State clearly that generator factories are stubs in this milestone.
- Add explicit offline LLaMA restore/build/test steps to the Verify workflow. Keep native and local-fixture tests outside the default offline run.
- Build and consume a local prerelease package without publishing it.

**Acceptance criteria**

- Documentation describes the delivered behavior and exception matrix accurately.
- A fresh package consumer can reference every new public type and Microsoft embedding interface.
- The package continues bundling the required assemblies and dependencies.
- CI exercises the new cloud, contract, and LLaMA discovery/cache tests without credentials or model weights.

**Validation**

- Run the existing offline solution checks and package-consumer verification.
- Run the LLaMA project with its offline run settings.
- Compile a temporary package consumer that implements legacy interfaces, constructs embedding metadata/options, and exercises default unsupported behavior.

**Phase 6 completion and validation**

- Added the [embeddings guide](../embeddings.md) with catalog usage, cloud seed definitions and conversion rules, metadata/compatibility behavior, the exact provider exception matrix, and future local execution-option defaults. The README, package guide, LLaMA guide, and unreleased changelog describe the delivered catalogs and explicitly state that generator factories are immediate exception stubs. Local examples cover sidecar and programmatic operation/dimension overrides, precedence, classification, and version-3 cache restoration. Corrected the LLaMA publisher description to match organization-based discovery.
- Both packages include the new guide, preserving relative documentation links from their bundled LLaMA guide. The unified package validator requires `docs/embeddings.md` and continues verifying all six bundled assemblies, their matching release versions, symbols, declared dependencies, and restored native dependency assets without repacking native content.
- The Verify workflow now restores, builds, and tests `LLama.Tests.csproj` explicitly with its offline run settings, alongside the existing offline solution tests. The settings select `TestCategory=Unit` and enable native/model/network guards; native and local-fixture tests remain opt-in. Dependency restore can use NuGet, but test execution needs no cloud credentials or model weights.
- Added [fresh embedding package-consumer verification](../../scripts/Test-EmbeddingPackageConsumer.ps1). It packs a unique local prerelease or consumes an explicitly supplied local package, copies a standalone consumer and the unchanged original-member fixture source into a new artifact directory, and restores only NuGet references. The consumer compiles every new public embedding type and Microsoft's embedding interface/options through a single `Simulacrum.AI` reference; checks legacy defaults, metadata, registries, and factory exceptions; and exercises metadata-only cold/warm discovery through `AIProviderFactory`. Exclusive locks on all GGUF/sidecar inputs verify warm restoration without content reads. The existing journal package check runs this consumer against the same freshly packed AI package.
- Validation passed with no failures or skips: **4,587 offline solution tests** and **913 offline LLaMA tests**. Both Release builds completed with zero warnings and errors. The standalone embedding prerelease pack/consumer and the complete journal/Markdown/embedding package-consumer workflow passed, including assembly/symbol/documentation/dependency and native-asset validation. Frozen binary compatibility tests passed in the solution run; the fresh consumer compiled the legacy source against the packaged abstractions. No package was published.
- Reproduce Phase 6 with the final validation commands below. To run the embedding package check independently:

```powershell
./scripts/Test-EmbeddingPackageConsumer.ps1
```

Phases 0–6 and their acceptance gates are complete. Working embedding generation and the other deferred items below remain follow-up work.

## Final validation and boundaries

Run from the repository root:

```powershell
dotnet restore Simulacrum.Tests.slnx
dotnet build Simulacrum.Tests.slnx -c Release --no-restore
dotnet test Simulacrum.Tests.slnx -c Release --no-build --no-restore

dotnet restore tests/LLama.Tests/LLama.Tests.csproj
dotnet build tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --settings tests/LLama.Tests/offline.runsettings

./scripts/Test-JournalPackageConsumer.ps1
```

The milestone is complete when all phase acceptance criteria pass, both planning documents are saved, offline CI covers the new behavior, and a fresh package consumer validates the API.

Catalogs contain models with known, valid metadata; they are not exhaustive provider inventories. The initial Google registry targets the text-only `gemini-embedding-001` model.

Working generators, runtime normalization, dimension-request enforcement, multimodal embedding inputs, dual-operation built-in models, reranking execution, and retrieval storage remain follow-up work. Future generators must uphold one vector per input string and the Microsoft interface's concurrency contract.

Cloud seed metadata was checked against the [OpenAI embeddings guide](https://platform.openai.com/docs/guides/embeddings) and [Google's model documentation](https://ai.google.dev/gemini-api/docs/models/gemini-embedding-001). The installed LLamaSharp 0.30.0 documentation confirms its Microsoft embedding interface implementation and distinguishes sequence, per-token, and rank pooling.
