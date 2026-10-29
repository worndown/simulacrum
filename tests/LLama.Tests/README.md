# LLama regression tests

Phase 8 adds `CombinedAcceptanceTests`: all five protocols run in both response modes
with image and scanned-PDF preparation, a manual function round trip, SQLite reopen,
typed call/result correlation, persisted PDF page selection, attachment order/ownership,
and a follow-up through the actual `Conversation` and reasoning-strip context processor.
These cases use scripted image/PDF/native-generation boundaries and a local temporary
SQLite database; no model, GPU, network, or cloud credentials are required.

`NativeCombinedAcceptanceTests` compiles the same public-API scenario as the standalone
[packaged acceptance sample](../../src/Samples/LLamaAcceptance/README.md). It checks the
pinned Qwen3.5 vision model with `qwen-xml`: image plus scanned PDF → validated visual
arguments → explicit invocation → correlated structured receipt → follow-up without
declarations, in both response modes. It uses the existing Phase 3/4 fixture revisions.

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "FullyQualifiedName~CombinedAcceptanceTests"
./scripts/Test-LLamaPackage.ps1 -ModelsDirectory 'E:\Models\qwen3.5-4b'
```

The second command packs a unique version and restores/publishes a fresh consumer
with no project references. Asset checks include managed assemblies, symbols, docs,
dependency versions, PDFium/Skia assets for six desktop RIDs, and CUDA/MTMD restoration
and Windows x64 publish layout. `-SkipNative` runs those packaging checks without models;
it does not pass the complete native Phase 8 gate.

`Unit` tests use scripted generation and image/PDF-processing boundaries. They
require no GGUF files, llama.cpp/MTMD libraries, GPU, network access, or cloud credentials.
Image/PDF processor checks use the bundled SkiaSharp and PDFium native assets.
The original text-generation, usage, streaming, and lifetime assertions are retained.

Run the offline regression gate (required after every phase):

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit"
```

After restoring dependencies once, run with offline guards:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings
```

The settings enable rejection of llama.cpp/MTMD loading and HTTP requests through
the default `HttpClient` proxy. Test-process model paths and cloud credentials are
replaced with unavailable placeholders, including protection against user/machine
credential fallback. Assembly cleanup checks that llama.cpp and MTMD were never initialized.
These guards apply only to this test process.

`ScriptedBackend.PromptFactory` injects owned prepared prompts with independent
input-token usage, context consumption, and returned decoder positions.
`ScriptedPreparedPrompt` tracks images, rendered PDF pages, extracted text, and
resource lifetimes. Image decoding, PDF opening, text extraction, and page rendering
can independently return fixtures, fail, or cancel. Scripted tokens can contain
tool-protocol output. The harness itself does not enable media or tool protocols;
requests opt in through model configuration.

Phase 2 adds `TextAttachmentTests` and `RequestSnapshotTests` for UTF-8 text,
JSON, XML, and CSV attachments in both response modes. They cover mixed part and
history order, names, BOMs, malformed bytes, unsupported media/charsets, original
byte limits, single enumeration, immutable queued requests, and raw replay.
Deterministic rendering/tokenization hooks compare usage, decode positions,
output limits, EOG, and split stop sequences against equivalent expanded text.

Phase 3 adds `ImageInputTests` and `ImageLifetimeTests`. The production image
preparer runs against scripted MTMD embeddings/chunks, checking mixed and historical
images, RGB normalization, limits, BOS, token/position divergence, cancellation,
partial failures, queued snapshots, serialized projector access, and disposal order.
SkiaSharp decoding is exercised with PNG, JPEG, WebP, transparent and corrupt images.

Phase 4 adds `PdfInputTests`, `PdfProcessorTests`, and `PdfLifetimeTests`. They cover
searchable/scanned/mixed/rotated/blank PDFs, corrupt and encrypted files, snapshotted
page selection, combined image/page and byte limits, both PDF modes, exact expanded
prompt equivalence, cancellation, partial cleanup, and early stream disposal.
The tiny checked-in `Fixtures/pdf-pages.pdf` contains delivery text, a scanned code,
a bar chart whose answer is absent from extracted text, a rotated shape page, and a
blank page. Pixel checks verify chart colors, rotation, white background, and bounded
dimensions. Encrypted variants exercise password and empty-password rejection.
`Fixtures/Create-PdfFixtures.py` recreates these files using reportlab, pypdf, and Pillow.

Phase 5 adds `GenericFunctionTests`, `FunctionSchemaTests`, `FunctionReplayTests`, and
`GenericFunctionStreamingTests`. These model-free cases cover all tool modes, declaration
snapshots, local/recursive references, nullable/nested schemas, complete validation,
numeric precision, malformed/truncated responses, multiple calls, result correlation,
content-bearing results, and buffered generic responses. The Phase 5 gate is
`ConversationGateCompletesAutomaticAndManualRoundTrips`: the actual LLama client and
`Conversation` complete request → call → invocation → structured result → final answer;
manual mode exposes the call without provider or conversation invocation. Streaming
manual continuation is also checked. No model fixture is required for this gate.

An additional `NativeToolGrammarTests` check applies the compiled GBNF to real vocabulary
tokens through llama.cpp's grammar sampler, including both accepted and rejected
envelopes, names, primitive/nested argument shapes, optional fields, and local references:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~NativeToolGrammarTests"
```

It reuses the existing local `Llama-3.2-3B-Instruct-bf16` vocabulary with no weight load
or generation. This checks the grammar binding, independently of the scripted gate;
it does not establish model tool-training quality or a native tool round trip.

