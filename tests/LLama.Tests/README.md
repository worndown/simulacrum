# LLama tests and fixtures

Run commands from the repository root. The [provider reference](../../docs/llama.md)
documents configuration and public behavior; this guide covers test prerequisites,
fixture provenance, and regeneration.

## Offline tests

Run the model-free suite with native-model/network guards, as the Verify workflow does:

```powershell
dotnet restore tests/LLama.Tests/LLama.Tests.csproj
dotnet build tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --settings tests/LLama.Tests/offline.runsettings
```

The guards reject llama.cpp/MTMD initialization and default `HttpClient` requests and
replace test-process model paths and cloud credentials. No model or GPU is needed;
image/PDF processor tests use the packaged SkiaSharp/PDFium libraries. Combined replay
tests use temporary SQLite databases.

The settings select only `TestCategory=Unit`, including embedding discovery/cache
tests with metadata-only GGUF fixtures, execution-option, token-limit, and output-contract
checks, and embedding concurrency/cancellation regressions. Native and local-fixture tests stay outside
the default offline run. Restore can access NuGet; the tests need no credentials or weights.

Reranker unit tests also cover metadata-only discovery/cache and both provider factories,
including option and descriptor validation before native loading. Adapter tests cover
prompt preparation, head/label validation, exact prepared-token limits,
native score kinds, top-N ordering, usage, serialized access, cancellation, reset failures,
and disposal using a scripted backend. Tensor-descriptor tests read managed headers only.

## Native tests

Run step 7's Qwen3 rank-head acceptance against the existing pinned 0.6B BF16 GGUF:

```powershell
$env:LLAMA_RERANKING_MODEL_PATH = 'E:\Models\LMStudio\qwen\Qwen3-Reranker-0.6B\Qwen3-Reranker-0.6B-BF16.gguf'
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "FullyQualifiedName~RerankerNativeTests" --results-directory artifacts/reranking-native --logger trx
```

These tests use CPU execution, rank pooling, causal attention, FP32 KV caches, and
disabled flash attention. They compare prompt tokens against Qwen's pinned tokenizer,
and scores against an independently prepared, direct llama.cpp full-prompt evaluation.
They exercise batches 512/512, 32/32, and 64/16 (logical/physical), a 512-token context,
exact 256/257-token boundaries, cancellation between chunks, and recovery. Missing
model paths make the tests inconclusive; tests never download weights.
The tests verify the file length and SHA-256 before native loading, then compare both
native probability outputs against the recorded CPU baseline as well as checking
full-prompt/chunked equivalence. Top-N preserves full prepared-input usage.
The [step 7 validation record](../../docs/local-rerankers-step-7-validation.md) and
[native reference manifest](Fixtures/reranking/qwen3-native-reference.json) record
the model identity, scores, token-fixture indices, reference, tolerance, and execution
constraints. Other exports need their own reviewed manifests before extending this
pinned baseline; 4B/8B metadata discovery remains covered offline.

Nemotron native acceptance is deferred until the next LLamaSharp release. The current
LLamaSharp 0.30.0 and llama.cpp backend lack model support. TODO: inspect the selected
export and add a separate preparation/scoring profile plus token/context/lifetime
reference checks after upgrading. The offline factory regression confirms discovery
does not enable an unimplemented Nemotron profile.

Regenerate the tokenizer fixture using Python's `tokenizers` package:

```powershell
python tests/LLama.Tests/Fixtures/reranking/Create-QwenReference.py
```

This explicit regeneration command fetches only the pinned author's tokenizer JSON.
The checked-in fixture is used without network access during tests.

To verify native default resolution, normalized sequence embeddings, batch/context overflow,
recovery, and a direct LLamaSharp full-batch reference with an existing complete embedding
GGUF declaring supported sequence pooling (Mean, CLS, or Last), run:

```powershell
$env:LLAMA_EMBEDDING_MODEL_PATH = 'E:\Models\embedding\model.gguf'
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "FullyQualifiedName~EmbeddingGeneratorNativeTests"
```

This check uses CPU weights, model/native defaults for pooling and attention, and a
256-token context. It verifies that fresh `ModelParams` leaves both native settings
`Unspecified` and that effective native pooling matches the fixture's declared pooling.
Equal batch and micro-batch sizes of 64 reject an input whose actual tokenizer count
exceeds 64 but fits the context; sizes of 256 accept it and match the full-batch
reference within `1e-5` per component. It skips when the model path is absent; it does
not download models, and a skip leaves native verification outstanding.

