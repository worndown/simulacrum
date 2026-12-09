# Local reranker implementation plan

Status: proposed implementation; no production code changes are included.

Prepared against Simulacrum commit `9229e18` and LLamaSharp commit `d03b6cbc` on
2026-12-08. Simulacrum currently references `Microsoft.Extensions.AI.Abstractions`
11.0.1 and LLamaSharp 0.30.0; the inspected LLamaSharp checkout also declares
version 0.30.0. The plan now targets a custom reranker built on LLamaSharp's
weights, context, batch, tokenizer, and output APIs, following the user's revised
direction. It does not use the SDK's `LLamaReranker` helper.

Discovery rules were subsequently checked with `gguf-meta` against the three Qwen3
reranker GGUF files under `E:\Models\LMStudio`; their observed metadata is recorded
in section 5.

## 1. Intended behavior and scope

Add a public, provider-independent text reranker contract in `Simulacrum.AI` and a
local GGUF implementation built directly on LLamaSharp. An application supplies
one query and an ordered collection of candidate texts, and receives relevance
scores sorted from highest to lowest with indices into the original collection.

The first release includes local discovery, execution options, score normalization,
top-N selection, cancellation, usage reporting, service discovery, and safe native
resource ownership. It fits the existing unified `Simulacrum.AI` package.

Focus model support on Qwen and Nemotron. The three available Qwen3 GGUFs provide
the first concrete profile and acceptance fixtures. Nemotron profile details depend
on the reranker the user is currently obtaining. Jina is outside the target scope.

Cloud reranking, multimodal candidates, document chunking, automatic truncation,
retrieval/storage integration, streaming scores, middleware builders, and shared
weight/context pools are follow-up work. The initial interface is text-specific;
there is no current requirement for a generic candidate type. Original indices let
applications associate scores with richer document objects without copying those
objects into the contract.

## 2. Findings that shape the implementation

| Existing source | Finding and implication |
|---|---|
| [IAIProvider](../src/Abstractions/IAIProvider.cs) | Embeddings use a separate catalog and default interface implementations. Reranking should use the same compatibility approach. |
| [ModelOperations](../src/Abstractions/ModelOperations.cs) | `Reranking = 4` already exists. Activate its documented behavior without changing enum values. |
| [LLamaModel](../src/Providers/LLama/LLamaModel.cs) | Classification rejects explicit reranking and excludes pooling type 4. Discovery needs a reranking descriptor branch. |
| [GgufMetadataReader](../src/Providers/LLama/GgufMetadataReader.cs) | Drops the named rerank template and classifier-label arrays. Retain the exact rerank key and bounded string-array labels. |
| [ModelCatalogSnapshot](../src/Core/Utilities/ModelCatalogSnapshot.cs) | One immutable snapshot contains chat and embedding collections. Add a third collection and publish all three together. |
| [LLamaCatalogCache](../src/Providers/LLama/LLamaCatalogCache.cs) | Local metadata version is 4; decoding permits only chat/embeddings. Previously excluded rerankers require rediscovery. |
| [LLamaEmbeddingGenerator](../src/Clients/LLama/LLamaEmbeddingGenerator.cs) | Provides local option validation and serialized execution precedents, but its tokenizer uses different special-token settings and its disposal is less defensive than the chat client's. |
| [LLamaChatClient](../src/Clients/LLama/LLamaChatClient.cs) | Provides a disposal flag and a gate that coordinates disposal with native operations. Use this lifetime pattern for the new client. |
| [LLamaSharp reranker](../../LLamaSharp/LLama/LLamaReranker.cs) | Raw pair concatenation, fixed first-output selection, and unconditional sigmoid are unsuitable assumptions for model-aware support. This helper is not part of the proposed implementation. |
| [LLamaSharp context](../../LLamaSharp/LLama/LLamaContext.cs) | Encode/decode reject batches larger than the effective batch size. Async execution uses `Task.Run`; cancellation cannot reliably interrupt an already-running native call. |
| [LLamaSharp model parameters](../../LLamaSharp/LLama/Common/ModelParams.cs) | Logical and physical batches default to 512; `SeqMax` defaults to 1. Batch/attention requirements belong to each model profile. |
| [LLamaSharp native output access](../../LLamaSharp/LLama/Native/SafeLlamaContextHandle.cs) | Exposes logits and sequence outputs, but rank output width differs from the embedding-width span. Read only validated classifier outputs. |

Microsoft's interfaces establish the relevant shape: asynchronous operations with
optional request options and cancellation, `IDisposable`, and
`GetService(Type, object?)`. Metadata is obtained through `GetService`; it does not
need to be an additional interface property. Reuse Microsoft's `UsageDetails` and
`AdditionalPropertiesDictionary` where applicable, while defining the missing
reranker types in the `Simulacrum.AI` namespace.

## 3. Public contract

### 3.1 Interface and request/response types

Place the following types in `src/Abstractions`. The sketches establish the public
shape; implementation should add XML documentation and constructor validation.

