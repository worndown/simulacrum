# LLama multimodality and function calling

## Objective, findings, and decisions

Enable the existing `IChatClient` interface to accept text, image, and PDF attachments and support function calling, including streaming and conversation continuation. Capability reporting must describe what the configured local model and provider can actually support.

**Plan destination:** `docs/plans/llama-multimodality-function-calling.md`.

Research baseline:

- Simulacrum commit: `c66d0a8bc429d27c93616ccee55e8b4a638855f1`.
- LLamaSharp reference: version **0.30.0**, commit `d03b6cbca3c66357e2ed9ee9d0324f5eaeabfd4f`.
- LLamaSharp's referenced llama.cpp revision: `c0c7e147e7efa6c5858754b47259ba4880f8a906`.
- Existing model-free LLama tests: **102 passed**.
- The configured local directory contains text-model GGUF files, but no projector GGUF files were found.

The current provider rejects `DataContent`, tool definitions, tool-result messages, and non-user-ended histories. Its injectable generation backend provides a useful foundation for unit tests.

### Capability detection

| Capability | Available evidence | Recommended handling |
|---|---|---|
| Text chat | GGUF metadata, chat template, native encoder/decoder flags | Verify decoder and template compatibility during client creation. |
| Image input | Projector metadata, including `clip.has_vision_encoder`; runtime `MtmdWeights.SupportsVision` | Infer during discovery and verify after loading the model/projector pair. |
| Audio input | Projector metadata and `MtmdWeights.SupportsAudio` | Record native evidence; leave the public Audio flag unset until an audio pipeline exists. |
| PDF input | No native PDF capability in LLamaSharp | Report provider preprocessing support, distinguishing text extraction from text plus page images. |
| Function calling | Tool branches in chat templates, known protocol profiles, user configuration | Use tested template profiles and an explicit generic fallback. No runtime API establishes tool-training quality. |

Architecture or filename mappings alone are insufficient. The inspected Llama 3.x and Mistral Small files both report architecture `llama`, while their tool templates differ. The local Qwen3.8 file reports `qwen35` and uses XML parameter blocks rather than the JSON tool-call format used by other Qwen releases.

LLamaSharp exposes authoritative vision checks through [MtmdWeights.cs](D:/Repos/LLamaSharp/LLama/MtmdWeights.cs). Upstream llama.cpp also provides experimental `mtmd_get_cap_from_file`, but LLamaSharp leaves it unbound. Use managed metadata inspection and the existing runtime checks; avoid adding a dependency on that experimental ABI.

Upstream has template-capability inspection through its richer C++ chat/Jinja layer. LLamaSharp's [LLamaTemplate.cs](D:/Repos/LLamaSharp/LLama/LLamaTemplate.cs) accepts role/content pairs and does not expose that layer's tools, structured messages, or capability reporting. Native tool support therefore requires provider-owned protocol renderers and parsers.

Decisions confirmed with the user:

- Vision models receive extracted PDF text **and rendered selected pages**.
- Text-only models may consume extractable PDF text.
- Scope includes tool modes, multiple calls where supported, streaming, and history replay.
- Unfamiliar models use the generic tool protocol only after explicit opt-in.
- Configuration supports per-model sidecars and typed programmatic overrides.
- Discovery remains lightweight; native verification happens during client creation.

Structured response formats, new reasoning controls, audio/video pipelines, image generation, and cloud-hosted services remain outside this implementation.

## Architecture and contracts

### Local configuration and capability reporting

Add these public types in the abstractions assembly:

- `LLamaProviderOptions`: model directory, per-model overrides, and input-processing defaults.
- `LLamaModelOptions`: optional projector path, optional tool-profile selection, and nullable vision-enable override.
- `LLamaInputOptions`: PDF processing mode and bounded attachment/rendering limits.
- `LLamaCapabilityReport`: immutable support state, evidence source, and verification status for each relevant capability.

Add `IAIProviderFactory.CreateLLamaProvider(LLamaProviderOptions options)`, with a default interface implementation that throws for unsupported factory implementations. Implement it in the existing factory. Existing provider creation overloads retain their behavior.

Use an optional sidecar named `<model-file>.gguf.simulacrum.json`, containing:

```json
{
  "schemaVersion": 1,
  "projectorPath": "mmproj-F16.gguf",
  "toolProfile": "auto",
  "enableVision": true
}
```

Configuration rules:

- Non-null programmatic overrides take precedence over sidecar values; unspecified values inherit.
- Override keys identify model files by canonical path, allowing paths relative to the configured model directory.
- Sidecar projector paths resolve relative to the sidecar directory. Programmatic relative paths resolve against the configured model directory.
- Automatic pairing is allowed only when a directory contains exactly one eligible text-model file and one vision-projector file. Ambiguous directories require configuration.
- `enableVision: false` prevents projector loading.
- Tool-profile values are `auto`, `none`, `generic-json`, or an implemented native profile identifier.
- Explicit native profiles must pass compatibility checks. Invalid configuration produces an actionable error.

Preserve `IModelInfo`, `Features`, and `Modalities`; no new capability flags are necessary.

Store discovery evidence in `Properties["llama.capabilities"]`. Flags describe supported provider paths; the report distinguishes inferred support from completed native verification. A capability must not be advertised before its implementation is available.

During client creation, construct an immutable effective `IModelInfo` from loaded-model checks. Expose it through `GetService(typeof(IModelInfo))`, expose the capability report similarly, and refresh the corresponding provider catalog entry by canonical model path. Previously returned descriptors remain immutable snapshots.

Keep cloud entries in `ModelRegistry.cs` unchanged.

### Request preparation and generation

Replace the text-only conversion boundary with an internal immutable request representation containing ordered message parts, function declarations, tool settings, and replay information.

Support:

- `TextContent`.
- UTF-8 `DataContent` for `text/*`, `application/json`, and `application/xml`.
- Image and PDF `DataContent`.
- Assistant reasoning and function calls.
- Tool messages containing `FunctionResultContent`.

Continue using `MessageBuilder` for file and URL attachment acquisition. Direct provider-side URL fetching is outside this iteration.

Snapshot request inputs without modifying caller messages or options. Preserve part order and attachment names. Raw assistant framing may assist replay, but must not override or discard typed tool calls or attachments.

Extend the injectable backend with a disposable prepared-prompt abstraction. Keep these quantities separate:

- Input token count, including image embeddings and required special tokens.
- Context/KV token consumption.
- Decoder positions and the next position returned by evaluation.

[SafeMtmdInputChunks.cs](D:/Repos/LLamaSharp/LLama/Native/SafeMtmdInputChunks.cs) exposes separate token and position counts. Use actual token consumption for context budgeting and returned `nPast` for subsequent decode positions.

### Images and PDFs

Decode supported images through SkiaSharp and create explicitly owned RGB embeddings. Use MTMD's explicit embedding-tokenization overload, avoiding its shared pending-media queue.

Preserve existing BOS behavior without inserting implicit EOS tokens. If MTMD tokenization omits a required BOS, evaluate a separate BOS prefix and include it in accounting.

Evaluate media through MTMD helpers, which handle model-specific preprocessing, non-causal attention, and M-RoPE. Check cancellation between chunks; allow an active native operation to finish before releasing its resources.

Use:

- **SkiaSharp 4.150.1** for image decoding.
- **PdfPig 0.1.16** for PDF text extraction.
- **PDFtoImage 5.4.0** for PDFium-backed rendering.

Initial configurable defaults:

- 64 MiB total original attachment bytes per request.
- 32 total standalone images and rendered PDF pages.
- 20 selected PDF pages per request.
- 16 megapixels per decoded input image.
- PDF rendering at 144 DPI, capped at a 2,048-pixel longest edge.
- All PDF pages selected by default.

Allow page selection through `DataContent.AdditionalProperties["llama.pdf.pages"]`, using unique, one-based page numbers in document order.

`PdfMode.Auto` resolves to:

- `TextAndImages` for verified vision clients.
- `TextOnly` for text-only clients.

Explicit `TextAndImages` requires vision. Text-only processing rejects selected pages without extractable text and identifies those pages. Vision processing supports scanned pages through rendering. Do not silently truncate attachments or remove pages to fit the context.

### Function calling

Accept `AIFunctionDeclaration`, including invocable `AIFunction` instances. The provider returns calls; the existing `Conversation` layer owns invocation.

