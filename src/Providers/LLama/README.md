# Local LLaMA chat

`GetResponseAsync` and `GetStreamingResponseAsync` accept a complete conversation with text, image, and PDF attachments, ending in a user message or correlated function results when function calling is enabled.
Per-request instructions and leading system messages are combined, in that order.
Each request has a fresh context and sampling pipeline; model weights are shared
by the client, along with any configured vision projector. Requests on one client are serialized.

Use `IAIProvider.GetChatClient(modelInfo, contextSize, gpuLayerCount)` to configure
offloading. `-1` offloads all layers, `0` keeps layers on the CPU, and a positive
value selects the number of layers. The existing overload defaults to `-1`.
Backend availability and available memory still determine whether loading works.
MTP layers are not loaded because this client does not use speculative decoding.

## Text attachments

Both response modes accept UTF-8 `DataContent` for `text/*` (including CSV as
`text/csv`), `application/json`, and `application/xml`. MIME matching ignores
case; UTF-8 charset parameters are accepted. For example:

```csharp
ChatMessage message = new(ChatRole.User,
[
    new TextContent("Which city is listed?"),
    new DataContent(Encoding.UTF8.GetBytes("city,country\nSeattle,USA"), "text/csv")
    {
        Name = "cities.csv"
    }
]);
ChatResponse response = await client.GetResponseAsync([message]);
```

Use `MessageBuilder` to acquire file and URL attachments. The provider accepts
the resulting bytes; it does not fetch URLs. Attachments render with readable
opening/closing name labels at their original position among the message parts.
Multiple attachments and historical attachments are supported. Names containing
control characters are quoted and escaped in the labels.

One leading UTF-8 BOM is removed. Invalid UTF-8 and non-UTF-8 charset declarations
fail clearly; empty attachments keep their labels. `LLamaInputOptions.MaxAttachmentBytes`
limits the total original attachment bytes across the complete request history,
defaulting to 64 MiB. Attachments exceeding that limit or the model context are
rejected without truncation.

Messages, attachment content/names, replay framing, and options are snapshotted
before queuing generation or returning a stream. Text-only raw replay retains
its existing precedence; attachments render from their typed content even when
raw framing is present. Imported assistant reasoning without raw framing retains
the existing behavior and is omitted from the text template.

## Image attachments

Configure a matching projector through `LLamaModelOptions.ProjectorPath`, a sidecar,
or the unique sibling pairing described below. Client creation loads the pair and
checks `MtmdWeights.SupportsVision`; an incompatible or missing projector fails with
its path and pairing guidance. `EnableVision = false` keeps the client text-only.

Pass image bytes through `DataContent`, for example:

```csharp
ChatMessage message = new(ChatRole.User,
[
    new TextContent("Describe this image."),
    new DataContent(File.ReadAllBytes("photo.png"), "image/png") { Name = "photo.png" }
]);
ChatResponse response = await client.GetResponseAsync([message]);
```

SkiaSharp decodes supported raster formats, including PNG, JPEG, and WebP, into
owned RGB data. Transparent pixels are composited onto white; animated inputs use
the first frame. Multiple images, mixed text/image parts, and historical images
retain their order and names in both response modes. Keep the image-bearing messages
in the history when asking follow-up questions; each request reevaluates its images.
Images require a client with verified vision support.

`MaxImages` defaults to 32 across the complete history; `MaxImagePixels` defaults
to 16 million per image and is checked before decoding allocation. The total 64 MiB
original-byte limit also includes images. Invalid images and exceeded limits fail
without truncation. Audio processing remains unavailable.

Image prompts use explicitly owned MTMD embeddings and native chunk helpers for
preprocessing, non-causal attention, and M-RoPE. Required BOS is evaluated separately
if absent; automatic EOS insertion is disabled. A scoped LLamaSharp 0.30.0 workaround
excludes its UTF-8 string terminator from MTMD's text length, avoiding an unintended
NUL token. It reuses LLamaSharp's selected native library and requires review when
that dependency changes.

## PDF attachments

Pass PDF bytes as `DataContent` with media type `application/pdf`. PdfPig extracts
text, and PDFtoImage/PDFium renders selected pages for vision clients inside the
request pipeline. Page labels, extracted text, and page images retain the attachment's
original position and name, including historical PDFs and follow-up questions.