```csharp
namespace Simulacrum.AI;

public interface IReranker : IDisposable
{
    Task<RerankResponse> RerankAsync(
        string query,
        IEnumerable<string> documents,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default);

    object? GetService(Type serviceType, object? serviceKey = null);
}

public sealed class RerankOptions
{
    public int? TopN { get; set; }
    public bool NormalizeScores { get; set; } // Default: preserve native scores.
    public string? Instruction { get; set; } // Null uses the model/profile default.
    public Microsoft.Extensions.AI.AdditionalPropertiesDictionary?
        AdditionalProperties { get; set; }

    public RerankOptions Clone();
}

public sealed class RerankResult
{
    public RerankResult(int index, float score);
    public int Index { get; }
    public float Score { get; }
}

public sealed class RerankResponse
{
    public RerankResponse(IEnumerable<RerankResult> results);
    public IReadOnlyList<RerankResult> Results { get; }
    public string? ModelId { get; set; }
    public RerankScoreKind ScoreKind { get; set; }
    public bool IsNormalized => ScoreKind == RerankScoreKind.Probability;
    public Microsoft.Extensions.AI.UsageDetails? Usage { get; set; }
    public Microsoft.Extensions.AI.AdditionalPropertiesDictionary?
        AdditionalProperties { get; set; }
    public object? RawRepresentation { get; set; }
}

public enum RerankScoreKind
{
    Logit,
    Probability
}

public sealed class RerankerMetadata
{
    public RerankerMetadata(
        string? providerName = null,
        Uri? providerUri = null,
        string? defaultModelId = null);

    public string? ProviderName { get; }
    public Uri? ProviderUri { get; }
    public string? DefaultModelId { get; }
}
```

`Task<T>` follows the existing chat/embedding methods. A single completed response
is sufficient: the caller needs the scores for all candidates to determine rank.
`RawRepresentation` remains null for the initial local implementation, which has
no distinct native response object to preserve. Additional properties are extension
data; undocumented entries must not silently alter local execution behavior.

Implement `Clone()` by copying the typed values and the additional-properties
dictionary. Values inside that dictionary retain their existing object references,
as with a shallow options clone. The local adapter captures the typed values and
materializes the candidate sequence once before its first asynchronous wait; it
never mutates the caller's sequence or options. Concurrent mutation while that
snapshot is being taken remains the caller's responsibility.

### 3.2 Result semantics

| Input or option | Required behavior |
|---|---|
| Null query | `ArgumentNullException`, parameter `query`. |
| Empty/whitespace query | `ArgumentException`, parameter `query`. |
| Null documents | `ArgumentNullException`, parameter `documents`. |
| Null candidate | `ArgumentException` identifying its original index. Empty/whitespace candidate text is permitted. |
| Empty candidate collection | Empty response with zero usage; no tokenization or scoring. Validate query/options, cancellation, and disposed state first. |
| Duplicate texts | Preserve each candidate and its distinct original index. |
| `TopN = null` | Return every candidate. |
| `TopN <= 0` | `ArgumentOutOfRangeException` before native work. |
| `TopN > documents.Count` | Return all available candidates. |
| Default normalization | Preserve the profile's native finite score. For observed Qwen rank-head exports it is already a probability; report `ScoreKind`. Higher means more relevant. |
| `NormalizeScores = true` | Apply sigmoid only to a profile's scalar logit; leave probability output unchanged. Float probabilities can round to 0 or 1 and are not guaranteed calibrated. |
| Equal native ranking scores | Order by ascending original index. |
| NaN/infinite native score | `InvalidOperationException` identifying the candidate; return no partial response. |

Always score all candidates, sort by descending **native** score and ascending index,
then select top N and apply optional normalization to returned scores. Sorting
before optional logit normalization preserves distinctions that sigmoid rounding
can erase. Native probabilities do not expose recoverable pre-softmax precision.
Top N changes the response size, not the amount of inference or token usage.
Scores from different models or requests have no guaranteed common scale.

`RerankResult` validates a nonnegative index and a finite score. `RerankResponse`
copies its results into a read-only collection so subsequent mutation of a source
list cannot change the published response. Metadata properties retain the familiar
Microsoft response-style setters.

### 3.3 Service discovery and composition

Add `RerankerBase` in `src/Core` with model metadata, hosting-provider metadata,
and a virtual `GetService` implementation. Return:

- The client itself when it satisfies the requested type, including `IReranker`.
- The configured descriptor for `IRerankingModelInfo` and `IModelInfo`.
- `RerankerMetadata`, with provider name `LLama`, null URI, and the local model ID.
- Null for unknown service types or non-null service keys; reject null service types.

Add generic `GetService<TService>` and `GetRequiredService<TService>` extensions in
`src/Core/Extensions/RerankerExtensions.cs`. Keep the interface small enough to
wrap directly; builders and built-in logging/caching decorators are unnecessary
for initial support. Do not expose the mutable native context through the
interface's service-discovery contract. Applications can register `IReranker`
using normal dependency injection and let the container own its lifetime.

Concurrent requests are supported. The local implementation serializes them on
one native context. Document cancellation and disposal behavior explicitly.

## 4. Model metadata and provider integration

### 4.1 Reranking descriptors

Add `IRerankingModelInfo : IModelInfo` using an explicit default implementation of
`IModelInfo.Operations` that returns `ModelOperations.Reranking`, following
`IEmbeddingModelInfo`. No embedding dimension belongs in this interface.

Add `RerankingModelInfo` in `src/Core`, following `EmbeddingModelInfo`:

- Constructor arguments: publisher, ID, display name, positive context length,
  and optional copied, read-only properties.
- `Operations = Reranking`, `MaxTokens = 0`, `Features.None`, text input,
  and `ReasoningCapabilities.None`.
- Add `Modalities.Scalar = 128` in `IModelInfo.cs` for numeric relevance output.
  Preserve all existing modality values. Document this additive enum member.
- Reuse publisher/ID equality and hashing. Local duplicate filename IDs continue
  to be distinguished operationally by `Properties["path"]`.
