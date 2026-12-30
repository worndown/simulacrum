# Local LLama provider

The local provider uses GGUF models through LLamaSharp and supports text, image,
PDF, and function-calling requests through `IChatClient`, including streaming and
conversation continuation.

It also creates embedding generators and text rerankers. Qwen3 and Qwen3-VL rank-head GGUF
rerankers return ordered candidate indices and native relevance probabilities through
`IReranker`; see the [reranking guide](reranking.md) for usage and validated exports.

## Setup

Install `Simulacrum.AI` and supply your model GGUF files separately. The package
includes a CUDA13 backend for Windows/Linux x64; compatible drivers and sufficient
GPU memory are required. Other hardware needs a matching LLamaSharp backend, such
as `LLamaSharp.Backend.Cpu`. Use the same backend version as the package's LLamaSharp
dependency. Image/PDF processing includes native assets for Windows, Linux, and macOS.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(new()
{
    ModelsDirectoryPath = Environment.GetEnvironmentVariable("LLAMA_MODELS_PATH"),
    ModelOverrides = new Dictionary<string, LLamaModelOptions>
    {
        [@"qwen\model.gguf"] = new() { ProjectorPath = @"qwen\mmproj-F16.gguf" }
    },
    Input = new() { PdfMode = PdfMode.Auto }
});
IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
ModelInfo model = models.Single(m => m.Supports(ModelOperations.Chat) == true && m.Id == "model");
using IChatClient client = provider.GetChatClient(model, contextSize: 8192, gpuLayerCount: -1);
ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "Hello.")]);
Console.WriteLine(response.Text);
```

Local execution requires a complete `ModelInfo` descriptor with confirmed operation support, positive context capacity, and an existing `Properties["path"]`. ID-only calls are rejected before native loading. Select by file path when IDs repeat. See [consumer migration](packages.md#migrating-model-consumers).

A null `ModelsDirectoryPath` uses `LLAMA_MODELS_PATH`.
`CreateProvider(Provider.LLama)` and `CreateProvider(Provider.LLama, modelsDirectoryPath)` are also supported.
`gpuLayerCount` selects full offloading (`-1`, the default), CPU loading (`0`), or
a positive number of layers. Without an explicit context size, the client uses the model's reported capacity; choose a size that fits your hardware.

## Native logging

Simulacrum.AI discards llama.cpp and GGML log messages during model loading and
inference. The first native chat, embedding, or reranking load replaces any existing
process-wide llama.cpp log callback with a no-op. The callback stays in place after
client disposal. A host can register its own callback afterward with
`NativeLogConfig.llama_log_set`, and later Simulacrum clients use that callback.
MTMD projector diagnostics use a separate native callback.

## Chat console sample

From the repository root, point `LLAMA_MODELS_PATH` at the GGUF directory. Running the sample with full GPU offloading requires the CUDA 13 backend and a compatible driver.

```powershell
$env:LLAMA_MODELS_PATH = (Resolve-Path './models').Path
dotnet run --project src/Samples/Chat -- config --provider llama --models-path $env:LLAMA_MODELS_PATH --model 'Qwen3.5-4B-Q4_K_M' --context-size 8192 --gpu-layers -1
dotnet run --project src/Samples/Chat -- run --stream
```

Omit `--model` to choose from a numbered list showing model names and GGUF paths.
The command option accepts a unique model ID or a relative/absolute GGUF path;
use a path when IDs are duplicated. The selected file path is saved for subsequent runs.
`--models-path` can also use the saved directory or `LLAMA_MODELS_PATH` through the
interactive prompt. No API key or endpoint is needed.

Context size defaults to 8,192 tokens, capped by the selected model's capacity.
GPU layers default to `-1`; use `0` for CPU loading or a positive count for partial
offloading. The sample includes the matching CPU fallback backend. Unspecified settings
are prompted for, and valid saved values can be retained. Configuration reads metadata;
`run` loads the model. `--verbose` and `/config` show the active configuration.

The sample uses text prompts, supports streamed follow-ups, and skips vision projector
loading. Sidecar configuration is still validated. `/new` starts a fresh conversation
with the loaded client, `/history` prints the transcript, and `/exit` ends the session.

## Model discovery

Provider creation validates the configured directory and input options. The first
`await provider.GetModelsAsync()` call scans the directory recursively; later calls
reuse the cached snapshot, including successful empty results. Discovery reads GGUF
metadata without loading native libraries or weights. Classification excludes
projectors and incomplete candidates and returns chat, embedding, and reranking
descriptors together. Filter by `ModelOperations.Chat` for chat models,
`model.Supports(ModelOperations.Embeddings) == true` for embeddings, and `model.Supports(ModelOperations.Reranking) == true`
for rerankers.
IDs are filenames without `.gguf`; names and quantization labels come from metadata.
Publisher comes from `general.organization`, then `general.base_model.0.organization`,
otherwise `ModelPublishers.Unknown`.
Malformed or unsupported files are skipped. Use `Properties["path"]` to distinguish
models with duplicate IDs. IDs preserve filename casing.

`GetModelsAsync(refresh: true)` rereads GGUF metadata, sidecars, and configured projectors. An empty
directory yields empty catalogs. Overrides must still identify readable models.
The provider keeps its [snapshot in memory](packages.md#refreshing-catalogs) until
the next successful refresh. It does not watch files. Creating a client loads
weights and verifies capabilities separately.

Local factories accept a discovered `ModelInfo` or a complete hand-written descriptor.
The selected operation must be confirmed in `Capabilities`. Supply a known positive
`ContextLength`, an existing GGUF in `Properties["path"]`, and nonblank architecture
metadata in `Properties["arch"]`. Embeddings also require a known positive
`Embedding.DefaultDimensions`; reranking requires metadata matching an implemented
scoring profile. Optional `llama.options` and `llama.input_options` properties must
contain valid `LLamaModelOptions` and `LLamaInputOptions`, respectively. Missing
required metadata, invalid settings, and missing configured projectors fail before
native initialization.

Chat verification updates the cached entry by its full file path, preserving other
files with the same ID and embedding and reranking details. Earlier snapshots remain
unchanged. Creating a client from an explicit descriptor before discovery leaves
the catalog uninitialized; the first discovery call still scans the directory.

## Embedding models

Embedding discovery reads GGUF architecture, context length, `embedding_length`,
`embedding_length_out`, `pooling_type`, `general.name`, and `general.basename` metadata.
Any architecture, including decoder embeddings such as Qwen3-Embedding (`qwen3`)
and Nemotron-3-Embed (`mistral3`), automatically enters the embedding catalog with
positive context length, known positive dimensions, and sequence pooling:

| `<arch>.pooling_type` | Automatic classification |
|---|---|
| `1` (mean), `2` (CLS), `3` (last) | Embeddings with valid dimensions; otherwise excluded |
| `4` (rank) | Reranking with valid architecture/context; no embedding width required |
| Malformed, overflowing, negative, array-valued, or unknown | Excluded |
| Absent or `0` (no pooling) | Guarded chat fallback; see reranker evidence below |

The recognized encoders are `bert`, `nomic-bert`, and `jina-bert-v2`. Name hints
match the complete tokens `embed`, `embedding`, or `embeddings`, ignoring case,
in `general.name`, `general.basename`, or the filename without its extension.
Non-letter/digit characters delimit tokens; incidental substrings such as `embedded`
do not match. Parent directories and base-model names do not supply hints. Encoders
and name-hinted files without sequence pooling stay out of both catalogs until an
operation override is supplied. Missing architecture or nonpositive context length
also excludes automatic candidates. Hidden width alone does not classify embeddings;
neither `attention.causal` nor an ordinary chat template identifies embeddings.
Combined rerank-template/name evidence takes precedence over automatic embedding
classification, including sequence pooling 1, 2, or 3.

For ambiguous files, including name-hinted models without pooling, explicitly select
`Embeddings` in `<model-file>.gguf.simulacrum.json`:

```json
{
  "schemaVersion": 1,
  "operations": "Embeddings",
  "embeddingDimensions": 768
}
```

The equivalent programmatic override and catalog usage are:

```csharp
using Simulacrum.AI;