Implement these profiles:

- `generic-json`: explicitly enabled, grammar-constrained response envelope.
- `qwen-json`: JSON inside `<tool_call>` blocks.
- `qwen-xml`: `<function=...>` and `<parameter=...>` blocks.
- `llama3-json`: Llama 3.1/3.2 custom-function JSON and tool-result framing.
- `gpt-oss-harmony`: function recipients, channels, and handoff framing.

Select native profiles through tested template signatures, architecture/name corroboration, and explicit overrides. A keyword such as `tools` alone is insufficient. Unrecognized templates remain unverified; they require `generic-json` opt-in.

Use an internal generic envelope:

```json
{
  "kind": "tool_calls",
  "calls": [
    {
      "name": "get_weather",
      "arguments": { "city": "Seattle" }
    }
  ]
}
```

The answer alternative is `{"kind":"answer","text":"..."}`. It is internal protocol data, not public response content.

Support `Auto`, `None`, `RequireAny`, and required named tools. Treat null mode as `Auto`; validate required-tool existence before inference.

Compile GBNF constraints using LLamaSharp's grammar sampler, with the pinned upstream JSON-schema converter as the implementation reference. Constrain envelope structure, declared names, and supported argument shapes. Validate complete arguments against the original schema using the existing JSON-schema utilities. Reject external schema references; record constraints handled only by post-generation validation.

Native `Auto` responses retain normal text generation and undergo tool-payload validation. Required modes use profile-specific forced framing and grammar constraints.

Preserve model limitations: Llama 3.x's inspected templates support one call at a time. Reject explicit multiple-call requests for such profiles. Support multiple calls in profiles whose rendering and parsing contracts support them.

Reject malformed calls, unknown generated tool names, invalid arguments, and incomplete tool payloads with `SimulacrumChatException`. Never publish executable partial calls. Generate stable response-scoped call IDs when the model format lacks IDs, and preserve them through streaming aggregation and replay.

## Implementation phases and exit gates

Complete each phase before advancing. Within a phase, repeat implementation, unit verification, and required native verification until its gate passes.

For the persisted plan, maintain a phase ledger containing status, implementation commit, test commands/results, fixture revisions, and remaining failures. A missing native fixture leaves its gate pending.

### Phase ledger

| Phase | Status | Implementation commit | Remaining failures |
|---|---|---|---|
| 0 — Regression harness | **Gate passed** (2026-10-29) | `8ae7965` (`Implement LLama Phase 0 regression harness`), based on `842c2712153b7fc8397e2e856e17d67667a59496`. | None. |
| 1 — Discovery, configuration, and capabilities | **Gate passed** (2026-10-29) | `513271f` (`Implement LLama Phase 1 discovery and capabilities`), based on `8ae7965`. | None. |
| 2 — Typed requests and text attachments | **Gate passed** (2026-10-29) | `e897db8` (`Implement LLama Phase 2 typed requests and text attachments`), based on `513271f`. | None. |
| 3 — Native image input | **Gate passed** (2026-10-29) | `230cd6b` (`Implement LLama Phase 3 native image input`), based on `e897db82bebcf6b95afc917186d72420da9b0264`. | None. |
| 4 — PDF preparation | **Gate passed** (2026-10-29). | `51eb593` (`Implement LLama Phase 4 PDF preparation`), based on `230cd6baf69d33ebe7646405c317442d3890c348`. | None. |
| 5 — Generic function-calling protocol | **Gate passed** (2026-10-29). | `b5511fa` (`Implement LLama Phase 5 generic function calling`), based on `51eb5935eadc0adf0761efe386c5eda3470fd9a9`. | None. |
| 6 — Native tool profiles | **Gate passed** (2026-10-29). | `12afd81` (`Implement LLama Phase 6 native tool profiles`), based on `b5511fa` (`Implement LLama Phase 5 generic function calling`). | None. |
| 7 — Streaming, replay, and lifecycle integration | **Gate passed** (2026-10-29). | `0db6a1d` (`Implement LLama Phase 7 streaming, replay, and lifecycle integration`), based on `12afd81` (`Implement LLama Phase 6 native tool profiles`). | None. |
| 8 — Combined acceptance, packaging, and documentation | **Gate passed** (2026-10-29). | This commit (`Implement LLama Phase 8 acceptance and packaging`), based on `0db6a1d`. | None. |

Phase 0 implementation:

- All existing model-free tests are categorized as `Unit`; vocabulary/model tests,
  including inherited response tests, are `NativeIntegration`. A harness test
  prevents uncategorized concrete test classes.
- Generation now consumes a disposable prepared prompt through the injectable
  backend. The text adapter retains existing tokenization, BOS normalization,
  batching, usage, stopping, streaming, and backend/model lifetime assertions.
  Scripted prompts independently control input usage, context consumption,
  returned decoder positions, media counts, tool-protocol output, and failures.
- Image/PDF processing interfaces and scripted implementations provide deterministic
  decoding, opening, extraction, rendering, cancellation, and partial-resource
  cleanup tests. These are harness foundations; public attachment/tool handling
  and capability flags are unchanged.
- The native test project explicitly references `LLamaSharp.Backend.Cpu` **0.30.0**.
  It remains a fallback; native fixture setup preserves default GPU backend
  selection and requests full layer offloading. Vocabulary-only loads use zero
  GPU layers. Forced CPU backend selection introduced during Phase 0 was removed
  after it caused a native-test performance regression; offline isolation uses
  categories and the native-loading guard instead.
- [Offline settings](../../tests/LLama.Tests/offline.runsettings) reject native
  library initialization and default `HttpClient` network requests, and replace
  test-process model paths and cloud credentials with unavailable placeholders.
  The HTTP guard has a negative-control test; assembly cleanup verifies that
  llama.cpp and MTMD were never initialized.

Phase 0 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Pre-change baseline | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~ConverterTests\|FullyQualifiedName~GenerationTests\|FullyQualifiedName~StreamingParserTests\|FullyQualifiedName~ClientLifetimeTests"` | **102 passed**, 0 failed, 0 skipped. |
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **153 passed**, 0 failed, 0 skipped. |
| Guarded offline suite, with restored dependencies | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **153 passed**, 0 failed, 0 skipped; no native initialization. |
| Native category discovery | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --list-tests --filter "TestCategory=NativeIntegration"` | **82 tests discovered**; model-loading class initializers were not executed. |
| GPU offloading regression check | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration&FullyQualifiedName~Llama32GetResponseTests.OutputLimitCountsOneSample"` | **1 passed**, 0 failed; GPU memory observed rising from 1,720 to 9,197 MiB. Guarded offline suite rechecked: **153 passed**. |