`LLamaInputOptions.PdfMode` controls preprocessing:

- `Auto` uses `TextAndImages` for a verified vision client and `TextOnly` otherwise.
- `TextOnly` extracts selected-page text without rendering, including on vision clients.
  Selected pages without extractable text are rejected with their page numbers.
- `TextAndImages` extracts text and renders every selected page, including scanned and
  blank pages. It requires a verified vision projector.

All pages are selected by default. To select pages, set `llama.pdf.pages` to a
sequence of unique, positive, one-based integers in ascending document order:

```csharp
DataContent pdf = new(File.ReadAllBytes("report.pdf"), "application/pdf")
{
    Name = "report.pdf",
    AdditionalProperties = new() { ["llama.pdf.pages"] = new[] { 1, 3 } }
};
ChatMessage message = new(ChatRole.User, [new TextContent("Explain this chart."), pdf]);
ChatResponse response = await client.GetResponseAsync([message]);
```

`MaxPdfPages` defaults to 20 selected pages across the complete history. `MaxImages`
defaults to 32 standalone images and rendered PDF pages combined. PDF rendering defaults
to 144 DPI, capped at a 2,048-pixel longest edge (`PdfRenderDpi` / `PdfMaxEdgePixels`);
`MaxImagePixels` also applies before rendering allocation. Original PDF bytes count
toward `MaxAttachmentBytes`. Limits and context overflow reject the request without
dropping pages. Corrupt and encrypted PDFs fail clearly; supply decrypted PDFs.
Streams, PDF documents, bitmaps, page RGB data, and embeddings are disposed on success,
failure, cancellation, and early stream disposal. Rendering requires Windows, Linux,
or macOS and the native assets supplied by PDFtoImage.

## Discovery and configuration

Discovery reads GGUF v2/v3 headers and selected scalar metadata in managed code.
It skips tokenizer arrays and never loads vocabularies, weights, projectors, or
native libraries. Projectors are classified by metadata and excluded from the
chat-model catalog. IDs remain the GGUF filename without its extension; display
names use `general.name` and the metadata weight-format label. Missing optional
names and file types fall back to the filename and `GUESSED`.

Use typed configuration alongside the existing environment-variable and directory
overloads:

```csharp
using IAIProvider provider = AIProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions
{
    ModelsDirectoryPath = @"E:\Models",
    ModelOverrides = new Dictionary<string, LLamaModelOptions>
    {
        [@"qwen\model.gguf"] = new() { ProjectorPath = @"qwen\mmproj-F16.gguf" }
    },
    Input = new LLamaInputOptions { PdfMode = PdfMode.Auto }
});
```

A null `ModelsDirectoryPath` uses `LLAMA_MODELS_PATH`. Optional model sidecars are
named `<model-file>.gguf.simulacrum.json`:

```json
{
  "schemaVersion": 1,
  "projectorPath": "mmproj-F16.gguf",
  "toolProfile": "auto",
  "enableVision": true
}
```

Non-null programmatic fields override sidecar fields individually. Override keys
identify canonical model paths; relative keys and programmatic projector paths
use the configured model directory. Sidecar projector paths use the sidecar's
directory. Projectors outside the discovery directory can be configured explicitly.
Automatic pairing requires exactly one eligible text model and one vision
projector in the same directory. Ambiguous directories retain text discovery and
require an explicit projector path to enable vision. `enableVision: false`
prevents projector loading.

Tool profiles accept `auto`, `none`, `generic-json`, `qwen-json`, `qwen-xml`,
`llama3-json`, and `gpt-oss-harmony`. `auto` selects a reviewed native template;
unrecognized templates remain unavailable for functions. Explicit native selections
must match a reviewed template and architecture. `none` disables functions;
`generic-json` explicitly enables the provider's generic protocol. Audio input remains unavailable.