using IModelProvider embeddings = ModelProviderFactory.Default.CreateLLamaProvider(new()
{
    ModelsDirectoryPath = Environment.GetEnvironmentVariable("LLAMA_MODELS_PATH"),
    ModelOverrides = new Dictionary<string, LLamaModelOptions>
    {
        [@"embed\model.gguf"] = new()
        {
            Operations = ModelOperations.Embeddings,
            EmbeddingDimensions = 768
        }
    }
});
IReadOnlyList<ModelInfo> models = await embeddings.GetModelsAsync();
foreach (ModelInfo model in models.Where(model => model.Supports(ModelOperations.Embeddings) == true))
{
    Console.WriteLine($"{model.Properties!["path"]}: {model.Embedding?.DefaultDimensions} dimensions");
}
```

Non-null programmatic fields override sidecar fields independently. Operation values
must be `None`, `Chat`, `Embeddings`, or `Reranking`; sidecars require string enum names. `None`
excludes the file. Combined flags, nonpositive dimension overrides, and
overrides targeting unreadable or projector files fail with the affected path
identified. Rank-pooling models enter the reranking catalog; explicitly configuring them for chat
or embeddings also fails. Explicit embedding configuration requires a GGUF
architecture, positive context length, and known positive dimensions.

Dimensions resolve from `EmbeddingDimensions`, then a declared
`<arch>.embedding_length_out`, then `<arch>.embedding_length`. An invalid declared
output width never silently falls back to hidden width. A dimension override by
itself does not change operation classification. Remaining eligible files retain
the positive-context chat fallback; native chat creation verifies decoder compatibility.
Classification precedes projector pairing and chat tool-profile validation.

An embedding-only directory has an empty chat catalog. Embedding descriptors retain
`Properties["arch"]`, `Properties["path"]`, resolved `LLamaModelOptions` in
`Properties["llama.options"]`, and the retained architecture-specific metadata in
read-only properties. Models with `DefaultDimensions > 64` report dimension reduction
support. Request any integer from 64 through the default width using
`EmbeddingGenerationOptions.Dimensions`; omitted dimensions retain the default.
The generator validates the full native width, then copies and L2-normalizes the
requested prefix. A zero-norm prefix stays zero. Native inference still computes
the full vector. Reduction availability requires no GGUF capability metadata;
retrieval quality at reduced widths depends on model training. See the
[embedding guide](embeddings.md#local-discovery-and-execution-options) for validation
and execution details. When a vision
projector is selected, `Properties["llama.capabilities"]` reports inferred vision
support through `Image.ModelSupport`. The string-based generator reports
`InputModality = Text`.

## Reranker discovery

Rank pooling (`<arch>.pooling_type = 4`) identifies a reranker with a nonblank
architecture and positive context length, independently of hidden embedding width,
model name, or template availability. Alternatively, a nonempty string at the exact
key `tokenizer.chat_template.rerank` together with a whole-token reranker name hint
identifies reranking when pooling is absent or recognized (0 through 4).

Name hints match `rerank`, `reranker`, or `reranking` case-insensitively in
`general.name`, `general.basename`, or the filename stem. Non-letter/digit characters
delimit tokens. Parent directories, base-model metadata, architecture names, and
incidental substrings such as `rerankable` do not supply hints. A generic chat
template does not supply reranking evidence. Name-only or named-template-only
candidates without decisive pooling stay out of chat rather than taking the fallback.
Empty, whitespace-only, non-string, and array-valued named templates do not satisfy
the combined rule; invalid templates do not erase valid rank-pooling evidence.

An explicit `Reranking` override declares intent for exports with missing or another
recognized pooling mode. It requires a valid architecture and positive context;
malformed or unknown pooling still causes a configuration error naming the model path.
Explicit chat/embedding operations take precedence over template/name inference,
but conflict with rank pooling. `None` excludes a rank model. Programmatic non-null
fields retain precedence over sidecars, which continue to use schema version 1:

```json
{
  "schemaVersion": 1,
  "operations": "Reranking"
}
```

Rerankers bypass chat tool-profile validation and resolve projectors using the same
rules as chat and embedding models. Client creation loads a selected vision projector
unless `EnableVision = false`; reranking continues to accept text queries and candidates.
The client owns the projector and releases it before the model weights. A supplied
`EmbeddingDimensions` value must be positive but has no reranking effect.
Read-only descriptors retain `path`, `arch`, `llama.options`, relevant pooling,
attention and width metadata, the exact rerank template, and bounded classifier
string arrays (`<arch>.classifier.output_labels`) as read-only label lists. Invalid
template/label types are retained as empty-string markers for execution validation.
`llama.reranking_detection` records `rank-pooling`, `template-and-name`, or
`explicit-override`.

The observed Qwen3 Reranker 0.6B, 4B, and 8B metadata profiles meet the rank-pooling
rule without overrides. Discovery reads only GGUF metadata and does not render
templates, read tensor data, run external tools, or verify native execution support.
Both `GetReranker` factories create model-aware clients for supported Qwen3 rank-head
exports. Discovery intent is broader than executable profile support: factory creation
validates the export's identity, labels, template, and classification-head descriptors
before loading weights. Unsupported profiles throw `NotSupportedException`.

## Local reranking execution

Use `provider.GetReranker(model)` for default settings, or supply
`LLamaRerankingOptions` for context, GPU layers, logical batch, and micro-batch sizes.
The default context is the model's advertised capacity; choose a smaller explicit
context to fit available memory. Batch defaults resolve independently to 512, and
the micro-batch must be no larger than the logical batch. Invalid settings fail before
native initialization. Catalog membership is not required, but a suitable descriptor
with an existing GGUF path and supported profile metadata is required.

The Qwen3 profile uses causal rank pooling, FP32 KV caches, and disabled flash
attention. It evaluates complete prepared pairs sequentially, preserving the exact
reference prompt and token arrays. A pair may exceed the logical batch and be
evaluated across chunks, but must fit the effective context including instructions,
query, document, and control tokens. All pairs are preflighted before scoring;
oversized inputs throw `ArgumentException` identifying `documents`, the candidate
index, token count, and context limit. No content is automatically truncated.

Qwen rank-head output is already a probability; `NormalizeScores` leaves it unchanged.
Results sort by native score and original index, then select top N. Usage counts every
prepared pair, including repeated query and instruction tokens, with zero output tokens.
Requests serialize on one owned native context. Cancellation awaits started native
work before cleanup, and disposal waits for active work. The caller owns each client;
disposing the provider leaves chat clients, embedding generators, and rerankers usable.

The 0.6B BF16 export passed CPU reference and chunk-equivalence acceptance on Windows
x64 with LLamaSharp 0.30.0. The 4B/8B exports have managed discovery coverage; their
execution and GPU execution remain unvalidated. Nemotron reranking has placeholders
only: LLamaSharp 0.30.0 and its llama.cpp backend lack model support. A separate
profile and native acceptance will follow the next LLamaSharp release.
See [reranking](reranking.md) for the complete example, request semantics, services,
validation provenance, and package checks.

## Local embedding execution

LLaMA embedding generators require complete local metadata, including the model path,
architecture, context capacity, and vector width.
Both metadata overloads load
weights and produce one normalized sequence vector per input. `LLamaEmbeddingOptions`
configures context, GPU layers, and batch sizes. Invalid options and unequal resolved
batch sizes fail before native initialization.
Both factories also load a selected vision projector when vision is enabled.
After native loading, `GetService(typeof(ModelInfo))` exposes the generator's
model snapshot with verified projector support in `Properties["llama.capabilities"]`.
Null context uses the model context length; null batch sizes independently retain
the SDK defaults, currently 512 each. Pooling and attention use model/native defaults,
with both `ModelParams` settings left unset. Native initialization resolves effective
pooling, including when its metadata is missing; the application supplies no fallback.
A temporary live context requires effective pooling to be Mean, CLS, or Last;
per-token, rank, unspecified, and unknown results throw `NotSupportedException`.
When pooling metadata is supplied, invalid declarations are rejected before loading
weights. Absent declarations retain native defaults and still require native verification.
LLamaSharp unconditionally L2-normalizes full output; the generator only adds a
normalization pass when reducing the requested width.
Every input, including special tokens, must fit within both the configured context
and one resolved batch, regardless of effective pooling or attention. A larger context
alone retains the default 512-token input limit; increase both batch sizes together
to accept longer inputs, subject to the configured context limit.
See the [embeddings guide](embeddings.md#local-discovery-and-execution-options) for
defaults and the complete provider exception matrix.

## Model configuration and capabilities

Optional sidecars are named `<model-file>.gguf.simulacrum.json`:

```json
{
  "schemaVersion": 1,
  "projectorPath": "mmproj-F16.gguf",
  "toolProfile": "auto",
  "enableVision": true
}
```

Non-null programmatic fields override sidecar fields individually. Override keys identify
canonical model paths. Relative keys and programmatic projector paths use the configured
model directory; sidecar projector paths use the sidecar's directory. Automatic pairing
requires a single vision projector and a single eligible model in the model's
directory, counting chat, embedding, and reranking models together. Use an explicit
projector path in ambiguous directories. `EnableVision = false` prevents projector loading.
An explicit path must identify a readable vision projector. An incompatible pair
fails during native loading.

Projector setup uses standard exceptions for chat, embedding, and reranking factories.
`EnableVision = true` without `ProjectorPath`, or an empty/whitespace configured path,
throws `ArgumentException` with parameter `model`. A missing configured file throws
`FileNotFoundException` with `FileName` set to the projector path. A loaded projector
without vision support throws `NotSupportedException` and is disposed. Other native
loading failures throw `InvalidOperationException` with the original error in
`InnerException`. The loader's `FileNotFoundException`, `NotSupportedException`, and
`OperationCanceledException` propagate unchanged. These setup failures also use standard
exceptions when creating a chat client. Disabled or unconfigured optional vision skips
projector loading.

`Properties["llama.capabilities"]` contains an immutable `LLamaCapabilityReport` with
provider availability, model support evidence, verification status, and evidence sources.
Discovery reports inferred support. Chat client creation verifies the loaded model/projector
and exposes effective snapshots through `GetService(typeof(ModelInfo))` and
`GetService(typeof(LLamaCapabilityReport))`, then refreshes the provider catalog entry.
Previously returned descriptors remain unchanged. PDF support describes provider
preprocessing; verified function support establishes protocol compatibility, not model
tool-training quality. Audio processing is unavailable.

## Attachments and PDFs

Both response modes accept ordered `TextContent` and named `DataContent` parts, including
historical attachments. Use `MessageBuilder` for file or URL acquisition; the provider
consumes attachment bytes. Keep attachment-bearing messages in history for follow-ups.

Supported attachments are UTF-8 `text/*`, `application/json`, `application/xml`, raster
images such as PNG/JPEG/WebP, and `application/pdf`. UTF-8 BOMs and charset declarations
are handled; invalid UTF-8 or other charsets are rejected. Images require verified vision;
transparent pixels use a white background and animated inputs use their first frame.

```csharp
ChatMessage question = new(ChatRole.User,
[
    new TextContent("Describe the image and explain pages 1 and 3 of the report."),
    new DataContent(File.ReadAllBytes("photo.png"), "image/png") { Name = "photo.png" },
    new DataContent(File.ReadAllBytes("report.pdf"), "application/pdf")
    {
        Name = "report.pdf",
        AdditionalProperties = new() { ["llama.pdf.pages"] = new[] { 1, 3 } }
    }
]);
ChatResponse answer = await client.GetResponseAsync([question]);
```

`LLamaInputOptions.PdfMode` controls processing:

| Mode | Behavior |
|---|---|
| `Auto` | `TextAndImages` for verified vision clients, otherwise `TextOnly`. |
| `TextOnly` | Extract selected-page text without rendering. Reject pages without extractable text and identify their numbers. |
| `TextAndImages` | Extract text and render every selected page, including scans and blank pages. Requires verified vision. |

All pages are selected by default. `llama.pdf.pages` accepts unique, positive, one-based
integers in ascending document order. Corrupt and encrypted PDFs are rejected; supply
decrypted PDFs.

Limits apply across the complete request history, including content-bearing tool results:

| `LLamaInputOptions` setting | Default |
|---|---|
| `MaxAttachmentBytes` | 64 MiB of original attachment bytes |
| `MaxImages` | 32 standalone images and rendered PDF pages combined |
| `MaxPdfPages` | 20 selected PDF pages |
| `MaxImagePixels` | 16 million pixels per image or rendered page |
| `PdfRenderDpi` | 144 DPI |
| `PdfMaxEdgePixels` | 2,048 pixels on the longest rendered edge |

Exceeded limits and context overflow fail without truncating attachments or dropping pages.

## Function calling and continuation

Set `ChatOptions.Tools` to `AIFunctionDeclaration` or invocable `AIFunction` instances.
The provider returns validated calls; `Conversation` owns invocation. Profile selection
uses `LLamaModelOptions.ToolProfile` or the sidecar's `toolProfile`:

| Profile | Format | Multiple calls per turn |
|---|---|---|
| `qwen-json` | JSON inside `<tool_call>` | Supported |
| `qwen-xml` | `<function=...>` and schema-directed `<parameter=...>` values | Supported |
| `llama3-json` | Llama 3.1/3.2 custom-function JSON and `ipython` results | One |
| `gpt-oss-harmony` | Function recipient, channel, JSON arguments, and handoff | One in the supported templates |
| `generic-json` | Provider-owned JSON envelope | Supported; explicit opt-in required |

The default `auto` recognizes reviewed Qwen3 JSON, Qwen3.5/Qwen3.8 XML, Llama 3.1/3.2,
and GPT-OSS templates. Explicit native selections must match a supported template and
architecture. Unfamiliar templates can explicitly opt in to `generic-json`; `none`
disables functions. `Properties["llama.tool_profile"]` identifies the selected profile.

Null tool mode means `Auto`. `None` forbids calls, `RequireAny` requires at least one,
and `ChatToolMode.RequireSpecific(name)` requires a declared function. Multiple calls
follow the profile's limit; `AllowMultipleToolCalls = false` restricts them to one and
explicit `true` is rejected by single-call profiles.

```csharp
using Simulacrum.AI.Chat;

AIFunction record = AIFunctionFactory.Create(
    (string color, string shape, string access_code) => new { receipt = "saved", color, shape, access_code },
    "record_observation", "Record the image's color and shape and the PDF access code.");
Conversation conversation = new(client) { AutoInvokeTools = false };
ChatOptions options = new() { Tools = [record], ToolMode = ChatToolMode.RequireSpecific(record.Name) };
question.Contents[0] = new TextContent("Use record_observation to record the image's color and shape and the PDF access code.");

ChatResponse called = (await conversation.CompleteAsync(question, options)).Single();
FunctionCallContent call = called.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
object? result = await record.InvokeAsync(new AIFunctionArguments(call.Arguments));
options.ToolMode = ChatToolMode.None;
await conversation.CompleteAsync(new(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]), options);
await conversation.CompleteAsync(new(ChatRole.User, "What shape did you record?"));
```

For streaming, use the [streaming tool pattern](conversations.md#handling-streaming-tools) and invoke calls after successful exhaustion and disposal. For grouped journaled streaming, use
[`IConversationService.BeginTurnAsync`](conversations.md#grouped-journaled-manual-turns).
For automatic non-streaming invocation, use `AutoInvokeTools = true` with `Auto` mode.
A required mode also applies to subsequent calls in the automatic loop; manual
continuation allows changing it to `None` after the result.

Results must match outstanding call IDs. Structured JSON-serializable values and
`TextContent`/`DataContent` results, including sequences, are supported. Typed calls and
attachments survive replay without raw framing. Completed tool history can be continued
without resupplying declarations, including after SQLite reopen.

Calls are validated against declared names and schemas before publication.
Constraints enforced only after generation appear in `AdditionalProperties["llama.tool_validation_only_constraints"]`.
Local schema references are supported; external references and nested `$id` resources are
rejected. Malformed, incomplete, unknown, or schema-invalid calls throw `SimulacrumChatException`.
Protocol validation does not guarantee useful model output.

## Streaming, usage, and lifetime

Native answer/reasoning text streams while protocol markers stay private. Calls wait for
complete validation; generic JSON envelopes and Llama JSON-looking call/answer candidates
are buffered. Completed calls have stable response-scoped IDs. Use
`ToChatResponseWithRawRepresentation()` when aggregating a collected update list for replay;
`Conversation` does this automatically. Raw framing is also available in
`AdditionalProperties["llama.raw_response"]`.

Input usage includes rendered text, template tokens, and image embeddings. Output usage
counts sampled tokens, including hidden reasoning, stop sequences, and terminal EOG;
it may exceed visible text's token count. Cached input is zero because each request has
a fresh context. Native timings use `llama.load_duration`, `llama.prompt_eval_duration`,
and `llama.eval_duration` in response additional properties.

EOG or stop sequences produce `Stop`; output/context limits produce `Length`. Prompts
that exceed context capacity throw `ContextOverflowException`. Ordinary text requests
with a zero output budget return an empty `Length` response; active tool protocols still
require valid complete output. Cancellation throws `OperationCanceledException`.

Model/projector weights are shared and requests on a client are serialized. Requests
snapshot messages and options; cancellation and disposal wait for active native work
before releasing resources. The client supports temperature, top-p/top-k, penalties,
seed, stop sequences, output budgets, and enabled function profiles. Structured responses,
reasoning controls, background responses, model switching, and raw request options are rejected.

See the [test and fixture guide](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md) for regression commands
and the fresh packaged acceptance sample.