Fixture revisions: the Phase 0 scripted prompt/media fixtures are defined in
`LlamaTestSupport.cs` and `ScriptedInputProcessing.cs` in this implementation.
They require no external files or downloads. LLamaSharp/backend versions and
upstream revisions remain the pinned research baseline above. Phase 0 requires
no native model fixture or native acceptance run; later phases retain their own
fixture and verification requirements. Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase0-{baseline,unit,offline}.trx`.
The optional GPU regression smoke check used the existing local
`Llama-3.2-3B-Instruct-bf16` model and recorded
`tests/LLama.Tests/TestResults/llama-gpu-offload-smoke.trx`; it is separate from
the later phases' pinned native acceptance fixtures.

### Phase 0 — Establish the regression harness

- Categorize model-free LLama tests as `Unit` and model-dependent tests as `NativeIntegration`.
- Extend scripted backends for prepared prompts, media counts, positions, tool outputs, and resource failures.
- Add injected image/PDF-processing boundaries for deterministic error and cancellation tests.
- Add the matching LLamaSharp CPU backend to the native test harness.
- Record the existing 102-test baseline.

**Gate:** the offline LLama suite passes without models, GPU, network access, or cloud credentials. Existing text-generation and lifetime assertions remain intact.

### Phase 1 — Discovery, configuration, and capabilities

- Implement a bounded, metadata-only GGUF reader supporting relevant scalar values and safely skipping arrays.
- Classify projector files before native vocabulary probing.
- Implement sidecars, canonical-path overrides, conservative pairing, and capability reports.
- Preserve existing model IDs and quantization display behavior.
- Add effective-model and capability services to the client.

**Unit coverage:** malformed/truncated GGUF metadata, large skipped arrays, missing optional metadata, projector exclusion, ambiguous pairing, override precedence, renamed models, identical basenames in separate directories, unsupported sidecar versions, and inferred-versus-verified reporting.

**Gate:** discovery performs no full-weight/projector loads; known local text models remain discoverable; projector files never appear as chat models.

Phase 1 implementation (2026-10-29):

- Replaced vocabulary-only native discovery with a managed GGUF v2/v3 reader.
  It retains relevant scalar metadata, skips numeric arrays by checked seeks,
  walks bounded string-array lengths, and stops before tensor descriptors/data.
  Malformed and unsupported GGUFs are skipped without hiding valid models.
- Projector architecture/type/encoder metadata is classified before catalog
  creation. Projectors, including renamed vision and audio projectors, never
  become chat models. IDs remain filename-based and weight-format display uses
  the existing LLamaSharp enum labels. Optional names/file types have fallbacks.
- Added public typed provider, model, and bounded input options; the factory
  overload retains compatibility through a default interface implementation.
  Sidecars use schema version 1, bounded JSON, fieldwise override precedence,
  canonical model keys, and the documented relative-path bases. Explicit
  projectors may be outside the discovery directory; automatic pairing is
  restricted to unique sibling model/vision-projector pairs.
- Added immutable capability reports with separate provider availability, model
  evidence, verification, and evidence sources. Phase 1 records inferred vision
  and audio evidence and configured tool intent, while preserving text-only
  public flags. Native tool profiles are rejected until implemented compatibility
  checks exist. PDF, media, and function pipelines remain later-phase work.
- Client creation verifies decoder flags and actually renders the loaded chat
  template. It exposes an immutable effective model and report through services
  and refreshes the catalog by canonical path, preserving previous list and model
  snapshots. Existing generation, streaming, and resource lifetimes are retained.

Phase 1 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **209 passed**, 0 failed, 0 skipped (153 existing + 56 new cases). |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **209 passed**, 0 failed, 0 skipped; llama.cpp/MTMD loading and default HTTP requests guarded. |
| Known local discovery | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration&FullyQualifiedName~LocalDiscoveryTests"` | **1 passed**; all five known IDs discovered; llama.cpp and MTMD uninitialized before and after discovery. |
| Native effective-client smoke check | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration&FullyQualifiedName~LocalClientCapabilitiesTests"` | **1 passed**; verified text services, immutable catalog refresh, and one-token generation in both response modes. |
| Solution build | `dotnet build Simulacrum.slnx -c Release --no-restore` | Passed, 0 warnings, 0 errors. |

Fixture revisions: generated metadata fixtures are defined in
`tests/LLama.Tests/GgufTestFiles.cs`, `GgufMetadataReaderTests.cs`, and
`DiscoveryTests.cs` in this Phase 1 implementation, based on `8ae7965`. They have
no vocabulary or tensor data and require no external files or downloads.
LLamaSharp/backends remain at **0.30.0**, with the upstream revisions recorded
in the research baseline. Phase 1 requires no new pinned native acceptance
fixture; those requirements begin in Phase 3. The local discovery check used the
existing `E:\Models\LMStudio` catalog:

| Existing local model ID | Metadata weight label | Context length |
|---|---|---|
| `Llama-3.1-8B-Instruct-bf16` | `BF16` | 131,072 |
| `Llama-3.2-3B-Instruct-bf16` | `BF16` | 131,072 |
| `Mistral-Small-24B-Instruct-2501-bf16` | `BF16` | 32,768 |
| `gpt-oss-20b-bf16` | `MXFP4_MOE` | 131,072 |
| `Qwen3.8-27B-Q8_0` | `Q8_0` | 262,144 |