- Retain the existing local metadata keys: `path`, `arch`, `llama.options`, and
  relevant pooling/attention/width metadata. Also retain
  `tokenizer.chat_template.rerank`, classifier labels, and record the detection source in
  `llama.reranking_detection` (`rank-pooling`, `template-and-name`, or
  `explicit-override`). Hidden embedding width does not represent the number of
  relevance scores and is not a discovery prerequisite.

Keep `IModelInfo`'s legacy default operation as chat.

### 4.2 Provider API

Add default members to `IAIProvider`:

```csharp
IReadOnlyList<IRerankingModelInfo> SupportedRerankingModels
    => Array.Empty<IRerankingModelInfo>();

IReranker GetReranker(IRerankingModelInfo modelInfo)
    => throw new NotSupportedException(
        "Reranking is not supported by this provider.");

IReranker GetReranker(
    IRerankingModelInfo modelInfo,
    LLamaRerankingOptions options)
    => throw new NotSupportedException(
        "Local reranking execution options are not supported by this provider.");
```

`LLamaProvider` implements both factories using `LLamaRerankerClient`; cloud
providers inherit the empty catalog and throwing defaults. The existing
`AIProviderFactory.CreateLLamaProvider` already carries discovery options and
requires no new factory method.

Factories accept suitable metadata independently of catalog membership, consistent
with embedding factories. The local implementation requires a reranking operation,
positive context length, and a nonblank existing model path before native loading.
It must reject a custom descriptor advertising only chat or embeddings, even if
that descriptor implements `IRerankingModelInfo`.

Client instances own their weights and contexts. Disposing the provider does not
dispose already-created rerankers; update the provider's resource-ownership docs
to cover all client types.

### 4.3 Atomic catalog publication

Extend `ModelCatalogSnapshot` with
`IReadOnlyList<IRerankingModelInfo> RerankingModels` and update `Empty`, `Create`,
and `WithModels`. Partition by operation flags and require reranking descriptors
to implement `IRerankingModelInfo`, just as embeddings require their specialized
interface.

Expose `SupportedRerankingModels` from `AIProvider` through the same volatile
snapshot read. Preserve reranking and embedding collections when chat capabilities
are updated. All refreshes must fully enumerate and validate the three partitions
before committing the cache and publishing one new snapshot. Failed/cancelled
refreshes preserve the previous snapshot and cache; collections already returned
to callers remain immutable snapshots. Separate property reads across a refresh
can observe different snapshot generations, as they can today.

## 5. Local discovery, overrides, and cache migration

### 5.1 Observed Qwen3 metadata

The user's three files were inspected using `gguf-meta <model-path>`. All three
already supply decisive rank-pooling metadata as well as the proposed template/name
evidence:

| GGUF under `E:\Models\LMStudio\qwen` | `general.name` | Architecture | Context | Pooling | Named rerank template |
|---|---|---|---:|---:|---|
| `Qwen3-Reranker-0.6B/Qwen3-Reranker-0.6B-BF16.gguf` | `Qwen3 Reranker 0.6B` | `qwen3` | 40960 | 4 | Present |
| `Qwen3-Reranker-4B/Qwen3-Reranker-4B-BF16.gguf` | `Qwen3 Reranker 4B` | `qwen3` | 40960 | 4 | Present |
| `Qwen3-Reranker-8B/Qwen3-Reranker-8B-BF16.gguf` | `Qwen3 Reranker 8B` | `qwen3` | 40960 | 4 | Present |

All three declare `general.basename = Qwen3-Reranker`. Running the tool's
`--chat-template` option confirmed that `tokenizer.chat_template.rerank` contains
the same nonempty template in each file, with `{query}` and `{document}`
placeholders, a relevance instruction, and a yes/no assistant prefix. The ordinary
`tokenizer.chat_template` is also present; its presence alone says nothing about
reranking.

These exact files will enter `SupportedRerankingModels` automatically through
rank-pooling evidence. Template-plus-name detection covers similar exports that
omit pooling or declare another recognized pooling mode.

### 5.2 Classification rules and precedence

Update `LLamaModel.Classify` and discovery documentation with these rules:

| Evidence/configuration | Classification |
|---|---|
| Projector file | Excluded; operation overrides remain invalid. |
| Explicit `None` | Excluded. |
| Rank pooling (`<arch>.pooling_type = 4`), valid architecture and positive context | Reranking, without requiring embedding dimensions. |
| Rank pooling with explicit chat/embedding override | Configuration error identifying the model path. |
| Explicit `Reranking`, valid architecture and positive context | Reranking intent; the selected model profile defines native execution/pooling. This permits intentionally configured exports with missing or another recognized pooling declaration. |
| Nonempty string `tokenizer.chat_template.rerank` **and** a reranker name hint, valid architecture/context, no explicit operation, pooling absent or recognized | Reranking; evaluate this evidence before automatic embedding/chat fallback. |
| Only a reranker name or only a named rerank template, no decisive pooling | Excluded as ambiguous; require an explicit operation rather than defaulting to chat. |
| Automatic candidate with invalid/missing architecture or context | Excluded. |
| Malformed/unknown pooling declaration | Automatic discovery excludes it; an explicit reranking override also rejects the invalid declaration with a configuration error. |
| Existing sequence pooling 1/2/3 without an explicit reranking override or combined template/name evidence | Existing embedding classification. |
| Combined operation flags | Continue rejecting for built-in local models. |

Apply projector/`None` handling and explicit overrides first. Preserve the existing
error for rank pooling explicitly configured as chat or embeddings. Other explicit
chat/embedding overrides take precedence over template/name inference. For automatic
classification, validate architecture/context and pooling declarations, then prefer
rank pooling, then the combined template/name rule, then existing embedding rules,
and finally the guarded chat fallback.