`Properties["llama.capabilities"]` contains an immutable `LLamaCapabilityReport`.
Each entry separates provider availability (`IsSupported`), model evidence
(`ModelSupport`), native verification, and evidence sources. Discovery evidence
is unverified. Client creation checks the loaded decoder and renders its chat
template, then exposes effective snapshots through
`GetService(typeof(IModelInfo))` and `GetService(typeof(LLamaCapabilityReport))`.
The provider replaces the catalog entry by canonical path; previously returned
lists and descriptors remain unchanged. Discovery advertises inferred image support
only when an enabled vision projector is selected; effective clients advertise it
after native verification. PDF flags describe provider preprocessing; the report
identifies text extraction or text plus rendered pages and distinguishes discovery
inference from the loaded client's effective path. `generic-json` sets `Features.Functions`
and reports provider availability, while model tool-training quality remains unknown
and unverified. Native profiles also set `Features.Functions`; discovery infers protocol
support from the reviewed template, and client creation verifies that the loaded
architecture/template still matches. This verification establishes protocol compatibility;
it does not measure model tool-training quality. Audio flags remain unset.

Metadata reading is bounded to 65,536 entries, 4 KiB keys, 4 MiB retained scalar
strings, 16 MiB total retained metadata, a 256 MiB metadata extent, and 1,048,576
elements per skipped string array. Numeric arrays are skipped by seeking after
checked length validation. Unsupported or malformed GGUF files are skipped;
invalid sidecars and overrides produce configuration errors. Sidecars are limited
to 64 KiB.

## Native function calling

The default `auto` selection recognizes the pinned Qwen3 JSON, Qwen3.5/Qwen3.8 XML,
Llama 3.1/3.2 custom-function JSON, and GPT-OSS Harmony templates. Template checks use
SHA-256 fingerprints with normalized line endings, corroborated by architecture.
Renaming a model does not change selection. An altered or unfamiliar template stays
unadvertised; explicitly select `generic-json` to use the generic fallback.
`Properties["llama.tool_profile"]` identifies the resolved profile when available.

| Profile | Call format | Multiple calls per turn |
|---|---|---|
| `qwen-json` | JSON `name`/`arguments` inside `<tool_call>` | Yes, unless disabled in options |
| `qwen-xml` | `<function=...>` and `<parameter=...>` inside `<tool_call>` | Yes, unless disabled in options |
| `llama3-json` | JSON `name`/`parameters`; `ipython` results | One |
| `gpt-oss-harmony` | `functions.name` recipient, channel, JSON arguments and handoff | One in the pinned template |

Use the same `ChatOptions.Tools`, `FunctionCallContent`, `FunctionResultContent`, and
`Conversation` APIs shown below. Null mode means `Auto`. Native `Auto` leaves answer
and reasoning generation unconstrained, then validates complete tool payloads. `None`
omits declarations and rejects generated calls. Required modes add native framing and
GBNF constraints for declared names and supported argument shapes. Explicit
`AllowMultipleToolCalls = true` fails for the single-call templates; unspecified mode
uses each profile's limit. Replay correlates results by typed call ID and preserves
typed calls, reasoning, and attachments even when raw framing is absent or stale.

Qwen XML conversion follows parameter schemas: numeric-looking strings remain strings;
integers, numbers, booleans, nullable values, objects and arrays retain their JSON types.
Local references and union/enum alternatives guide conversion. The Qwen3.5 template's
`True`/`False`/`None` scalar spelling and Qwen3.8's JSON spelling are both accepted.
Every completed argument object passes the original JSON-schema validator.

Native answer and reasoning text stream during generation while protocol markers remain
private. Tool payloads are buffered until the complete response passes validation, then
each call is published once with a stable response-scoped ID. Llama's unframed JSON-looking
answers also wait for complete parsing because they can represent calls. Generic JSON
envelopes remain buffered in full. Both response modes share complete parsing and original
schema validation; aggregation preserves raw framing, call IDs, usage, and finish reasons.
Conversations without declarations or tool history keep the existing text renderer.

## Generic function calling

Opt in for each model with `LLamaModelOptions.ToolProfile = "generic-json"`, or set
`"toolProfile": "generic-json"` in its sidecar. Requests without declarations or tool
history retain ordinary text generation. Supply `AIFunctionDeclaration` or invocable
`AIFunction` instances through `ChatOptions.Tools`:

```csharp
AIFunction weather = AIFunctionFactory.Create(
    (string city) => new { city, temperature = 18 }, "get_weather");
Conversation conversation = new(client);
IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(
    new ChatMessage(ChatRole.User, "What is the weather in Seattle?"),
    new ChatOptions { Tools = [weather] });
```