Set `LLAMA_MODELS_PATH` to a directory containing the test models, then run:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=NativeIntegration"
```

The full suite expects `Llama-3.1-8B-Instruct-BF16.gguf`, `Llama-3.2-3B-Instruct-BF16.gguf`,
`Mistral-Small-24B-Instruct-2501-BF16.gguf`, `gpt-oss-20b-BF16.gguf`, `Qwen3.8-27B-BF16.gguf`,
`Qwen3-1.7B-Q8_0.gguf`, `Qwen3.5-4B-Q4_K_M.gguf`, and `Phi-4-reasoning-BF16.gguf` files.
Model ID lookup in this suite is case-sensitive, including on Windows. It requests full GPU offloading
and sufficient memory; vocabulary-only checks use zero GPU layers. Models are not downloaded
by tests. Run selected classes with `FullyQualifiedName` filters when only their fixtures
are available.

Run the Phi reasoning regression in both response modes with:

```powershell
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "FullyQualifiedName~LocalClientCapabilitiesTests.PhiReasoning_SeparatesReasoningAndAnswer"
```

Native tool round trips select the fixture by profile and verify lengths and SHA-256 hashes
from [tool-profiles/models.json](Fixtures/tool-profiles/models.json). Its historical source
filenames can use lowercase `bf16`; use the current test filenames above without changing
the pinned bytes. Vision and combined media/tool checks use the model/projector pair in
[qwen3.5-4b.json](Fixtures/qwen3.5-4b.json). Keep that pair together; set
`LLAMA_VISION_FIXTURE_PATH` to its directory to override the vision fixture search.
Missing or mismatched pinned files fail the relevant checks.

Optional acquisition helpers verify the downloaded Qwen fixtures:

```powershell
./tests/LLama.Tests/Fixtures/Download-VisionFixture.ps1 -Destination 'E:\Models\qwen3.5-4b'
./tests/LLama.Tests/Fixtures/tool-profiles/Download-QwenJsonFixture.ps1 -Destination 'E:\Models\qwen3'
```

## Fresh package acceptance

Validate embedding and reranking contracts, legacy interface defaults, and cold/warm
metadata-only discovery from a unique local prerelease package and a fresh consumer:

```powershell
./scripts/Test-EmbeddingPackageConsumer.ps1
./scripts/Test-JournalPackageConsumer.ps1
```

The historical embedding consumer name now covers both capabilities. It binds both
reranking factory signatures, checks public contract/model/service types, preserves
legacy source defaults, loads the hash-checked frozen pre-change implementation DLL
against the freshly packaged abstractions without rebuilding it, and discovers
metadata-only fixtures for Qwen3 0.6B, 4B, and 8B without
operation overrides or embedding dimensions. Denying all fixture reads during warm
initialization proves cache restoration of templates, classifier labels, and detection
metadata. Missing paths, invalid execution settings, and missing classification heads
fail before native loading. The fixtures contain no native-loadable weights.

The script extracts and compiles the complete first C# example from the packaged copy of
[the reranking guide](../../docs/reranking.md#discover-and-rerank) against only the
fresh package, without executing it. Package validation checks reranking documentation,
all bundled assemblies and symbols, dependency versions, and transitive media/backend
assets. The [embeddings guide](../../docs/embeddings.md) describes the embedding checks.
The journal script runs the same consumer against its packed AI package and validates
SQLite, journal, and Markdown backup round trips; Verify CI uses that combined check.
No packages are published and no model is downloaded or loaded. Native scoring
acceptance remains the separate opt-in suite above.

On Windows x64, check package assemblies, symbols, documentation, dependencies, and
native assets without loading models:

```powershell
./scripts/Test-LLamaPackage.ps1 -SkipNative
```

To also execute the combined image/scanned-PDF/function/follow-up scenario in both
response modes, supply the pinned Qwen3.5 model/projector directory:

```powershell
./scripts/Test-LLamaPackage.ps1 -ModelsDirectory 'E:\Models\qwen3.5-4b'
```

The script packs a unique local version, copies the [standalone sample](../../src/Samples/LLamaAcceptance/Program.cs)
to a fresh directory, restores only NuGet dependencies, and publishes for Windows x64.
External dependency caches may be reused; no repository project references are allowed.
It prints the temporary artifact directory for inspection. Asset checks cover PDFium/Skia
on desktop x64/ARM64 and CUDA/MTMD on Windows/Linux x64; native execution covers Windows x64.
The sample remains outside the solution so normal restores do not need a local package.

## Fixture provenance and regeneration

The `.jinja` references under `Fixtures/tool-profiles` are stored as UTF-8 with LF line
endings. Template fingerprints are checked by the provider and tests. Changes require
reviewing the renderer/parser contract and regenerating independent prompt expectations.

| Template | Source |
|---|---|
| `qwen-json.jinja` | `Qwen/Qwen3-1.7B-GGUF`, revision `90862c4b9d2787eaed51d12237eafdfe7c5f6077`, Q8_0 GGUF |
| `qwen-xml.jinja` | `unsloth/Qwen3.5-4B-GGUF`, revision `e87f176479d0855a907a41277aca2f8ee7a09523`, Q4_K_M GGUF |
| `qwen38-xml.jinja` | Local `Qwen3.8-27B-bf16` GGUF; conversion revision unavailable |
| `llama3-json.jinja` | Local `Llama-3.2-3B-Instruct-bf16` GGUF; conversion revision unavailable |
| `llama31-json.jinja` | Local `Llama-3.1-8B-Instruct-bf16` GGUF; conversion revision unavailable |
| `gpt-oss-harmony.jinja` | Local `gpt-oss-20b-bf16` GGUF; matches OpenAI's template at revision `6cee5e81ee83917806bbde320786a8fb61efebee` |

Original templates retain their model licenses: Qwen3/Qwen3.5 and GPT-OSS use Apache 2.0;
Llama references use their respective Llama 3.1/3.2 licenses. The local Qwen3.8 template
is retained as a protocol reference from the configured model. Model hashes and native
dependency revisions are recorded in the JSON manifests rather than duplicated here.

Regenerate tool prompts with Jinja2 3.1.6. The script records declarations, arguments,
reasoning, and results in `request.json`, fixes the rendering date, and produces initial,
call/result replay, and history-only snapshots:

```powershell
python tests/LLama.Tests/Fixtures/tool-profiles/Create-ToolFixtures.py
```

`Fixtures/pdf-pages.pdf` contains searchable delivery text, an image-only scanned code,
a bar chart, a rotated shape, and a blank page. Regenerate it and encrypted variants with
reportlab, pypdf, and Pillow on Windows; the script uses `C:/Windows/Fonts/arialbd.ttf`:

```powershell
python tests/LLama.Tests/Fixtures/Create-PdfFixtures.py
```

Review fixture changes alongside the assertions they support. Dependency-specific
tokenizer and schema-conversion rationale lives beside the implementation in
`LlamaMtmdTokenizer.cs` and `LlamaJsonGrammar.cs`.
