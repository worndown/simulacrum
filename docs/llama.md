# Local LLama provider

The local provider uses GGUF models through LLamaSharp and supports text, image,
PDF, and function-calling requests through `IChatClient`, including streaming and
conversation continuation.

## Setup

Install `Simulacrum.AI` and supply your model GGUF files separately. The package
includes a CUDA13 backend for Windows/Linux x64; compatible drivers and sufficient
GPU memory are required. Other hardware needs a matching LLamaSharp backend, such
as `LLamaSharp.Backend.Cpu`. Use the same backend version as the package's LLamaSharp
dependency. Image/PDF processing includes native assets for Windows, Linux, and macOS.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateLLamaProvider(new()
{
    ModelsDirectoryPath = @"E:\Models",
    ModelOverrides = new Dictionary<string, LLamaModelOptions>
    {
        [@"qwen\model.gguf"] = new() { ProjectorPath = @"qwen\mmproj-F16.gguf" }
    },
    Input = new() { PdfMode = PdfMode.Auto }
});
IModelInfo model = provider.SupportedModels.Single(m => m.Id == "model");
using IChatClient client = provider.GetChatClient(model, contextSize: 8192, gpuLayerCount: -1);
ChatResponse response = await client.GetResponseAsync([new(ChatRole.User, "Hello.")]);
Console.WriteLine(response.Text);
```

A null `ModelsDirectoryPath` uses `LLAMA_MODELS_PATH`.
`CreateProvider(Provider.LLama)` and `CreateProvider(Provider.LLama, modelsDirectoryPath)` are also supported.
`gpuLayerCount` selects full offloading (`-1`, the default), CPU loading (`0`), or
a positive number of layers. Without an explicit context size, the client uses the model's reported capacity; choose a size that fits your hardware.

## Chat console sample

From the repository root, configure and run the existing Chat sample:

```powershell
dotnet run --project src/Samples/Chat -- config --provider llama --models-path 'E:\Models' --model 'Qwen3.5-4B-Q4_K_M' --context-size 8192 --gpu-layers -1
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

## Model discovery and caching

`SupportedModels` and `SupportedEmbeddingModels` are initialized during provider creation from a valid disk snapshot
or a recursive scan of the configured directory. Discovery reads GGUF metadata without
loading native libraries or weights. Classification excludes projectors, rank-pooling
models, and incomplete embedding candidates from both catalogs and puts identified embedding models
only in `SupportedEmbeddingModels`.
IDs are filenames without `.gguf`; names and quantization labels come from metadata.
Publisher comes from `general.organization`, then `general.base_model.0.organization`,
otherwise `ModelPublishers.Unknown`.
Malformed or unsupported files are skipped. Use `Properties["path"]` to distinguish
models with duplicate IDs. The configured directory must exist even when using a cache;
a scan with no GGUF files throws.