Match whole, case-insensitive tokens `rerank`, `reranker`, or `reranking` in
`general.name`, `general.basename`, or the filename stem. Non-letter/digit characters
delimit tokens, so `Qwen3-Reranker-0.6B` matches. Do not use parent-directory names,
base-model metadata, the architecture name `qwen3`, or incidental substrings such as
`rerankable`. The named rerank template and name hint must both be present for the
fallback rule; a generic chat template never satisfies it. Missing, empty,
whitespace-only, array-valued, or non-string rerank templates do not satisfy the
rule. An invalid named template does not erase otherwise valid rank-pooling
evidence, but its usability still requires execution validation.

An explicit operation is a declaration by the application, not proof of a trained
classification head. Missing or recognized non-rank pooling may be overridden;
native loading/context creation/scoring still determine executable compatibility.
Rank pooling and combined template/name evidence establish discovery intent, not
native execution verification. Models without either evidence path require an
explicit reranking override.

Extend `LLamaModelOptions.Operations` documentation to allow `Reranking`. Keep
`EmbeddingDimensions` scoped to embeddings; reranking does not require or consume
it. Preserve validation of a supplied nonpositive dimension override, and document
that a positive embedding dimension has no reranking effect. Rerankers bypass
chat-only projector pairing and tool-profile validation, as embedding models do.

The existing sidecar enum converter can parse `Reranking`; update its semantic
validation. Keep sidecar schema version 1 because no new JSON field is needed:

```json
{
  "schemaVersion": 1,
  "operations": "Reranking"
}
```

Programmatic non-null overrides retain precedence over sidecar fields.

### 5.3 Metadata retention and cache migration

Update `LLamaModel.Discover` to return `RerankingModelInfo` before the chat branch.
Extend `GgufMetadataReader.IsRelevant` to retain the exact key
`tokenizer.chat_template.rerank`; do not retain every named chat template by prefix.
Preserve its non-string/array declarations as invalid markers rather than converting
numbers or booleans into valid template strings. Existing metadata size limits and
duplicate-key validation continue to apply. The reader already retains pooling,
architecture, context, and name hints. No template rendering, tensor reads, native
initialization, or external `gguf-meta` process belongs in production discovery;
the tool was used only to inspect the user's fixtures.

Also retain `<arch>.classifier.output_labels` as a bounded string array. The existing
reader's string-valued dictionary can store its canonical JSON representation and
discovery can publish a copied read-only label list. Read only the whitelisted
label array, with bounded element count/string lengths; continue skipping tokenizer
vocabularies and unrelated arrays. Validate array element types and preserve invalid
declarations for explicit errors. Do not infer labels from hidden embedding width.

Increment `LLamaCatalogCache.MetadataVersion` from 4 to 5 and permit reranking
operations during decoding. A version-4 snapshot may have omitted rank-pooling
files, classified ambiguous decoder rerankers as chat, or discarded named rerank
templates. Decoding only its stored models cannot repair all of these cases. Reject
the old snapshot and rescan GGUF metadata during normal initialization. Keep the shared
outer cache envelope and cloud cache formats unchanged. Existing manifest and
override-scope handling already include sidecars and operation values.

## 6. Model-aware execution on LLamaSharp

Implement Simulacrum's own reranker over `LLamaWeights`, `LLamaContext`,
`LLamaBatch`, and the native output accessors. The implementation does not construct
or call `LLamaReranker`. Qwen3 is the first concrete acceptance target. Nemotron
gets a separate profile when the user supplies the chosen reranker; no Nemotron
reranker is currently available locally. The existing Nemotron Embed files remain
embedding models.

### 6.1 Separate model profiles from native execution

Add `LLamaRerankerClient : RerankerBase, IReranker`, an internal
`ILLamaRerankingBackend`, and `LLamaNativeRerankingBackend`. Add an internal
`ILLamaRerankingProfile` responsible for:

- Selecting an explicitly supported model/export format from metadata/configuration.
- Preparing the exact prompt or pair tokens, including instructions and delimiters.
- Defining causal versus noncausal evaluation and required pooling/output mode.
- Defining output width, positive-class selection, and native score semantics.

The native backend owns weights/context, evaluates prepared tokens, copies the
required output values before the next native call, and resets memory. The client
owns request snapshots, serialization, result ordering, top N, and usage reporting.
A prepared pair contains its exact token array and count; validation and inference
use that same array, eliminating tokenizer drift and duplicate tokenization.

Implement `Qwen3RerankingProfile` first. An unidentified or unimplemented profile
fails with `NotSupportedException` before native inference, explaining which
metadata/configuration is missing. Discovery intent and executable profile support
remain distinct. Do not assign the Qwen profile merely because another reranker
uses a decoder or has a yes/no instruction.

### 6.2 Qwen's reference score and the observed GGUF export