Phase 6 adds `NativeFunctionTests` for conservative template detection, exact prompt
rendering, dialect/type conversion, imported calls and typed attachments, result
correlation, reasoning/handoff framing, required prefixes, and single-call limits.
`Fixtures/tool-profiles` contains six pinned Jinja templates and 18 independent prompt
snapshots. `Create-ToolFixtures.py` regenerates them with Jinja2 3.1.6; no native model
or network is needed. `NativeToolGrammarTests` also validates native required grammars
against accepted/rejected real vocabulary sequences.

`NativeToolRoundTripTests` gates all four profiles using the SHA-256-pinned models in
`Fixtures/tool-profiles/models.json`. It checks `Auto` → validated call → explicit
invocation → structured result → usable answer, then both required modes, in both
response modes. Llama 3 also answers a follow-up about the result's verification code.
Each client uses an 8,192-token context and full GPU offloading; vision is disabled
for these tool-only gates. Missing or mismatched fixtures fail the gate.

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~NativeToolRoundTripTests"
```

The new Qwen JSON fixture is Qwen3-1.7B-Q8_0 (1,834,426,016 bytes). Download it with
`Fixtures/tool-profiles/Download-QwenJsonFixture.ps1 -Destination <catalog-subdirectory>`.
The other three models reuse existing catalog fixtures. All must be discoverable
under `LLAMA_MODELS_PATH`; template provenance and model hashes are recorded beside
the fixtures. Model quality remains separate from protocol compatibility.

Phase 7 adds `ToolStreamingTests` and `ToolStreamingLifetimeTests`. Every character
split and one-character chunks are compared with complete parsing for all five
protocols, including Unicode, escaped/marker-looking arguments, multiple calls,
forced prefixes, reasoning, and Harmony token aliases. Scripted generations check
content, response-scoped call IDs, usage, stopping reasons, and raw replay through
the existing aggregator. Streamed `Conversation` turns expose calls for manual
execution and continue with correlated single or multiple results. Native answer
and reasoning deltas arrive during generation; generic envelopes and all calls
remain private until complete validation. Malformed terminal output, unread bounded
channels, cancellation, queued snapshots, disposal, preparation/cleanup failures,
and conversation rollback are exercised without model files.

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit&FullyQualifiedName~ToolStreaming"
```

Run the PDF native gate with the same pinned Qwen fixture and the existing text-only
`Llama-3.2-3B-Instruct-bf16` model:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~Pdf"
```

`NativeImageTests` reads the scanned PDF code, answers a chart-height/color question,
and continues PDF-bearing history in both response modes. `LocalClientCapabilitiesTests`
checks native searchable-PDF output and usage against expanded text in both modes,
and verifies that scanned pages are rejected by a text-only client.

The required native image gate uses the pinned model/projector pair and SHA-256
hashes in [Fixtures/qwen3.5-4b.json](Fixtures/qwen3.5-4b.json). If you already have
`Qwen3.5-4B-Q4_K_M.gguf` and its matching `mmproj-F16.gguf` together in a directory
under `LLAMA_MODELS_PATH`, run the gate directly:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~NativeImageTests"
```

The tests search `LLAMA_MODELS_PATH` recursively for that model and use the projector
beside it, explicitly selecting the pair even if the directory contains other models.
`LLAMA_VISION_FIXTURE_PATH` optionally overrides the search root for fixtures stored
elsewhere or to disambiguate duplicate model files. No download is performed by the
tests. `Fixtures/Download-VisionFixture.ps1` remains an optional helper for machines
that do not already have the pinned files.

Missing or changed files fail the gate. `NativeImageTests` describes the checked-in
red-square and blue-circle images, accepts both together, and continues image-bearing
history in both response modes. It also checks text generation on the vision client,
incompatible projector rejection, and exact MTMD/vocabulary tokenization equivalence
without implicit BOS, EOS, or NUL tokens. The incompatible-pair check uses the existing
local `Llama-3.2-3B-Instruct-bf16` model from `LLAMA_MODELS_PATH`.

Phase 1 adds generated metadata-only GGUF fixtures in `GgufTestFiles.cs`. They
contain no vocabulary or tensor data, so discovery cannot depend on native loads.
`GgufMetadataReaderTests` checks malformed/truncated inputs, bounds, and array
skipping. `DiscoveryTests` covers projector exclusion, pairing, sidecar and
override precedence, immutable reports, and effective client/catalog snapshots.

Run the local Phase 1 discovery check separately to verify that native libraries
remain uninitialized, followed by the optional native text-client smoke test:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~LocalDiscoveryTests"
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration&FullyQualifiedName~LocalClientCapabilitiesTests"
```

The discovery check uses the five existing local model IDs documented in the
plan. The client smoke tests use `Llama-3.2-3B-Instruct-bf16`, check effective
services and catalog refresh, and generate one token in each response mode.
The Phase 2 attachment smoke test reads a CSV city and compares native output
and usage against the equivalent rendered text in both response modes.

`NativeIntegration` tests load local models or vocabularies. The test project pins
`LLamaSharp.Backend.Cpu` to the same 0.30.0 version as LLamaSharp as a fallback.
The native harness retains LLamaSharp's default GPU backend selection and requests
full layer offloading (`gpuLayerCount: -1`). Vocabulary-only loads use zero GPU
layers. The model-free offline suite is isolated through categories and its native
loading guard. Set
`LLAMA_MODELS_PATH` to the directory containing the named GGUF fixtures, then run:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration"
```

Native tests remain separate from the Phase 0 gate. Required fixture revisions and
gate evidence are recorded in [the implementation plan](../../docs/plans/llama-multimodality-function-calling.md).