The provider snapshots declarations and returns validated `FunctionCallContent`;
it never invokes functions. `Conversation` owns automatic invocation. Set
`AutoInvokeTools = false` to inspect calls and provide `FunctionResultContent`
manually. Streaming conversations always expose calls for manual invocation.
Results must match outstanding prior call IDs; missing, duplicate, and orphaned
results are rejected. Replayed typed calls and attachments take precedence over
raw assistant framing. Completed tool history can be continued without resupplying
its former declarations.

Null tool mode means `Auto`. `None` forbids calls, `RequireAny` requires at least one,
and `ChatToolMode.RequireSpecific(name)` restricts calls to a declared name.
Required-tool existence is checked before generation. Multiple calls are supported
by default; `AllowMultipleToolCalls = false` limits each response to one call.

The internal answer/call JSON envelope is removed from public content. Both response
modes validate every call before publishing any of them; generic streaming buffers
the entire envelope. Calls receive response-scoped stable IDs and a `ToolCalls` finish
reason. Malformed JSON, unknown names, schema failures, and incomplete envelopes throw
`SimulacrumChatException`. A zero output budget also fails envelope validation when
the protocol is active. Grammar enforces structure; model quality determines usefulness.

GBNF constrains declared names, object fields in canonical order, required fields,
primitive types, homogeneous arrays, enums, constants, nullable unions, and local
references. Productive recursive references through objects or arrays are supported.
External references, nested `$id` resources, unproductive reference cycles, and schemas
exceeding 4,096 grammar rules or nesting depth 64 are rejected. Every completed argument
object is checked against the original schema using the existing JSON-schema validator;
constraints such as ranges, patterns, tuples, and combinators are recorded in response
`AdditionalProperties["llama.tool_validation_only_constraints"]` when handled after
generation. Numeric arguments retain their exact JSON values through invocation/replay.

Function results may contain any JSON-serializable value, a `JsonElement`/`JsonDocument`,
or `TextContent`/`DataContent` (including sequences of those content types). Structured
values keep their JSON types. Content-bearing results retain their order and attachment
names and use the same text/image/PDF preparation, limits, and resource ownership as
message attachments. An attached image still requires verified vision.

## Combined conversation example

Select a model with verified vision and a supported tool profile using the configuration
above. A Qwen3.5 client can read both attachments, return a validated call, consume its
result, and answer follow-up questions using the same history:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Chat;

AIFunction record = AIFunctionFactory.Create(
    (string color, string shape, string access_code) => new { receipt = "saved", color, shape, access_code },
    "record_observation", "Record the image's color and shape and the access code on the PDF page.");