The [Qwen3 model-author reference](https://huggingface.co/Qwen/Qwen3-Reranker-0.6B/blob/main/README.md)
formats each pair, evaluates the final prompt position, and computes:

```text
p(relevant) = softmax([logit("no"), logit("yes")])[yes]
            = sigmoid(logit("yes") - logit("no"))
```

No answer sampling or generation is required. This is a model relevance score,
not a guarantee of calibrated probability across requests or models.

The user's GGUFs have additional evidence omitted from the `gguf-meta` text dump:
`qwen3.classifier.output_labels` is a string array `['yes', 'no']` in all three files.
A managed read of the 0.6B tensor descriptors confirms `cls.output.weight` has shape
`[1024, 2]`. There is no standalone `output.weight` tensor in that export.

The pinned llama.cpp [Qwen converter](https://github.com/ggml-org/llama.cpp/blob/c0c7e147e7efa6c5858754b47259ba4880f8a906/conversion/qwen.py)
extracts the yes/no rows of the language-model head into this classification head.
Its [rank pooling graph](https://github.com/ggml-org/llama.cpp/blob/c0c7e147e7efa6c5858754b47259ba4880f8a906/src/llama-graph.cpp)
selects the last Qwen token, applies the classification projection, and applies
softmax. Therefore the primary path for these GGUFs is native rank pooling with
correctly prepared prompt tokens, reading the output corresponding to `yes`.
The output is already normalized; never apply another sigmoid or softmax to it.

Do not assume output index zero is positive for every model. Validate labels/order
and expected width. For the observed Qwen exports the order is yes, no. A missing
or incompatible head/label contract is an unsupported export, not permission to
read an arbitrary hidden-state component as relevance.

A vocabulary-logit path is possible for a future export that genuinely retains the
correct full language-model head: request final-position logits, validate that
`yes` and `no` each map to the intended single token, and compute their difference.
It is not the fallback for the current files. A native loader's tied-embedding
fallback does not reconstruct a discarded, untied language-model head. The first
release need only implement the verified rank-head path.

### 6.3 Prompt preparation and tokenization

Read `tokenizer.chat_template.rerank` and compile its explicit `{query}` and
`{document}` placeholders. The observed template is plain substitution text, not
an arbitrary Jinja program. Render placeholders once without recursively replacing
placeholder-like text inside user inputs. Preserve all whitespace, especially the
two trailing newlines following `</think>`; do not trim the template.

The Qwen profile owns the system instruction, task instruction, user query/document
layout, and final assistant prefix. `RerankOptions.Instruction = null` uses the
model/profile's default task instruction. An explicit instruction changes only the
reviewed task-instruction location. Unsupported template syntax or task-instruction
placement fails clearly instead of silently falling back to the generic chat
format. A missing named template may use the known Qwen reference format only for
an explicitly recognized Qwen3 reranker profile.

Tokenize with the profile's exact BOS/EOS and special-token policy. For the Qwen
format, template control markers such as `<|im_start|>` and `<|im_end|>` must become
special token IDs, and no additional automatic BOS/EOS token is inserted. The
observed GGUF metadata declares both automatic additions false. Use LLamaSharp's
explicit `addBos`/`special` flags and test the resulting token sequence against the
reference. Match the reference's prefix/body/suffix segmentation where it affects
BPE boundaries; cache constant prefix/suffix tokens only after equivalence checks.
Do not tokenize the query and document independently and append them.

The complete prepared sequence includes instructions, both texts, separators,
and the assistant prefix. Its actual token count determines context validation
and usage. A future Nemotron profile may instead require encoder pair tokens,
segment information, different instructions, or another classifier layout; its
model card/export must establish those choices.

### 6.4 Execution settings and native initialization

Add sealed `LLamaRerankingOptions` with public, SDK-independent fields:

| Property | Default | Meaning |
|---|---|---|
| `int? ContextSize` | null | Model's advertised context ceiling; explicit size is positive and does not exceed it. |
| `int GpuLayerCount` | -1 | All layers; 0 selects CPU; less than -1 is invalid. |
| `int? BatchSize` | null | Logical batch default, currently 512; explicit size is positive. |
| `int? MicroBatchSize` | null | Physical batch default, currently 512; explicit size is positive. |

Resolve defaults independently and validate sizes before native initialization.
The custom causal Qwen backend does not inherit `LLamaReranker`'s unconditional
equal-batch requirement: require micro-batch no larger than logical batch, then
honor any additional constraints established by native acceptance. A noncausal
profile may require equal batches and full-pair evaluation. Bind those rules to the
profile, not to a blanket assumption that every reranker is noncausal.

Construct weights and context directly, with exception-safe cleanup:

```csharp
ModelParams parameters = new(modelPath)
{
    ContextSize = resolvedContextSize,
    GpuLayerCount = options.GpuLayerCount,
    Embeddings = true,                 // Qwen rank-head profile.
    PoolingType = LLamaPoolingType.Rank,
    SeqMax = 1
    // Apply resolved batch settings; retain Qwen's causal attention behavior.
};
LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
LLamaContext context = weights.CreateContext(parameters);
```

Verify the native model/context agree with the profile: Qwen decoder support,
effective rank pooling, effective context/batch settings, valid output contract,
and expected attention behavior. Failure disposes context and weights. Discovery
remains metadata-only; client initialization may read bounded tensor descriptors
to validate the required classification head, without reading tensor values.

`GetEmbeddingsSeq` exposes a span sized as hidden embedding width even though rank
output has classifier width. Isolate a checked rank-output helper: validate the
expected classifier width/labels and copy only that known prefix, never the entire
reported span. Use the validated metadata/head contract for the pinned Qwen export.
If a corrected rank-specific LLamaSharp accessor is required, add a narrow binding
fix or upgrade the dependency; keep scoring, profiles, and prompt preparation in
Simulacrum. Avoid reflection into private SDK members or a second independently
loaded native runtime. This output-access check belongs in the initial native spike.

### 6.5 One pair at a time, with causal prompt chunking

Start with one sequence and one pair at a time. Clear native memory before a pair,
create `LLamaBatch` entries with sequence zero and monotonically increasing token
positions, evaluate the prepared prompt, then read/copy its final rank output.
Keep all native state changes inside the per-client gate.

For causal Qwen, a prompt may exceed `BatchSize` while fitting `ContextSize`.
Evaluate it in chunks no larger than the effective logical batch, retain KV state
across chunks, and request the required final output. The micro-batch setting
controls native evaluation granularity. Require full-prompt versus chunked-prompt
score equivalence in native tests before claiming this path works. Do not impose
an artificial 512-token pair limit once chunking is verified; batch size and total
context have different meanings.

Noncausal profiles must not use the causal chunking path: later tokens can affect
earlier states. Their own profile determines full-sequence/batch limits. Multi-pair
batching, sequence-capacity changes, and cross-request prefix sharing are later
optimizations requiring separate equivalence and lifetime tests.

### 6.6 Request algorithm, score semantics, and lifetime

1. Validate disposed state, cancellation, query, documents, and typed options.
   Snapshot the candidate sequence and options before the first asynchronous wait.
2. Acquire the per-client gate and recheck disposed state. Prepare/tokenize pairs
   and preflight the actual context and profile-specific limits before inference.
   Empty requests follow the contract without entering native evaluation.
3. Evaluate prepared pairs in input order, checking cancellation before/after
   each native operation/chunk. Read only the profile's validated outputs and
   reject nonfinite scores or invalid probability ranges.
4. Preserve native scores. Qwen rank-head probabilities remain probabilities.
   A scalar-logit profile returns logits by default and optionally applies sigmoid.
   Set `RerankResponse.ScoreKind` accordingly; no double normalization is allowed.
5. Sort by the native ranking score and original index, select top N, and normalize
   logit outputs only if requested. Normalization must not introduce sorting ties
   before top-N selection. Already-rounded native probabilities can genuinely tie;
   do not invent raw logit precision unavailable in that output path.
6. Accumulate checked `long` token usage for every evaluated prepared pair,
   including repeated instructions/query and all control tokens. Set
   `UsageDetails.InputTokenCount` and `TotalTokenCount` to that sum and
   `OutputTokenCount = 0`. Chunking does not add fictitious input tokens.
   Return no partial response on failure/cancellation.
7. Reset native memory in `finally` after work finishes; release the gate afterward.
   A reset failure faults the client for subsequent inference without hiding the
   original request exception.

For context overflow, throw `ArgumentException` naming `documents` and its original
index, actual prepared token count, and effective context limit. Noncausal batch
errors additionally explain the profile's batch requirement. Reject oversized
inputs; no automatic truncation/chunking of document content is introduced.
Causal execution chunks the token evaluation, preserving the complete prompt.

Await actual native work even when cancellation arrives. The SDK's `Task.Run`
encode/decode wrappers do not reliably interrupt an already-running native call;
an early-return wrapper must not release the gate or dispose a context while that
work continues. Check cancellation between chunks and candidates.

Make disposal idempotent with an atomic flag, mark disposed before waiting for
the same gate, then dispose context and weights in exception-safe order. Active
work finishes before native resources are released; queued/new calls fail on the
post-acquisition disposed check. Keep the semaphore valid for queued waiters.
The scripted backend must test each ordering without model weights.

## 7. Implementation sequence and file map

Each step has an independently reviewable outcome; ship only after all steps pass.

| Step | Files | Deliverable and acceptance condition |
|---|---|---|
| 1. Public contract | New abstraction files for `IReranker`, options, result, response, score kind, metadata, `IRerankingModelInfo`, and `LLamaRerankingOptions`; update `IAIProvider.cs`, `IModelInfo.cs`, `ModelOperations.cs`, `LLamaProviderOptions.cs` | Documented API, preserved enum values and default provider behavior; contract/model/legacy compatibility tests pass. |
| 2. Core metadata and catalogs | New `RerankingModelInfo.cs`, `RerankerBase.cs`, `Extensions/RerankerExtensions.cs`; update `Utilities/ModelCatalogSnapshot.cs` and `AIProvider.cs` | Three immutable partitions, correct service discovery, atomic refresh, chat updates preserving both other catalogs. |
| 3. Managed local discovery | Update `Providers/LLama/LLamaModel.cs`, `LLamaConfiguration.cs`, `LLamaCatalogCache.cs`, and `GgufMetadataReader.cs` | Rank pooling and template/name classification, exact named-template retention, explicit overrides, metadata-only cold/warm discovery, version-4 invalidation. |
| 4. Model-aware native adapter | New `Clients/LLama/LLamaRerankerClient.cs`, `LLamaRerankingBackend.cs`, `ILLamaRerankingProfile.cs`, `Qwen3RerankingProfile.cs`, `LLamaRerankTemplate.cs`, and a bounded tensor-descriptor reader in Core utilities | Exact Qwen preparation, validated rank output, custom native evaluation/chunking, score-kind handling, limits, usage, cancellation, and lifetime tests. |
| 5. Provider wiring | Update `Providers/LLama/LLamaProvider.cs` | Both factories create rerankers; validation precedes native initialization; provider lifetime leaves client ownership with the caller. |
| 6. Packaging and docs | New `docs/reranking.md`; update `docs/llama.md`, `docs/embeddings.md`, `docs/packages.md`, `README.md`, and `src/AI/AI.csproj`; extend package consumer and test docs | Usage examples, limitations, and packaged docs agree with behavior; fresh consumer validates the shipped assemblies. |
| 7. Acceptance and Nemotron profile | New/updated tests in `tests/Core.Tests` and `tests/LLama.Tests`; package-check/Verify updates; add a separate Nemotron profile after model inspection | Offline/package checks and Qwen native acceptance pass. Selected Nemotron model card, export metadata, input format, output semantics, and native reference checks establish its support. |

The existing project-reference chain already makes abstraction/core/provider/client
types available from the unified package. No additional production project or
LLamaSharp dependency is required. Pack `docs/reranking.md` with the other user
documentation; this implementation-plan document need not be packaged.

## 8. Validation plan

### 8.1 Core contract and compatibility tests

Add `RerankingContractTests`, `RerankingModelInfoTests`, `RerankerServiceTests`, and
`RerankingCatalogTests` under `tests/Core.Tests`:

- Default provider catalog is empty and both factories throw, including calls
  through legacy implementations without new members.
- Reranking operation dispatch works through both specialized and base model
  interfaces. Constructor/property-copy/equality invariants match existing models.
- Existing operation/modality numeric values are preserved; scalar output is 128.
- Options clone copies the dictionary and typed fields; responses snapshot results.
- `Instruction` uses documented profile defaults; score kind describes returned
  values. A native probability is preserved with either normalization option.
- Service retrieval returns client/model/metadata, supports generic extensions,
  and handles null types, unknown types, and keys correctly.
- Mixed chat/embedding/reranking catalogs initialize, refresh, and restore correctly;
  invalid reranking descriptor types fail before publication. Chat capability
  updates preserve both other collections.
- Failed enumeration, failed cache storage, queued cancellation, and refresh races
  preserve the same catalog/cache guarantees across all three collections.

Extend `EmbeddingCompatibilityFixtureTests` using the existing frozen fixture DLL;
do not rebuild or replace that DLL to make compatibility pass. Verify it dispatches
the new default reranking members. Update the existing catalog test that currently
treats an `IEmbeddingModelInfo` advertising `Reranking` as an ignored descriptor:
it should now fail the specialized reranking-type validation. Keep the `None` case.

### 8.2 Managed discovery/cache tests

Add `RerankingDiscoveryTests`, `RerankingModelCacheTests`, and `RerankingProviderTests`
under `tests/LLama.Tests`, marked `TestCategory("Unit")`, using `GgufTestFiles`:

- Pooling 4 classifies valid encoder and decoder metadata into only the reranking
  catalog; missing embedding widths do not exclude a valid reranker.
- Metadata fixtures reproducing the three observed Qwen3 names, architecture,
  context length, pooling 4, and named template all classify automatically, with
  no model-specific override. They retain the named template, classifier labels, and detection source
  through cold/warm catalog initialization.
- Named rerank template plus a whole-token name hint classifies when pooling is
  missing or recognized non-rank. Cover names from `general.name`,
  `general.basename`, and filename stem, including case and delimiter variants.
- Name alone, template alone, generic chat template plus a name, incidental name
  substrings, parent-directory/base-model hints, and empty/non-string/array-valued
  named templates do not trigger automatic reranking. Ambiguous candidates with
  no decisive pooling do not become chat models. Valid rank pooling still wins
  independently of template/name evidence.
- Combined template/name evidence precedes automatic embedding classification;
  explicit overrides retain the documented precedence. Metadata reader tests
  verify exact-key retention, bounded string-array labels, invalid-type markers,
  and existing size limits. Factory validation checks required head descriptors
  without reading tensor values or entering native inference.
- Invalid architecture/context/pooling, projector files, combined flags, and
  conflicting chat/embedding overrides produce the specified skip/error behavior.
- Explicit reranking works for missing/recognized non-rank pooling; malformed
  declarations still fail. `None` excludes a rank model.
- Sidecar and programmatic precedence, duplicate filename IDs, path casing,
  metadata immutability, and unrelated chat-specific settings are covered.
- Cold/warm snapshots contain reranking metadata, version 4 triggers rediscovery,
  and model/sidecar/override changes invalidate version 5 as expected.
- Option, operation, and missing-path validation fail before native loading.

Update existing `EmbeddingDiscoveryTests` and `EmbeddingModelCacheTests` assertions
that exclude rank files or reject the standalone reranking operation. Continue
asserting that rank files never appear in chat or embedding catalogs and that
combined flags remain invalid. These unit tests must run with the existing offline
guard enabled and must not load weights or contact model-download services.

### 8.3 Adapter tests using the scripted backend

Add `RerankerClientTests`, `RerankerConcurrencyTests`, and `RerankerLifetimeTests`:

- Query/candidate validation, one-time enumeration, option snapshots, empty inputs,
  duplicate texts, all top-N cases, stable ties, and normalization saturation.
- Qwen template byte/whitespace snapshots, special tokens, default/custom task
  instructions, placeholder-like text in inputs, and unsupported template syntax.
- Classifier label-order selection, expected width, already-normalized output,
  double-normalization prevention, scalar-logit normalization, and invalid ranges.
- Exact context/batch boundaries, each overflow type, prepared-prompt counting,
  and a late invalid candidate rejected before any scoring.
- The prepared token array is the evaluated array; total usage includes all prompt
  overhead and does not double-count chunk boundaries. Cover invalid
  scores, backend exceptions, and no partial responses.
- Overlapping requests serialize all backend access; queued cancellation performs
  no backend work; cancellation between pairs and after the last pair returns no
  response; a started native operation is awaited before cleanup/gate release.
- Successful reset permits a subsequent request; reset failure faults the client
  without hiding the first exception.
- Repeated disposal, disposal during active work, queued requests during disposal,
  post-disposal calls, and exception-safe construction dispose resources correctly.

Use task-completion barriers to exercise races deterministically and bounded test
timeouts to detect deadlocks. Assertions should verify observable results and
resource safety, rather than simply duplicating implementation steps.

### 8.4 Qwen native acceptance and subsequent Nemotron acceptance

Add `RerankerNativeTests` marked `TestCategory("NativeIntegration")` and gated by
`LLAMA_RERANKING_MODEL_PATH`. Start with the user's
`Qwen3-Reranker-0.6B-BF16.gguf`. Require an existing complete GGUF; mark tests
inconclusive when unavailable and never download weights automatically.

Use CPU (`GpuLayerCount = 0`) for the initial reproducible baseline and optional GPU
runs. Validate:

- Discovery without overrides, exact named-template retention, yes/no label order,
  required two-output head, decoder/attention behavior, and effective rank pooling.
- Prepared prompt/token IDs against the model-author reference, including exact
  suffix whitespace, special markers, absent automatic BOS/EOS, and task instruction.
- Rank output is a valid two-class probability vector, and the selected `yes` score
  agrees with an independent model-author/llama.cpp reference using the correct
  prepared prompt. Record reference version, input tokens, model/export identity,
  and a justified tolerance. Do not use `LLamaReranker` as the correctness oracle.
- `NormalizeScores` false/true both preserve Qwen's native probability; response
  score kind is probability. Known relevant/unrelated pairs verify semantic ordering.
- Usage equals the number of tokens in each fully prepared input, summed across
  candidates. Formatting overhead is included; chunk boundaries add no tokens.
- A prompt longer than the logical batch but within context yields equivalent
  scores with full-prompt versus causal chunked evaluation. Test different logical
  and physical batch sizes. Any necessary rank-output or micro-batch restriction
  must be resolved in the profile before advertising that execution configuration.
- Exact context overflow rejects before scoring, subsequent valid requests recover,
  and repeated requests, cancellation between chunks, and disposal preserve memory
  and resource ownership. Read only validated classifier outputs from native spans.

The 4B and 8B Qwen files provide optional native acceptance coverage; their managed
metadata discovery is mandatory offline coverage. No claim of execution success is
made by this plan before these native checks run.

When the user's Nemotron reranker is available, inspect its exact model ID/export,
model-author input preparation, output head/labels, pooling, and native architecture
support. Add a separate profile and equivalent reference/token/context/lifetime
checks. Do not reuse Qwen's template, yes/no head assumptions, or attention mode
without evidence. A new profile can reuse the shared native gate, snapshots,
ordering, usage, and provider API.

### 8.5 Package and workflow checks

Extend `tests/EmbeddingPackageConsumer/Program.cs` to validate reranking as another
bundled capability, reusing the existing isolated consumer scripts and journal
package-consumer workflow. Verify public types compile from `Simulacrum.AI`, legacy
defaults dispatch, metadata-only cold/warm rank discovery works, and invalid
execution settings fail before native initialization. Verify `docs/reranking.md`
appears in the package and existing backend/dependency assets continue to flow.

Suggested checks from the repository root after implementation:

```powershell
dotnet restore Simulacrum.Tests.slnx
dotnet build Simulacrum.Tests.slnx -c Release --no-restore
dotnet test Simulacrum.Tests.slnx -c Release --no-build --no-restore

dotnet restore tests/LLama.Tests/LLama.Tests.csproj
dotnet build tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --settings tests/LLama.Tests/offline.runsettings

./scripts/Test-EmbeddingPackageConsumer.ps1
./scripts/Test-JournalPackageConsumer.ps1

# Set LLAMA_RERANKING_MODEL_PATH to a complete local reranker GGUF first.
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~RerankerNativeTests"
```

The existing Verify workflow already runs core tests and offline LLaMA unit tests
separately. Keep native acceptance opt-in and update workflow step descriptions to
mention reranking. The two package scripts each validate fresh local packages;
one may suffice during iteration, while the combined journal check preserves the
release-level regression coverage.

## 9. Proposed application example

Include a compiling equivalent of this example in `docs/reranking.md`:

```csharp
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateLLamaProvider(new()
{
    ModelsDirectoryPath = @"E:\Models\LMStudio"
});

IRerankingModelInfo model = provider.SupportedRerankingModels.Single(
    candidate => candidate.Id == "Qwen3-Reranker-0.6B-BF16");
using IReranker reranker = provider.GetReranker(model, new LLamaRerankingOptions
{
    GpuLayerCount = 0,
    ContextSize = 2048,
    BatchSize = 512,
    MicroBatchSize = 512
});

string[] documents =
[
    "A bicycle has two wheels.",
    "The giant panda is a bear species endemic to China.",
    "Pandas eat mostly bamboo."
];

RerankResponse response = await reranker.RerankAsync(
    "What is a panda?",
    documents,
    new RerankOptions { TopN = 2, NormalizeScores = true },
    CancellationToken.None);

Console.WriteLine(response.ScoreKind); // Probability for this Qwen export.
foreach (RerankResult result in response.Results)
{
    Console.WriteLine($"{result.Score:F4}: {documents[result.Index]}");
}
```

## 10. Completion criteria

The shared API/Qwen stage is complete when an application can install the unified
package, discover the user's Qwen rerankers, call through `IReranker`, and receive
correct ordered indices, model-native probabilities, and prepared-input usage.
Legacy providers continue to load, chat/embedding behavior retains its contracts,
discovery remains managed-only, cache migration restores the new metadata, and
Qwen reference/native/offline/package checks pass. No production path calls
`LLamaReranker`.

Nemotron support is a subsequent profile stage dependent on the specific model the
user is obtaining. The interface and backend are prepared for it; its execution
support is complete only after model-specific preparation/scoring acceptance.
Jina is not a required fixture or support target.

Document the validated model/export profiles, score kinds, sequential pair
throughput, actual formatted context limits, absence of automatic truncation, and
native-call cancellation latency. The initial native spike must settle rank output
access and causal chunking against the pinned backend before implementation
claims those configurations are supported.
