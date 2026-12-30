# Text reranking

Simulacrum.AI provides `IReranker` for scoring an ordered collection of candidate
texts against one query. Results contain relevance scores and zero-based indices
into the original collection. Install the unified `Simulacrum.AI` package; no
separate reranking package is required.

The local LLaMA provider implements text reranking for Qwen3 and Qwen3-VL two-class
rank-head GGUF exports. Cloud providers discover no reranking descriptors and throw `NotSupportedException` from both `GetReranker` overloads.
Custom providers must recompile with `ModelInfo` factory signatures and inherit throwing defaults for unimplemented operations. See [consumer migration](packages.md#migrating-model-consumers).

## Discover and rerank

Supply an existing, complete GGUF and a matching LLamaSharp backend. See
[local setup](llama.md#setup) for CUDA13 and CPU backend requirements. This example
selects CPU execution and a smaller context than the model's advertised ceiling:

```csharp
using Simulacrum.AI;

using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(new()
{
    ModelsDirectoryPath = Environment.GetEnvironmentVariable("LLAMA_MODELS_PATH")
});

IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
ModelInfo model = models.Where(candidate => candidate.Supports(ModelOperations.Reranking) == true).Single(
    candidate => candidate.Id == "Qwen3-VL-Reranker-2B-BF16");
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
Console.WriteLine($"Prepared input tokens: {response.Usage?.InputTokenCount}");
foreach (RerankResult result in response.Results)
{
    Console.WriteLine($"{result.Score:F4}: {documents[result.Index]}");
}
```

The first `GetModelsAsync()` call scans GGUF metadata without loading native
libraries or weights and returns one immutable snapshot of all model types.
Later calls reuse it, including empty results. `GetModelsAsync(refresh: true)`
rescans the directory and returns a replacement snapshot. Previously returned
snapshots remain unchanged. Failed or cancelled discovery preserves the previous
snapshot and leaves an unsuccessful first discovery uninitialized.

Rank pooling (`<arch>.pooling_type = 4`) with valid architecture and context metadata
identifies a reranker without requiring embedding dimensions. A named rerank template
plus a whole-token reranker name hint also identifies supported discovery intent.
Ambiguous files can use a `Reranking` operation override. See
[reranker discovery](llama.md#reranker-discovery) for precedence and sidecars.
`Id` is the filename stem; use `Properties["path"]` when filenames are duplicated.

`ModelInfo` reports confirmed reranking support, text input, and `Modalities.Scalar`
output (128). Generative output capacity remains null. Optional properties are copied
into read-only collections. Both provider factories accept suitable descriptors independently
of catalog membership; local execution requires confirmed reranking support, positive
context length, an existing nonblank model path, and a supported
profile. Factory construction validates execution options and bounded head metadata
before loading weights, then owns a new weights/context pair.

## Supported exports and validation

The implemented profile requires Qwen3 reranker identity with architecture `qwen3`
or Qwen3-VL reranker identity with architecture `qwen3vl`,
causal attention, exactly the labels `yes` and `no` in metadata order, and
`cls.output.weight` with shape `[hidden width, 2]`. It selects the `yes` output by
label rather than assuming a fixed positive-class index. An unsupported identity,
head, label contract, or template throws `NotSupportedException` before native
loading. Discovery alone does not establish executable support.

| Model/export | Validation status |
|---|---|
| `Qwen3-Reranker-0.6B-BF16.gguf` | Windows x64 CPU acceptance passed against the author's pinned tokenizer and independent direct llama.cpp rank-head evaluation through LLamaSharp 0.30.0 |
| `Qwen3-VL-Reranker-2B-BF16.gguf` | Windows x64 CPU text acceptance passed against matching tokenizer cases and independent direct llama.cpp rank-head evaluation through LLamaSharp 0.30.0 |
| Qwen3 Reranker 4B and 8B BF16 GGUFs | Managed metadata discovery covered; native execution has not been validated |
| Nemotron rerankers | Deferred until the next LLamaSharp release; current LLamaSharp 0.30.0 and its llama.cpp backend lack model support |

The pinned Qwen3-VL 2B export has SHA-256
`7c849a05dd82f9171edfbe01148de98a6313b3e29a54f0bbe2dfefb1dac1a3ef`.
CPU checks compared complete-prompt evaluation with logical/physical batches
512/512, 32/32, and 64/16 within an absolute probability tolerance of `0.0001`.
They also checked exact context boundaries, cancellation, and recovery. The reference
uses the same GGUF's native rank head; it is not a separate Transformers run of
the original language-model weights. GPU execution is configurable but was outside
this CPU validation. See the
[native test guide](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md#native-tests)
for reference provenance and commands.

Nemotron has placeholders only. After the next LLamaSharp release adds native model
support, inspect the selected export's model-author preparation, head/labels, pooling,
and attention behavior, then implement a separate profile and equivalent native
acceptance. Reranking discovery intent can identify a Nemotron GGUF, but both factories
currently reject it with `NotSupportedException` before loading native weights.

The profile renders the reviewed Qwen format, preserving whitespace and special
markers, including the two newlines after `</think>`. It tokenizes the reference
prefix/body/suffix with special-token recognition and no automatic BOS/EOS additions.
A missing named template uses the known reference only for a recognized Qwen3 or
Qwen3-VL profile; arbitrary Jinja or alternative template layouts are unsupported.

## Requests, scores, and usage

| Request option | Default and behavior |
|---|---|
| `TopN` | `null` returns every candidate; a positive value selects up to that many results after every candidate is scored |
| `NormalizeScores` | `false` preserves native scores; `true` applies sigmoid only to scalar logits, after ranking and top-N selection |
| `Instruction` | `null` uses the task instruction in the reviewed template; the reference default is `Given a web search query, retrieve relevant passages that answer the query` |
| `AdditionalProperties` | Extension data; undocumented entries do not change local execution |

An explicit instruction replaces only the task-instruction text. `RerankOptions.Clone()`
copies typed values and the additional-properties dictionary, retaining references to
objects inside it. The client captures typed options and enumerates candidates once
before its first asynchronous wait. Concurrent mutation during capture remains the
caller's responsibility.

Results sort by descending native score, then ascending original index for ties.
Duplicate texts keep distinct indices. `TopN` larger than the candidate count returns
all candidates; zero or negative values throw `ArgumentOutOfRangeException` before
native work. The response holds a read-only result snapshot and reports `ModelId`.

Qwen's rank head already returns a two-class probability vector. Its selected `yes`
score remains unchanged with either normalization setting: `ScoreKind` is
`Probability` and `IsNormalized` is true. The public contract also represents
`Logit` scores for other implementations; the shipped local profile returns
probabilities. Higher scores indicate greater relevance, but scores are not guaranteed
calibrated or comparable across models or requests. Floating-point probabilities can
round to zero or one. Nonfinite or invalid probability output throws
`InvalidOperationException` identifying the candidate, with no partial response.

`Usage.InputTokenCount` and `Usage.TotalTokenCount` count all tokens in every fully
prepared pair, including repeated query, instructions, separators, and control tokens.
`Usage.OutputTokenCount` is zero because scoring generates no answer tokens.
Top-N selection does not reduce inference or usage; evaluation chunks add no tokens.
The local response leaves `RawRepresentation` and `AdditionalProperties` null.

A null query or candidate collection throws `ArgumentNullException`. An empty or
whitespace query, or a null candidate, throws `ArgumentException`; null candidates
are identified by their original index. Empty and whitespace candidate texts are
allowed. An empty collection returns no results and zero usage after validating the
request, cancellation, and client state, without tokenization or scoring.

## Execution limits and throughput

`LLamaModelOptions.Operations` configures discovery; `LLamaRerankingOptions`
configures an individual client's execution:

| Execution option | Default and validation |
|---|---|
| `ContextSize` | `null` uses the advertised model context; explicit values must be positive and no larger than that ceiling |
| `GpuLayerCount` | `-1` offloads all layers, `0` selects CPU, positive values select a layer count; less than -1 is invalid |
| `BatchSize` | `null` independently resolves to 512; explicit logical batch size must be positive |
| `MicroBatchSize` | `null` independently resolves to 512; explicit physical batch size must be positive and no larger than the resolved logical batch |

For example, setting only `BatchSize = 64` leaves `MicroBatchSize = 512` and throws
`ArgumentOutOfRangeException` before native loading. Set both sizes to 64 or use
64/16. The Qwen backend fixes causal rank pooling, FP32 KV caches, and disabled
flash attention to preserve full-prompt/chunked score equivalence. FP32 KV caches
increase memory use; choose a context size that fits available memory.

Every fully formatted query/document pair must fit the effective requested/native
context limit. All pairs are prepared and checked before scoring begins. An oversized
pair throws `ArgumentException` with parameter `documents`, its original index,
actual prepared token count, and context limit. Instructions and template overhead
consume context, so the limit is not simply the candidate's text length.

Causal Qwen evaluation can split a complete prompt across logical batches while
retaining KV state. This permits prompts longer than `BatchSize` within context;
it does not split or truncate document content. Embedding generators have a separate
[single-batch input limit](embeddings.md#local-discovery-and-execution-options).
Automatic truncation, document chunking, multimodal candidates, multi-pair batching,
shared weight pools, streaming scores, and retrieval/storage integration are outside
the current reranking implementation.

One client evaluates pairs sequentially on one native context and serializes concurrent
requests, including preparation and tokenization. Work scales with all candidate pairs,
even when requesting a small top N. No throughput benchmark is published.

## Services, cancellation, and ownership

Use typed service discovery with `using Simulacrum.AI.Core.Extensions;`:

```csharp
RerankerMetadata metadata = reranker.GetRequiredService<RerankerMetadata>();
ModelInfo? configuredModel = reranker.GetService(typeof(ModelInfo)) as ModelInfo;
Console.WriteLine($"{metadata.ProviderName}: {configuredModel?.Id ?? metadata.DefaultModelId}");
```

The local client returns itself for compatible types (including `IReranker`), the
configured descriptor for `ModelInfo`, and metadata with
provider name `LLama`, null provider URI, and the model ID. Unknown types and non-null
keys return null; null service types throw `ArgumentNullException`. A required missing
service throws `InvalidOperationException`. Mutable native contexts are not exposed.

The caller owns each reranker, which owns its weights and context. Disposing the provider
leaves previously created chat clients, embedding generators, and rerankers usable;
dispose each client independently. Normal dependency injection registration of
`IReranker` can let the container own its lifetime.

Cancellation is checked while waiting, preparing, and between native chunks and pairs.
An already-running native call is awaited before cleanup, so cancellation latency can
include the remaining duration of that call. Failures and cancellation return no partial
response. Native memory is reset before the gate is released; reset failure faults the
client and requires replacement without masking an earlier request exception.
Disposal is idempotent, marks the client disposed before waiting for active work, and
then releases context and weights. Queued and subsequent requests observe
`ObjectDisposedException` once disposal starts.

## Fresh package acceptance

The [package consumer checks](packages.md#verifying-packages) compile this guide's
usage example and exercise reranking API signatures and services, recompiled source
provider defaults, repeated metadata-only Qwen discovery, and validation
before native initialization. For opt-in scoring on the pinned GGUF, see the
[native test guide](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md#native-tests).
