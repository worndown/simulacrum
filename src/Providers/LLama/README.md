# Local LLaMA chat

`GetResponseAsync` and `GetStreamingResponseAsync` accept a complete text conversation with text attachments, ending in a user message.
Per-request instructions and leading system messages are combined, in that order.
Each request has a fresh context and sampling pipeline; model weights are shared
by the client. Requests on one client are serialized.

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

Phase 1 accepts `auto`, `none`, and `generic-json` as configuration values. Native
profiles fail clearly until their compatibility checks are implemented. Image,
audio, PDF, and function input remain unavailable in Phase 1; configuring them
records intent and metadata evidence without advertising those provider paths.
Phase 2 implements text attachments and their total-byte limit.
The remaining `LLamaInputOptions` settings record bounded preprocessing defaults
for later phases.

`Properties["llama.capabilities"]` contains an immutable `LLamaCapabilityReport`.
Each entry separates provider availability (`IsSupported`), model evidence
(`ModelSupport`), native verification, and evidence sources. Discovery evidence
is unverified. Client creation checks the loaded decoder and renders its chat
template, then exposes effective snapshots through
`GetService(typeof(IModelInfo))` and `GetService(typeof(LLamaCapabilityReport))`.
The provider replaces the catalog entry by canonical path; previously returned
lists and descriptors remain unchanged. Text-only flags remain in effect until
the corresponding attachment and tool pipelines are implemented.

Metadata reading is bounded to 65,536 entries, 4 KiB keys, 4 MiB retained scalar
strings, 16 MiB total retained metadata, a 256 MiB metadata extent, and 1,048,576
elements per skipped string array. Numeric arrays are skipped by seeking after
checked length validation. Unsupported or malformed GGUF files are skipped;
invalid sidecars and overrides produce configuration errors. Sidecars are limited
to 64 KiB.

## Termination and usage

EOG tokens and configured stop sequences produce `Stop`. Reaching either
`MaxOutputTokens` or the remaining configured context budget produces `Length`.
A prompt exceeding the context capacity throws `ContextOverflowException`.
Cancellation throws `OperationCanceledException`; an in-progress native call is
allowed to finish before its context is disposed. A zero output budget evaluates
the prompt and returns an empty response with `Length`.

`InputTokenCount` counts the rendered prompt, including template and required BOS
tokens. `OutputTokenCount` counts every sampled token, including hidden tokens,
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
stop sequences, and an output budget. Tools, structured output, reasoning controls,
background responses, model switching, and additional/raw request options are
rejected explicitly.