The native smoke check reused the existing, unpinned
`Llama-3.2-3B-Instruct-bf16` file with a 4,096-token client context and full GPU
offloading. It is supplementary evidence, separate from later pinned native
acceptance. Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase1-{unit,offline,local-discovery,native-client}.trx`.
Remaining Phase 1 failures: **none**.

### Phase 2 — Typed requests and text attachments

- Introduce the immutable request and prepared-prompt abstractions.
- Adapt text generation to them before introducing native media evaluation.
- Accept text, JSON, XML, and CSV attachments with readable name boundaries.
- Preserve instructions, reasoning replay, message order, and current sampling behavior.

**Unit coverage:** mixed text parts, multiple attachments, Unicode/BOM handling, invalid UTF-8, unsupported media types, single enumeration, request snapshots, and input immutability.

**Gate:** all prior text tests and new text-attachment tests pass in both response modes with unchanged usage and stopping semantics.

Phase 2 implementation (2026-10-29):

- Added an immutable request snapshot with ordered text, reasoning, and named
  text-attachment parts, replay framing, private option snapshots, and read-only
  message/part/stop collections. Messages are enumerated once before a request
  queues or a returned stream starts enumeration. Attachment data is decoded into
  owned immutable strings; caller buffers, content, framing, and settings cannot
  change queued requests. Backends receive independent option copies.
- Changed the prepared-prompt backend boundary to accept the typed request. The
  existing text adapter renders it through the same LLamaSharp chat templates,
  BOS normalization, batching, samplers, and generation runner. Input usage,
  context consumption, and returned decoder positions remain separate.
- Accepted UTF-8 `text/*` (including `text/csv`), `application/json`, and
  `application/xml` attachments with case-insensitive MIME matching and UTF-8
  charset parameters. Readable opening/closing labels preserve names and part
  order; quoted names escape control characters. One leading UTF-8 BOM is
  removed, embedded BOMs and other Unicode are preserved, and invalid UTF-8 or
  unsupported charsets/media fail before backend creation. Empty attachments
  retain their labels. The configured total original attachment-byte limit is
  enforced across the entire history without truncation.
- Preserved instructions/system-message ordering, imported reasoning behavior,
  and raw text/reasoning replay precedence. Typed attachments always render at
  their original positions, including on assistant messages with raw framing.
  Raw framing cannot hide unsupported typed calls or content. Public capability
  flags stay text-only; image/PDF input and tool calling remain in later phases.

Phase 2 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **281 passed**, 0 failed, 0 skipped (209 existing + 72 new cases). |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **281 passed**, 0 failed, 0 skipped; native initialization and default HTTP requests guarded. |
| Native text-client and attachment smoke checks | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration&FullyQualifiedName~LocalClientCapabilitiesTests"` | **2 passed**, 0 failed, 0 skipped; existing effective-client check retained; CSV city extraction and equivalent rendered-text prompts agree in both response modes. |
| Solution build | `dotnet build Simulacrum.slnx -c Release --no-restore` | Passed, 0 warnings, 0 errors. |

Fixture revisions: `TextAttachmentTests.cs` and `RequestSnapshotTests.cs` define
the generated text/byte fixtures in this Phase 2 implementation, based on
`513271f`; `LlamaTestSupport.cs` adds deterministic rendering/tokenization hooks.
These fixtures require no files or downloads. Tests compare complete prompts,
usage, decode batches/positions, output limits, EOG, and split stop sequences
against equivalent expanded text in both response modes. LLamaSharp/backend
versions and upstream revisions remain the pinned research baseline. Phase 2
requires no pinned native fixture. The supplementary native check reused the
existing, unpinned `Llama-3.2-3B-Instruct-bf16` model with a 4,096-token context
and full GPU offloading. Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase2-{unit,offline,native-client}.trx`.
Remaining Phase 2 failures: **none**.

### Phase 3 — Native image input

- Load and verify configured projectors during client creation.
- Implement image decoding, explicit embedding ownership, MTMD preparation, and chunk evaluation.
- Separate context accounting from decoder positions.
- Preserve fresh request contexts and serialized access to shared weights/projectors.

**Unit coverage:** mixed text/images, multiple historical images, format normalization, invalid images, limits, missing projectors, BOS behavior, divergent token/position counts, overflow before evaluation, cancellation, native failures, and disposal ordering.

**Native fixture:** use `unsloth/Qwen3.5-4B-GGUF`, revision `e87f176479d0855a907a41277aca2f8ee7a09523`, with `Qwen3.5-4B-Q4_K_M.gguf` and `mmproj-F16.gguf`. Record downloaded-file hashes in the fixture manifest.

**Gate:** the fixture correctly describes a known image, accepts multiple images, continues an image-bearing conversation, and works in streaming and non-streaming modes. Incompatible projectors fail clearly.

Phase 3 implementation (2026-10-29):

- Configured projectors load during client creation and are checked through
  `MtmdWeights.SupportsVision`. Missing or incompatible pairs identify the model,
  projector path, and configuration remedy. `EnableVision=false` prevents loading.
  Discovery now advertises inferred image support only for selected, enabled
  projectors; effective client/catalog snapshots expose native verification.
  Audio runtime evidence is recorded while audio, PDF, and function flags stay unset.
- Image parts own snapshotted bytes and preserve names and order across mixed
  content, historical images, and assistant replay. Templates must preserve each
  image placeholder exactly once and in order. Standalone image counts and original
  attachment bytes are bounded across the entire history before backend creation.
- SkiaSharp **4.150.1** decodes the first frame of supported raster images into owned
  packed RGB, compositing transparency onto white. Dimensions are bounded before
  decoding allocation. Corrupt, truncated, unsupported, and excessive images fail
  without removing content or truncating requests.
- Explicit MTMD embeddings avoid the shared pending-media queue. Owned chunks use
  native helpers for image preprocessing, non-causal attention, and M-RoPE. Usage
  and context budgeting use actual token consumption; subsequent decode positions
  use returned `nPast`. Missing required BOS is evaluated separately and counted;
  implicit EOS insertion is disabled. Each request retains a fresh context/sampler
  and serialized access to shared weights/projectors.
- Native verification found that LLamaSharp **0.30.0** passes the terminating NUL
  byte in its MTMD UTF-8 text length. The packaged native backend consumes that
  byte as a token, causing the pinned Qwen fixture to stop immediately. A scoped
  tokenizer correction supplies the exact UTF-8 byte count and explicit embeddings,
  reusing LLamaSharp's selected native library and chunk ownership. It checks the
  affected binding shape and must be reviewed when upgrading LLamaSharp. The actual
  packaged MTMD text ABI includes `text_len`, unlike the cited upstream header;
  native tests compare MTMD text chunks with vocabulary tokenization at several
  lengths and with Unicode, without implicit BOS, EOS, or NUL tokens.
- Cancellation is checked between native chunks. Native work is synchronized
  before releasing chunks, followed by embeddings, decoded images, request contexts,
  the client projector, and text weights. Failure cleanup releases all acquired
  resources and keeps the client gate usable. Early stream disposal and client
  disposal during active image evaluation have deterministic lifetime coverage.

Phase 3 fixtures:

- [Fixture manifest](../../tests/LLama.Tests/Fixtures/qwen3.5-4b.json) pins
  `unsloth/Qwen3.5-4B-GGUF` revision
  `e87f176479d0855a907a41277aca2f8ee7a09523`. Downloaded files were verified locally
  under `E:\Models\SimulacrumFixtures\qwen3.5-4b-e87f176`:

  | File | Bytes | SHA-256 |
  |---|---|---|
  | `Qwen3.5-4B-Q4_K_M.gguf` | 2,740,937,888 | `00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4` |
  | `mmproj-F16.gguf` | 672,423,616 | `cd88edcf8d031894960bb0c9c5b9b7e1fea6ebee02b9f7ce925a00d12891f864` |

- Checked-in 336 × 336 RGB fixtures have a white background with a red square or
  blue circle. Their SHA-256 hashes are
  `fe4b730b7379b8e919c089e4832c2c017ca54ced5f14e524d7613ef01f0369b9`
  (`red-square.png`) and
  `2b25f74960bfe12048de40a560791cfd95148292abdf0aeeeef5e9ff3b85ce422`
  (`blue-circle.png`). Generated processor/media fixtures live in
  `ImageInputTests.cs`, `ImageLifetimeTests.cs`, and `ImageTestSupport.cs`.
- `NativeImageTests` checks the manifest before loading, uses an 8,192-token
  context with full GPU offloading, and checks red-square recognition, both images
  together, and a follow-up identifying the blue circle as the second image in
  both response modes. The incompatible-pair check reuses the existing local
  `Llama-3.2-3B-Instruct-bf16` weights with the pinned Qwen projector. The exact
  tokenizer check uses vocabulary-only text weights and a CPU projector.
- Native fixture lookup searches `LLAMA_MODELS_PATH` recursively for the pinned
  model and uses `mmproj-F16.gguf` beside it. `LLAMA_VISION_FIXTURE_PATH` optionally
  overrides the search root or disambiguates duplicates. The test provider selects
  the model/projector pair explicitly, allowing other models in the same directory.
  Existing downloaded files can be used directly; the
  [download script](../../tests/LLama.Tests/Fixtures/Download-VisionFixture.ps1) is
  optional. Missing or changed native files fail the manifest size/hash checks.
  GGUF files are outside the repository. LLamaSharp and backend package versions
  remain **0.30.0**, with the research revisions above.

Phase 3 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **343 passed**, 0 failed, 0 skipped (281 existing + 62 new cases). |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **343 passed**, 0 failed, 0 skipped; llama.cpp/MTMD initialization and default HTTP requests guarded; model/projector paths and cloud credentials unavailable. |
| Complete native suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration"` | **92 passed**, 0 failed, 0 skipped, in 5 min 19 sec; includes all 7 `NativeImageTests` and the 85 existing native checks. |
| Solution build | `dotnet build Simulacrum.slnx -c Release --no-restore` | Passed, 0 warnings, 0 errors. |
| Fixture/download verification | `tests/LLama.Tests/Fixtures/Download-VisionFixture.ps1 -Destination E:\Models\SimulacrumFixtures\qwen3.5-4b-e87f176` | Both required GGUF sizes and SHA-256 hashes verified. |
| Reuse existing catalog fixtures | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~NativeImageTests"` | **7 passed**, 0 failed, 0 skipped, using the existing pair at `E:\Models\LMStudio\qwen\Qwen3.5-4B` discovered through `LLAMA_MODELS_PATH`; both hashes match the manifest. No download script or separate fixture path required. |

Native acceptance produced “The shape is a square, and its color is red.” in both
response modes, with identical input/output usage (**169/17**) and `Stop` finish
reasons. The two-image response identified the red square first and blue circle
second; replay answered that the second image contains the blue circle. Incompatible
projector loading failed during client creation with the pairing/path error.
The tokenizer regression matched vocabulary tokens at all four tested prompt
lengths, including Unicode. The final six additional unit cases cover early stream
disposal and cleanup failures; the native implementation was unchanged after the
complete native run.

Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase3-{unit,offline,native}.trx`.
Catalog-fixture reuse evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase3-model-path-{fixtures,offline}.trx`.
Remaining Phase 3 failures: **none**.

### Phase 4 — PDF preparation

- Add text extraction and bounded page rendering.
- Preserve selected-page order and insert page labels, extracted text, and images at the attachment's original position.
- Keep PDF conversion inside the LLama request pipeline.
- Dispose streams, documents, bitmaps, and embeddings on every exit path.

**Unit coverage:** searchable, scanned, mixed, rotated, blank, corrupt, and encrypted PDFs; page selection; limits; text-only behavior; cancellation; and meaningful rendering checks on a tiny checked-in fixture.

**Gate:** a vision client answers a scanned-page question and a question requiring chart/layout content. A text-only client processes an extractable PDF and rejects pages requiring vision. Equivalent prepared prompts result in both response modes.

Phase 4 implementation (2026-10-29):

- PDF `DataContent` owns snapshotted bytes, attachment names, and bounded page
  selections. `llama.pdf.pages` accepts integer sequences and JSON arrays with unique,
  positive, one-based page numbers in document order. Invalid, empty, repeated,
  out-of-order, oversized, and nonexistent selections fail without dropping pages.
- PdfPig **0.1.16** extracts selected-page text; PDFtoImage **5.4.0** renders pages
  through its PDFium **152.0.7961** assets. Rendering dimensions are calculated from
  page size and DPI, then capped before allocation. SkiaSharp **4.150.1** normalizes
  bitmaps into owned RGB without an encode/decode round trip. Page rotation, aspect
  ratio, chart colors, and white backgrounds are checked with actual rendered pixels.
- PDF expansion stays inside prepared-prompt creation and inserts attachment/page
  labels, extracted text, and optional typed page images at the original part position.
  Both response modes use this same path and preserve instructions, history order,
  image token/context accounting, and native decoder positions. Raw assistant framing
  cannot replace typed PDFs, including PDFs expanded to text only.
- `Auto` uses text plus page images for verified vision clients and text extraction
  otherwise. Explicit `TextOnly` skips rendering on either client; explicit
  `TextAndImages` requires verified vision before backend creation. Text-only requests
  identify every selected page without extractable text. Scanned and blank pages work
  through rendering on vision clients. Corrupt and encrypted PDFs identify the
  attachment and fail clearly; encrypted files require decryption before submission.
- The original-byte limit includes PDFs and all other attachments. Selected PDF
  pages share a request-wide page budget; rendered pages and standalone/historical
  images share the image budget. Rendering also enforces the decoded-pixel limit.
  Limits and context overflow fail without truncating attachments or evaluating an
  oversized prompt. Defaults remain 64 MiB, 20 selected pages, 32 combined images,
  16 megapixels, 144 DPI, and a 2,048-pixel longest edge.
- PDF streams/documents and temporary bitmaps are scoped to conversion. The outer
  prepared prompt owns page images until the inner MTMD prompt releases chunks and
  embeddings. Partial failures, cancellation, cleanup failures, early stream disposal,
  queued requests, and client disposal during rendering retain deterministic ownership
  and serialized shared-model access. Active native rendering completes before release.
- Discovery and effective-client PDF flags now describe implemented provider
  preprocessing. Capability evidence identifies text extraction or text plus rendered
  pages, configured mode, and inferred versus loaded-client verification; it does not
  claim a native PDF model capability. Provider and regression-test documentation
  describe modes, page selection, limits, fixtures, and verification commands.

Phase 4 fixtures:

- `Fixtures/pdf-pages.pdf` contains five pages: searchable Seattle/Tuesday delivery
  details, a raster-only access-code scan, a vector bar chart whose heights/colors
  are absent from extracted text, a 90-degree rotated red square/blue circle page,
  and a blank page. The searchable and scanned pages make the document a mixed PDF.
  Encrypted variants cover a required password and an empty user password.

  | File | Bytes | SHA-256 |
  |---|---|---|
  | `pdf-pages.pdf` | 19,454 | `4d2a1455ac203b13ff6655723cfc6cb5f52bdd4614c394179006c0dcdea986b5` |
  | `pdf-encrypted.pdf` | 1,551 | `d0d2d8256f5c782af378974c7146b5384ad954f7c5ba3031074076353c32beed` |
  | `pdf-encrypted-empty.pdf` | 1,551 | `b35ef6b6de4e50b5b1311d4dc2c9011139b02d10f18330f8582f617156dfa90e` |

- `Fixtures/Create-PdfFixtures.py` reproduces these hashes with reportlab **5.1.0**,
  pypdf **6.21.4**, and Pillow **12.3.0**, using the local Arial Bold font for the
  scanned image. Poppler **26.09.0** rendering and the actual PDFium scan were
  visually inspected. Deterministic scripted fixtures live in `PdfInputTests.cs`,
  `PdfLifetimeTests.cs`, `PdfProcessorTests.cs`, and `PdfTestSupport.cs`.
- Native PDF acceptance reuses the Phase 3 Qwen3.5-4B model/projector manifest and
  revisions above, verified from the existing `LLAMA_MODELS_PATH` catalog pair.
  `NativeImageTests` uses the same 8,192-token context and full GPU offloading. The
  text-only check uses the existing `Llama-3.2-3B-Instruct-bf16` weights with a
  4,096-token context and full GPU offloading. No new model download was needed.

Phase 4 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Pre-change offline baseline | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "TestCategory=Unit"` | **343 passed**, 0 failed, 0 skipped. |
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **414 passed**, 0 failed, 0 skipped; 73 new PDF cases, with the two former unsupported-PDF cases replaced by acceptance/rejection coverage. |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **414 passed**, 0 failed, 0 skipped; llama.cpp/MTMD and default HTTP requests guarded, model paths/cloud credentials unavailable. SkiaSharp/PDFium exercise local image/PDF conversion only. |
| Scanned-page native acceptance | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~AnswersScannedPdf"` | **2 passed**, 0 failed, 0 skipped; both response modes transcribed the raster-only page and continued PDF-bearing history. |
| Complete native regression, including all PDF acceptance checks | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration"` | **97 passed**, 0 failed, 0 skipped, in 5 min 25 sec; includes all 5 new PDF native cases and the 92 existing native checks. |
| Solution build | `dotnet build Simulacrum.slnx -c Release --no-restore` | Passed, 0 warnings, 0 errors. |
| PDF fixture reproduction and visual verification | `python tests/LLama.Tests/Fixtures/Create-PdfFixtures.py`; Poppler/PDFium rendering | All three fixture hashes reproduced; five-page rendering visually verified; chart colors, rotation, blank background, and DPI/edge limits verified by pixel assertions. |

Native acceptance transcribes `ACCESS CODE\nORCHID 742` in both modes, with
input/output usage **507/15** and `Stop` finish reasons; the follow-up returns
`742`. The chart answer identifies **Bananas** as the tallest bar and **blue** as
its color, with identical output and usage **522/59** in both modes. The text-only
client answers **Seattle**, with usage **71/2**, and matches the equivalent expanded
text prompt's output, usage, and finish reason in both modes. It rejects the scanned
page with its page number and vision guidance. No PDF rendering or native evaluation
workaround was needed.

Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase4-{baseline,unit,offline,native,native-scan}.trx`.
Remaining Phase 4 failures: **none**. The Phase 4 gate is passed.

### Phase 5 — Generic function-calling protocol

- Implement function declaration snapshots, grammar construction, full argument validation, and the opt-in generic profile.
- Accept tool-result-ended histories and correlate results with prior call IDs.
- Support structured JSON results and normalize supported content-bearing results through the attachment pipeline.
- Return validated `FunctionCallContent` and `ToolCalls` finish reasons.

**Unit coverage:** all tool modes, required names, zero-argument and nested schemas, nullable/enum values, local references, multiple-call limits, malformed JSON, schema failures, unknown names, truncation, and proof that the provider never invokes functions.

**Gate:** a scripted `Conversation` completes request → call → invocation → result → final answer. Manual mode exposes the call without invoking it.

Phase 5 implementation (2026-10-29):

- Explicit `generic-json` configuration now advertises `Features.Functions` and
  implemented provider support. Model tool-training support remains unknown and
  unverified. `auto` and `none` preserve conservative capability reporting; no
  native tool profile is enabled by this phase.
- Requests snapshot function names, descriptions, schemas, modes, multiple-call
  settings, historical calls, and structured/content-bearing results before queuing.
  Backend options contain fresh non-invocable declarations only. The provider never
  invokes a function; the existing `Conversation` layer retains that responsibility.
- Managed GBNF construction follows the primitive and ordered-object approach in
  pinned llama.cpp revision `c0c7e147e7efa6c5858754b47259ba4880f8a906`'s
  `common/json-schema-to-grammar.cpp`. LLamaSharp's grammar sampler enforces the
  generic envelope, declared/required names, object fields, required fields,
  primitive types, enums/constants, homogeneous arrays, nullable unions, and local
  references. Productive recursive references are supported; external references,
  nested resource IDs, unproductive cycles, excessive nesting, and excessive rule
  counts fail before generation.
- Every complete argument object is validated against its original schema with the
  existing JSON-schema utilities. Constraints handled after generation are recorded
  in `llama.tool_validation_only_constraints`. Duplicate JSON keys, unknown names,
  malformed/truncated envelopes, mode violations, and invalid arguments fail with
  `SimulacrumChatException`. Numeric arguments retain exact JSON values. Only fully
  validated calls escape, with response-scoped stable IDs and `ToolCalls` finish reasons.
- Tool-result-ended histories require complete prior call/result correlation.
  Missing, duplicate, and orphaned results fail before backend creation. Typed calls
  and attachments take precedence over raw framing; multiple historical calls render
  as one envelope. Completed history can continue without its former declarations.
  Structured JSON results retain their types. `TextContent`, `DataContent`, and
  sequences of those result types use the existing ordered attachment preparation,
  request-wide limits, and image/PDF ownership paths.
- Both response modes use the same complete-envelope parser. Generic streaming
  buffers protocol output, preserving calls, IDs, usage, and replay framing through
  existing aggregation. Manual streamed continuation also works. Native streaming
  profiles and the exhaustive split/lifecycle gate remain in Phases 6–7.

Phase 5 fixtures and gate evidence:

- Scripted fixtures are checked in as `GenericFunctionTests.cs`,
  `FunctionSchemaTests.cs`, `FunctionReplayTests.cs`, and
  `GenericFunctionStreamingTests.cs`, reusing the Phase 0–4 generation/media harness.
  `ConversationGateCompletesAutomaticAndManualRoundTrips` exercises the actual
  LLama client and `Conversation`: automatic mode invokes exactly once and consumes
  a structured weather result before returning the final answer; manual mode exposes
  the call with zero invocations, then permits caller invocation and continuation.
  Phase 5 requires no external model fixture or native tool round-trip acceptance.
- Additional `NativeToolGrammarTests` applies compiled GBNF directly to accepted and
  rejected real vocabulary token sequences. It reuses the existing local
  `Llama-3.2-3B-Instruct-bf16` vocabulary with `VocabOnly=true` and zero GPU layers;
  no full weights are loaded. This verifies sampler compatibility and structural
  enforcement without establishing model quality. LLamaSharp/backend packages remain
  **0.30.0**, with the pinned research revisions above. No new dependency or download
  was required.

Phase 5 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Pre-change offline baseline | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "TestCategory=Unit"` | **414 passed**, 0 failed, 0 skipped. |
| Required offline suite, including automatic/manual Conversation gate | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **506 passed**, 0 failed, 0 skipped; 92 new model-free cases. |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **506 passed**, 0 failed, 0 skipped; no llama.cpp/MTMD initialization or default HTTP requests, model paths/cloud credentials unavailable. |
| Additional native grammar sampler verification | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration&FullyQualifiedName~NativeToolGrammarTests"` | **1 passed**, 0 failed, 0 skipped; accepted/rejected envelope, name, multiple-call, optional/nested/nullable, array, and recursive-reference cases verified. |
| AI conversation/context regressions | `dotnet test tests/AI.Tests/AI.Tests.csproj -c Release --no-build --no-restore` | **48 passed**, 0 failed, 0 skipped. |
| Core regressions | `dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore` | **235 passed**, 0 failed, 0 skipped. |
| Solution build | `dotnet build Simulacrum.slnx -c Release --no-restore` | Passed, 0 warnings, 0 errors. |

Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase5-{baseline,unit,offline,native-grammar}.trx`,
`tests/AI.Tests/TestResults/llama-phase5-ai.trx`, and
`tests/Core.Tests/TestResults/llama-phase5-core.trx`.
Remaining Phase 5 failures: **none**. The Phase 5 gate is passed.

### Phase 6 — Native tool profiles

Implement and gate profiles individually:

1. Qwen JSON.
2. Qwen XML, including schema-directed conversion of parameter values.
3. Llama 3.x custom-function JSON.
4. GPT-OSS Harmony.

Port required rendering branches from pinned template references. Keep the existing text renderer for conversations without tool definitions or tool history. Preserve reasoning framing and decode protocol special tokens where required.

**Unit coverage:** template detection, exact rendering fixtures, imported calls without raw framing, JSON/XML dialect distinction, argument types, result correlation, reasoning plus calls, handoff markers, and single-call limitations.

**Gate for each profile:** a matching model completes a native tool round trip with valid arguments and usable results. Unsupported templates remain unadvertised and can use explicit generic configuration.

Phase 6 implementation (2026-10-29):

- Added provider-owned Qwen JSON, Qwen XML, Llama 3.x custom-function JSON and
  GPT-OSS Harmony profiles. `auto` selects only reviewed template fingerprints with
  normalized line endings and corroborating architecture. Explicit native selections
  require the same compatibility match. Renaming models does not affect selection;
  changed/unfamiliar templates remain unadvertised and can opt in to `generic-json`.
  Discovery records the selected profile, template evidence and inferred function
  support. Loaded-client verification rechecks the actual architecture/template and
  refreshes the effective catalog snapshot without claiming verified tool-training quality.
- Ported the pinned templates' declaration, assistant-call, reasoning, result and
  generation-prefix branches. Conversations without declarations or tool history
  continue through the existing text renderer. Native text/image/PDF prompts share
  ordered attachment rendering and the existing preparation/ownership paths.
  Typed calls, reasoning and attachments survive imported histories and stale raw
  framing. Qwen results use grouped user `<tool_response>` blocks, Llama uses
  `ipython`, and Harmony uses correlated `functions.name` recipients.
- Native `Auto` retains normal generation and validates complete payloads. `None`
  omits declarations and forbids calls. Required modes use native forced prefixes and
  GBNF for declared/required names and supported argument shapes. Required Harmony
  grammar excludes whitespace inside its incomplete recipient header. Qwen profiles
  support multiple calls; the pinned Llama and Harmony templates support one call
  per turn and reject explicit or historical multiple-call requests.
- Shared complete schema validation and stable response-scoped IDs across all profiles.
  Qwen JSON reads the JSON value before its closing tag, including tag-looking quoted
  strings. Qwen XML follows property schemas, local references and union/enum branches
  when converting raw strings, numeric/boolean/null scalars, objects and arrays.
  Qwen3.5's `True`/`False`/`None` and Qwen3.8's JSON spellings are supported.
  Duplicate fields/parameters, malformed/truncated payloads, unknown names, invalid
  arguments, mode violations and missing Harmony handoffs fail before publishing calls.
  Raw rejected output is available in exception `Data["llama.raw_response"]` for diagnosis.
- Both response modes use the same parser and currently buffer native tool responses
  until validation, preserving reasoning, calls, usage and replay framing. Native
  generation decodes required protocol tokens and retains terminal handoff/EOG pieces
  for validation without counting or evaluating them twice. Incremental native text
  publication and exhaustive split/lifecycle verification remain Phase 7 work.
- Updated legacy native regressions for the newly available function capabilities:
  known reviewed templates advertise functions, and required mode without declarations
  fails request validation. Unsupported templates retain their rejection behavior.

Phase 6 fixtures and profile gates:

- [Tool protocol references](../../tests/LLama.Tests/Fixtures/tool-profiles/README.md)
  pin six exact templates: Qwen3 JSON, Qwen3.5/Qwen3.8 XML, Llama 3.1/3.2 JSON and
  GPT-OSS Harmony. Jinja2 **3.1.6** independently generates 18 checked-in initial,
  call/result replay and history-only prompts from `request.json` through
  `Create-ToolFixtures.py`. Template SHA-256 values and source revisions are recorded
  beside the fixtures; no model, network or native library is needed for these checks.
- [Native model manifest](../../tests/LLama.Tests/Fixtures/tool-profiles/models.json)
  pins each real-model gate by filename, byte length and SHA-256. The new Qwen JSON
  fixture is **Qwen3-1.7B-Q8_0**, from `Qwen/Qwen3-1.7B-GGUF` revision
  `90862c4b9d2787eaed51d12237eafdfe7c5f6077`, **1,834,426,016 bytes**, SHA-256
  `061b54daade076b5d3362dac252678d17da8c68f07560be70818cace6590cb1a`.
  `Download-QwenJsonFixture.ps1` acquires and verifies it explicitly; it was added
  under the existing `LLAMA_MODELS_PATH` catalog, outside the repository.
- Qwen XML reuses the Phase 3 **Qwen3.5-4B-Q4_K_M** model and repository revision,
  with vision disabled. Llama uses the existing **Llama-3.2-3B-Instruct-bf16**
  (**6,433,688,032 bytes**, SHA-256
  `565afd3802b4663635cfa8826f276ae380262299962def140b72fa701cbc060e`).
  Harmony uses the existing **gpt-oss-20b-bf16** (**13,792,638,656 bytes**, SHA-256
  `aab205256a9b6361e410c24de3086e30f907092ca6f9ba8cd4b22c8a2b025778`).
  These two local GGUF conversion revisions are unavailable; their file hashes are
  the pinned fixture revisions. The Harmony template also matches OpenAI's reference
  at revision `6cee5e81ee83917806bbde320786a8fb61efebee`.
- Native gates use **8,192-token** contexts, full GPU offloading, temperature **0**,
  and seed **42**, with LLamaSharp/backends **0.30.0** and the pinned llama.cpp
  revision above. Each profile returns a validated `weather(city="Seattle")` call
  without provider invocation. The test explicitly invokes the function and replays
  its correlated structured result. Both required modes also return valid calls,
  and the entire sequence runs in both response modes.

| Profile | Native Auto call usage (input/output) | Usable result and continuation | Profile gate |
|---|---|---|---|
| Qwen JSON | 214/119 | Weather plus `ORCHID742`; required-any/named calls both use 17 output tokens | **Passed** |
| Qwen XML | 339/26 | Weather plus `ORCHID742`; required-any/named calls both use 24 output tokens | **Passed** |
| Llama 3.x JSON | 241/16 | Rain and 17 degrees; a follow-up reads `ORCHID742` from the preserved result, usage 200/5; required calls use 16 output tokens | **Passed** |
| GPT-OSS Harmony | 191/139 | Analysis, a function recipient and handoff; final `ORCHID742`, usage 323/8; required-any/named calls use 13/19 output tokens | **Passed** |

Phase 6 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Pre-change offline baseline | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "TestCategory=Unit"` | **506 passed**, 0 failed, 0 skipped. |
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **548 passed**, 0 failed, 0 skipped; 42 new model-free cases. Final parser edge-case guards rechecked with `--no-build --no-restore`: **548 passed**. |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **548 passed**, 0 failed, 0 skipped; no llama.cpp/MTMD initialization or default HTTP requests. |
| Individual native profile gates and grammar checks | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~NativeToolRoundTripTests\|FullyQualifiedName~NativeToolGrammarTests"` | **9 passed**, 0 failed, 0 skipped; four real-model round trips and five grammar sampler checks. |
| Full native regression | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration"` | **106 passed**, 0 failed, 0 skipped, in **6 min 30 sec**; all text/image/PDF/lifetime regressions and all native tool gates pass. |
| AI conversation/context regressions | `dotnet test tests/AI.Tests/AI.Tests.csproj -c Release --no-build --no-restore` | **48 passed**, 0 failed, 0 skipped. |
| Core regressions | `dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore` | **235 passed**, 0 failed, 0 skipped. |
| Solution build | `dotnet build Simulacrum.slnx -c Release --no-restore` | Passed, **0 warnings**, **0 errors**, including the final parser edge-case guards. |

Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase6-{baseline,unit,offline,native-tools,native}.trx`,
`tests/AI.Tests/TestResults/llama-phase6-ai.trx`, and
`tests/Core.Tests/TestResults/llama-phase6-core.trx`.
Remaining Phase 6 failures: **none**. All four native profile gates and the Phase 6 gate are passed.

### Phase 7 — Streaming, replay, and lifecycle integration

- Share parsing and validation between response modes.
- Buffer tool payloads until the completed response passes validation; publish each call exactly once.
- Continue streaming native answer/reasoning text while withholding protocol markers.
- Buffer the generic JSON envelope until validation, then emit its public content.
- Preserve raw framing and call IDs through existing stream aggregation.
- Retain the existing manual tool behavior for streamed `Conversation` turns.

**Unit coverage:** every split point across markers and payloads, Unicode/escaped strings, multiple calls, stream/non-stream equivalence, replay, malformed terminal output, early disposal, bounded-channel cancellation, queued requests, and cleanup after failure.

**Gate:** equivalent scripted generations produce equivalent public content, IDs, arguments, usage, and finish reasons. Streamed calls can be executed manually and followed by tool-result continuation.

Phase 7 implementation (2026-10-29):

- Added an incremental native text parser that recognizes Qwen reasoning/call
  framing, Llama JSON call candidates, and Harmony channels, recipients, terminal
  markers, and token aliases. Ordinary native answer/reasoning text streams during
  generation. Incomplete markers, headers, trailing whitespace, split Unicode
  surrogate pairs, and executable payloads remain private until they are resolved.
  Llama JSON-looking output, including JSON after reasoning, waits for complete
  parsing because the unframed dialect can represent either a call or an answer.
- Both response modes use the existing complete protocol parser and original-schema
  validation. Streaming publishes only the remaining public text and validated
  calls after successful generation and resource cleanup. Each call is emitted
  once; an invalid later call prevents publication of every call in the response.
  Generic JSON envelopes continue to buffer completely before public publication.
- Shared framing checks reject incomplete reserved terminal markers, extra content
  after terminal frames, and Harmony frames missing their end marker. Harmony alias
  frames preserve their original replay string without duplicating the prompt prefix.
  Rejected output retains the existing `llama.raw_response` exception diagnostic.
- Existing aggregation preserves completed raw framing, usage, finish reasons and
  response-scoped call IDs. Streamed `Conversation` turns remain manual: callers
  explicitly invoke single or multiple calls and continue with correlated results.
  Cancellation, early disposal, client disposal, and preparation/cleanup failures
  release the prepared prompt/backend and gate before subsequent requests proceed.

Phase 7 fixtures and gate evidence:

- `ToolStreamingTests.cs` compares every character split and one-character chunks
  with complete parsing across all five protocols. Cases cover Unicode and escaped
  strings, marker-looking JSON arguments, multiple calls, forced prefixes, blank and
  incomplete reasoning, Harmony aliases/channels, call IDs, arguments, usage, output
  limits, finish reasons, raw replay and manual single/multiple-result continuation.
- `ToolStreamingLifetimeTests.cs` exercises unread bounded channels, cancellation
  inside buffered payloads, queued request cancellation and tool snapshots, early
  stream/client disposal, resource failures, conversation rollback and recovery.
  These fixtures reuse the checked-in Phase 0–6 harness and template revisions;
  no external fixture is required by the scripted Phase 7 gate.
- Additional native regressions reuse the Phase 3/4 image/PDF fixtures and Phase 6
  model manifest without changes or downloads. LLamaSharp/backends remain **0.30.0**,
  with the pinned llama.cpp and template revisions recorded above. Native tool
  checks retain 8,192-token contexts, full GPU offloading, temperature 0 and seed 42.

Phase 7 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Pre-change offline baseline | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "TestCategory=Unit"` | **548 passed**, 0 failed, 0 skipped. |
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"` | **730 passed**, 0 failed, 0 skipped; 182 new model-free cases, including the final Llama reasoning/JSON buffering guard. |
| Focused scripted streaming/replay/lifecycle gate | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit&FullyQualifiedName~ToolStreaming"` | **182 passed**, 0 failed, 0 skipped. |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **730 passed**, 0 failed, 0 skipped; no llama.cpp/MTMD initialization or default HTTP requests. |
| Full native regression | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration"` | **106 passed**, 0 failed, 0 skipped, in **6 min 23 sec**; run before the final Llama reasoning/JSON buffering guard, which is covered by the final scripted and focused native rechecks. |
| Final native profile gates and grammar checks | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~NativeToolRoundTripTests\|FullyQualifiedName~NativeToolGrammarTests"` | **9 passed**, 0 failed, 0 skipped, in **1 min 25 sec**, against the final code; all four native profiles complete call/result continuations in both response modes. |
| AI conversation/context regressions | `dotnet test tests/AI.Tests/AI.Tests.csproj -c Release --no-build --no-restore` | **48 passed**, 0 failed, 0 skipped. |
| Core regressions | `dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore` | **235 passed**, 0 failed, 0 skipped. |
| Final solution build | `dotnet build Simulacrum.slnx -c Release --no-restore` | Passed, **0 warnings**, **0 errors**. |

Local TRX evidence is stored under
`tests/LLama.Tests/TestResults/llama-phase7-{baseline,unit,streaming,offline,native,native-tools}.trx`,
`tests/AI.Tests/TestResults/llama-phase7-ai.trx`, and
`tests/Core.Tests/TestResults/llama-phase7-core.trx`.
Remaining Phase 7 failures: **none**. The Phase 7 gate is passed; the implementation
and gate evidence are recorded in this commit.

### Phase 8 — Combined acceptance, packaging, and documentation

- Add combined image/PDF/function scenarios, including follow-up questions and tool-result replay.
- Run relevant conversation, context-processing, and SQLite replay tests.
- Include new dependencies and native assets in the unified package's existing packaging scheme.
- Update provider and package documentation with configuration, capability evidence, PDF modes, limits, supported profiles, and examples.
- Persist this plan and its completion ledger at the planned destination.

**Gate:** a fresh packaged sample processes an image and scanned PDF, performs a function round trip, and continues the conversation. Offline tests, required native checks, Release build, and package asset checks pass.

Phase 8 implementation (2026-10-29):

- Added ten scripted combined scenarios across all five protocols and both response
  modes. The actual LLama request preparation and `Conversation` APIs preserve image
  and scanned-PDF order, selected pages, stable call IDs, and structured results through
  an actual SQLite database reopen. A follow-up without declarations uses the real
  context builder and reasoning-strip processor, retains the stored transcript, and
  disposes every prepared prompt, document, image, embedding, and backend. The temporary
  database's own connection pool is cleared for deterministic Windows cleanup.
- Added a shared public-API combined native scenario, compiled by the native tests and
  a standalone NuGet-only console sample. It loads the verified Qwen3.5 vision pair
  with `qwen-xml`, reads a red-square image plus an image-only scanned PDF page, returns
  validated `record_observation` arguments, explicitly invokes the function once,
  consumes its correlated structured receipt, and answers a follow-up without current
  declarations. The sequence runs in both response modes; the sample checks usage,
  finish reasons, call identity, effective flags, and verified capability services.
- Added SkiaSharp, PdfPig, and PDFtoImage to the unified package's explicit dependency
  list. Backend `PrivateAssets="none"` allows CUDA13 build assets to reach consumers,
  preserving the native runtime tree. Pack excludes inherited backend `Content` items
  that otherwise flatten/repack native files and produce duplicate-package warnings.
  Provider/core assembly and symbol bundling remains in the existing scheme.
- Added the NuGet README and packaged provider/setup references. Updated documentation
  for local setup, configuration and capability evidence, PDF modes/limits, profiles,
  incremental native streaming, manual/automatic invocation, SQLite replay, combined
  examples, native backend requirements, and reproducible acceptance commands.
- Extracted package validation into `scripts/Test-Package.ps1` and added
  `scripts/Test-LLamaPackage.ps1`. The latter packs a unique local version, copies the
  sample into a fresh directory, restores only NuGet dependencies, checks assets, and
  publishes/executes it. External dependency caches may be reused; the unique package
  version and no-project-reference check prevent stale unified-package/source reuse.
  The publish workflow runs the shared validator and fresh-consumer checks with
  `-SkipNative`; native acceptance remains a separate local-fixture gate.

Phase 8 fixtures and packaged acceptance evidence:

- No new model or media fixture was downloaded or changed. The combined native scenario
  reuses `unsloth/Qwen3.5-4B-GGUF` revision
  `e87f176479d0855a907a41277aca2f8ee7a09523`, pinned in
  [qwen3.5-4b.json](../../tests/LLama.Tests/Fixtures/qwen3.5-4b.json): model SHA-256
  `00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4`, projector SHA-256
  `cd88edcf8d031894960bb0c9c5b9b7e1fea6ebee02b9f7ce925a00d12891f864`.
  Both are verified by byte length and SHA-256 before native acceptance loading.
- The checked-in image SHA-256 is
  `fe4b730b7379b8e919c089e4832c2c017ca54ced5f14e524d7613ef01f0369b9`;
  `pdf-pages.pdf` SHA-256 is
  `4d2a1455ac203b13ff6655723cfc6cb5f52bdd4614c394179006c0dcdea986b5`.
  Selected page 2 has no extractable text and visibly prints **ORCHID 742**.
  The initial sample assertion omitted that printed space; correcting the expected
  fixture text made both native modes pass without changing provider behavior.
- The fresh packaged sample returned exactly
  `record_observation(color="red", shape="square", access_code="ORCHID 742")`,
  with **1,006/56** input/output tokens in each mode. Correlated result replay returned
  **ACCEPTED915** at **821/6** tokens. The follow-up recalled the **red square** and
  numeric code **742** at **820/23** tokens. Full GPU offloading, an 8,192-token context,
  temperature 0, and seed 42 match the native test scenario. LLamaSharp/backends remain
  **0.30.0**, with the pinned llama.cpp/template revisions from earlier phases.
- Package checks verify all ten bundled assemblies and PDBs, documentation and dependency
  versions; restored PDFium/Skia native assets for Windows/Linux/macOS x64 and ARM64;
  restored Windows/Linux x64 CUDA/MTMD files; and the published Windows x64 media/CUDA
  runtime layout. The fresh consumer first exposed missing published backend binaries;
  allowing backend build assets to flow fixed the defect. Windows x64 native execution
  is verified; other media RIDs are checked for asset availability only.

Phase 8 validation (Release, 2026-10-29):

| Check | Command | Result |
|---|---|---|
| Pre-change offline baseline | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "TestCategory=Unit"` | **730 passed**, 0 failed, 0 skipped. |
| Focused scripted combined/SQLite/context gate | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~CombinedAcceptanceTests&TestCategory=Unit"` | **10 passed**, 0 failed, 0 skipped. |
| Required offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit"` | **740 passed**, 0 failed, 0 skipped. |
| Guarded offline suite | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings` | **740 passed**, 0 failed, 0 skipped; no llama.cpp/MTMD initialization or default HTTP requests, model paths/cloud credentials unavailable. |
| Combined native media/tool gate | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~NativeCombinedAcceptanceTests"` | **2 passed**, 0 failed, 0 skipped. |
| Full native regression | `dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "TestCategory=NativeIntegration"` | **108 passed**, 0 failed, 0 skipped, in **6 min 51 sec**; all four native profile round trips, grammar, text/image/PDF/lifecycle regressions, and both new combined scenarios. |
| Fresh packaged native sample and assets | `./scripts/Test-LLamaPackage.ps1 -ModelsDirectory <pinned-model-projector-directory>` | **Passed**: pack, fresh restore, dependency/media/native asset checks, Windows x64 publish, and both native response modes. Pack/publish treat warnings as errors. |
| AI conversation/context regressions | `dotnet test tests/AI.Tests/AI.Tests.csproj -c Release --no-build --no-restore` | **48 passed**, 0 failed, 0 skipped. |
| Core regressions | `dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore` | **235 passed**, 0 failed, 0 skipped. |
| SQLite regressions | `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj -c Release --no-build --no-restore` | **34 passed**, 0 failed, 0 skipped. |
| Chat sample regressions | `dotnet test tests/Chat.Tests/Chat.Tests.csproj -c Release --no-build --no-restore` | **16 passed**, 0 failed, 0 skipped. |
| Solution build | `dotnet build Simulacrum.slnx -c Release` | Passed, **0 warnings**, **0 errors**. |

Local evidence is stored in `tests/LLama.Tests/TestResults/llama-phase8-{baseline,combined,unit,offline,native-combined,native}.trx`
and `llama-phase8-package.log`, plus `llama-phase8-{ai,core,storage,chat}.trx` under
their respective test projects. The packaged consumer and local feed remain in the
temporary directory printed in the package log for review. Phase 8 implementation
and gate evidence are recorded in this commit, based on `0db6a1d`.

Remaining Phase 8 failures: **none**. The Phase 8 gate and all preceding phase gates
are passed. The completed implementation and its acceptance evidence are persisted
at the planned destination.

## Validation and completion criteria

Run the offline LLama suite after every phase:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"
```

Run native checks at the phases that require them:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration"
```

At final acceptance, build the solution and run affected Core, AI, and storage tests. Cloud integration tests remain separate from the local-provider gates.

Completion requires:

- Text, image, and PDF `DataContent` reaches the model through the correct preparation path.
- Searchable and scanned PDF behavior matches the configured capability.
- Function declarations, validated calls, tool results, and continuation work through existing public chat APIs.
- Streaming aggregation preserves executable calls and replay information.
- Capability reports identify metadata, profile, override, and runtime evidence without claiming verified tool-training quality.
- Context overflow, malformed content, cancellation, and disposal fail predictably without leaking resources.
- Each supported native protocol passes a real-model round trip.
- The plan file records completed gates and their evidence.

Provider parity means equivalent input and function-calling contracts within each model's supported capabilities. Grammar can enforce response structure; model quality still determines whether a valid call is useful.