Conversation conversation = new(client) { AutoInvokeTools = false };
ChatMessage question = new(ChatRole.User,
[
    new TextContent("Record the image's color and shape and the access code in this scanned PDF."),
    new DataContent(File.ReadAllBytes("shape.png"), "image/png") { Name = "shape.png" },
    new DataContent(File.ReadAllBytes("scan.pdf"), "application/pdf") { Name = "scan.pdf" }
]);
ChatOptions options = new() { Tools = [record], ToolMode = ChatToolMode.RequireSpecific(record.Name) };
ChatResponse response = (await conversation.CompleteAsync(question, options)).Single();
FunctionCallContent call = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
object? result = await record.InvokeAsync(new AIFunctionArguments(call.Arguments));
options.ToolMode = ChatToolMode.None;
await conversation.CompleteAsync(new(ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]), options);
await conversation.CompleteAsync(new(ChatRole.User, "What shape did you record?"));
```

For streaming, use `CompleteStreamingAsync(...).ToChatResponseAsync()` and execute the
returned call manually in the same way. `AutoInvokeTools = true` enables the existing
automatic loop for non-streaming `CompleteAsync` with `Auto` mode; a required mode also
applies to subsequent model calls, so use manual continuation when changing it to `None`.
Keep attachment-bearing messages in history. Attachment and page limits apply to the
complete request history each time it is evaluated.

SQLite storage preserves image/PDF bytes, attachment names, page selections, typed call
IDs and JSON-serializable results. Reopened conversations can replay those typed parts
without runtime `RawRepresentation`. Context processors may strip reasoning from the
outbound request while retaining the persisted transcript.

## Package and acceptance checks

The unified `Simulacrum.AI` package bundles this provider and declares SkiaSharp **4.150.1**,
PdfPig **0.1.16**, PDFtoImage **5.4.0**, and LLamaSharp/backend **0.30.0** dependencies.
PDFtoImage supplies transitive PDFium and Skia native assets for supported Windows,
Linux, and macOS RIDs. CUDA13 backend build assets flow to consumers and preserve the
`runtimes/<rid>/native/cuda13` layout for Windows/Linux x64. CUDA requires compatible
drivers and GPU memory. Other hardware needs a matching LLamaSharp backend; for example,
add `LLamaSharp.Backend.Cpu` **0.30.0** and request `gpuLayerCount: 0` for CPU loading.
Models and projectors are configured separately and are not packaged.

[The packaged acceptance sample](../../Samples/LLamaAcceptance/README.md) verifies the
pinned Qwen3.5 model/projector, reads an image and scanned PDF, explicitly invokes a
validated function, consumes its receipt, and answers a follow-up in both response modes.
It restores only the unified NuGet package in a fresh directory. Package checks cover
assemblies, symbols, dependency versions, documentation, transitive media assets, and
published CUDA/MTMD files. Only the Windows x64 native sample is executed by that script;
the other media RIDs are checked for asset availability.

## Termination and usage

EOG tokens and configured stop sequences produce `Stop`. Reaching either
`MaxOutputTokens` or the remaining configured context budget produces `Length`.
A prompt exceeding the context capacity throws `ContextOverflowException`.
Cancellation throws `OperationCanceledException`; an in-progress native call is
allowed to finish before its context is disposed. A zero output budget evaluates
the prompt and returns an empty response with `Length` during ordinary text generation.

`InputTokenCount` counts the rendered prompt, including image embeddings, template
and required BOS tokens. Context budgeting uses actual token consumption; M-RoPE
decoder positions can advance by a different amount. `OutputTokenCount` counts every sampled token, including hidden tokens,
reasoning, matched stop sequences, and terminal EOG. It can exceed the token count
of the visible response. `TotalTokenCount` is their sum. Cached input is always
zero because contexts are not retained. Reasoning usage is left unset.

Streaming yields answer and reasoning deltas as tokens are generated, followed by
the finish reason, usage, and native timings. Stop sequences and recognized model
framing are excluded from content deltas, including when split across tokens.
Both response modes use the same parser. Completed non-streaming messages retain
one content entry per answer or nonblank reasoning section, including empty answers.
Cancelling or disposing a stream stops its worker and waits for pending native
work to finish. Disposing the client also cancels outstanding streams.

The terminal update carries completed model framing in `RawRepresentation` and
`AdditionalProperties["llama.raw_response"]`, along with usage, finish reason,
and native timings. There is no separate contentless update for raw data.

Use `ToChatResponseWithRawRepresentation()` from `Simulacrum.AI` to reconstruct
responses for history replay. It delegates aggregation to the SDK and restores
the completed raw string on the single assistant message's `RawRepresentation`
and `AdditionalProperties["llama.raw_response"]`. Native timings remain on the
response. `Conversation` uses this helper automatically, so streamed Qwen and
GPT-OSS messages can be continued like non-streaming responses. The SDK's plain
`ToChatResponse()` keeps the raw property on the response but does not restore
it on the message.

Native work counters are available in `Usage.AdditionalCounts`:

| Key | Meaning |
| --- | --- |
| `llama.prompt_eval_tokens` | Tokens evaluated in multi-token batches |
| `llama.eval_calls` | Single-token evaluation calls |

`AdditionalProperties` includes `TimeSpan` values under `llama.load_duration`,
`llama.prompt_eval_duration`, and `llama.eval_duration`, read from LLamaSharp's
context performance snapshot before disposal. These counters describe evaluation
work and are independent of input/output usage. Native loading duration is not
the wall-clock time of constructing the chat client.

Compute graph reuse is different from prompt cache reuse; the current LLamaSharp
binding does not expose its graph reuse field through a public getter. Session
cursor and matching-prefix fields also are not general cache-hit counters.

The client supports temperature, top-p, top-k, frequency/presence penalties, seed,
stop sequences, an output budget, and function calling with an enabled profile.
Structured output, reasoning controls,
background responses, model switching, and additional/raw request options are
rejected explicitly.