Snapshots use the [shared catalog cache](packages.md#catalog-caching), scoped to the model directory, overrides, and input options. File presence, casing, size, or timestamp changes in models, sidecars, and configured projectors trigger rediscovery at provider creation. IDs preserve filename casing. The cache contains metadata, not weights or runtime-verified capabilities, and does not watch files during use. Call `await provider.RefreshModelsAsync()` to rescan; client creation separately loads weights and verifies capabilities.

## Embedding models

Embedding discovery reads GGUF architecture, context length, `embedding_length`,
`embedding_length_out`, `pooling_type`, `general.name`, and `general.basename` metadata.
Any architecture, including decoder embeddings such as Qwen3-Embedding (`qwen3`)
and Nemotron-3-Embed (`mistral3`), automatically enters the embedding catalog with
positive context length, known positive dimensions, and sequence pooling:

| `<arch>.pooling_type` | Automatic classification |
|---|---|
| `1` (mean), `2` (CLS), `3` (last) | Embeddings with valid dimensions; otherwise excluded |
| `4` (rank) | Excluded |
| Malformed, overflowing, negative, array-valued, or unknown | Excluded |
| Absent or `0` (no pooling) | Chat fallback unless an encoder architecture or embedding name hint applies |

The recognized encoders are `bert`, `nomic-bert`, and `jina-bert-v2`. Name hints
match the complete tokens `embed`, `embedding`, or `embeddings`, ignoring case,
in `general.name`, `general.basename`, or the filename without its extension.
Non-letter/digit characters delimit tokens; incidental substrings such as `embedded`
do not match. Parent directories and base-model names do not supply hints. Encoders
and name-hinted files without sequence pooling stay out of both catalogs until an
operation override is supplied. Missing architecture or nonpositive context length
also excludes automatic candidates. Hidden width alone does not classify embeddings;
neither `attention.causal` nor a chat template changes the pooling decision.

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

using IAIProvider embeddings = AIProviderFactory.Default.CreateLLamaProvider(new()
{
    ModelsDirectoryPath = @"E:\Models",
    ModelOverrides = new Dictionary<string, LLamaModelOptions>
    {
        [@"embed\model.gguf"] = new()
        {
            Operations = ModelOperations.Embeddings,
            EmbeddingDimensions = 768
        }
    }
});
foreach (IEmbeddingModelInfo model in embeddings.SupportedEmbeddingModels)
{
    Console.WriteLine($"{model.Properties!["path"]}: {model.DefaultDimensions} dimensions");
}
```

Non-null programmatic fields override sidecar fields independently. Operation values
must be `None`, `Chat`, or `Embeddings`; sidecars require string enum names. `None`
excludes the file. Combined flags, reranking, nonpositive dimension overrides, and
overrides targeting unreadable or projector files fail with the affected path
identified. Rank-pooling models are excluded; explicitly configuring them for chat
or embeddings also fails. Explicit embedding configuration requires a GGUF
architecture, positive context length, and known positive dimensions.

Dimensions resolve from `EmbeddingDimensions`, then a declared
`<arch>.embedding_length_out`, then `<arch>.embedding_length`. An invalid declared
output width never silently falls back to hidden width. A dimension override by
itself does not change operation classification. Remaining eligible files retain
the positive-context chat fallback; native chat creation verifies decoder compatibility.
Classification precedes chat tool/profile/projector settings, and automatic projector
pairing counts only eligible chat models.

An embedding-only directory has an empty chat catalog. Embedding descriptors retain
`Properties["arch"]`, `Properties["path"]`, resolved `LLamaModelOptions` in
`Properties["llama.options"]`, and the retained architecture-specific metadata in
read-only properties. Local dimension reduction defaults to false. Chat capability
updates preserve the embedding collection, and previous catalog snapshots remain unchanged.

The local metadata snapshot is version 4 inside the existing version-1 cache envelope.
Older snapshots, including version 3 with pooled decoders resolved as chat, trigger
rediscovery even when files are unchanged. Valid version-4 warm loading restores both
catalogs without reading GGUF or sidecar contents; operation/dimension overrides
participate in cache scope identity. Failed refreshes preserve the previous cache
and both catalogs.

LLaMA embedding generators require discovered metadata, including the model path.
Both metadata overloads load
weights and produce one normalized sequence vector per input. `LLamaEmbeddingOptions`
configures context, GPU layers, and batch sizes. Invalid options and unequal resolved
batch sizes fail before native initialization.
Null context uses the model context length; null batch sizes independently retain
the SDK defaults, currently 512 each. Pooling and attention use model/native defaults,
with both `ModelParams` settings left unset. Native initialization resolves effective
pooling, including when its metadata is missing; the application supplies no fallback.
A temporary live context requires effective pooling to be Mean, CLS, or Last;
per-token, rank, unspecified, and unknown results throw `NotSupportedException`.
LLamaSharp unconditionally L2-normalizes output, and the generator adds no normalization pass.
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
requires exactly one eligible text model and one vision projector in the same directory.
Ambiguous directories need an explicit projector path. `EnableVision = false` prevents
projector loading. Missing or incompatible configured projectors fail during client creation.

`Properties["llama.capabilities"]` contains an immutable `LLamaCapabilityReport` with
provider availability, model support evidence, verification status, and evidence sources.
Discovery reports inferred support. Client creation verifies the loaded model/projector
and exposes effective snapshots through `GetService(typeof(IModelInfo))` and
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
