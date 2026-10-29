# LLama regression tests

`Unit` tests use scripted generation and image/PDF-processing boundaries. They
require no GGUF files, native libraries, GPU, network access, or cloud credentials.
The original text-generation, usage, streaming, and lifetime assertions are retained.

Run the offline regression gate (also required for Phase 1):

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
credential fallback. Assembly cleanup checks that no native library was initialized.
These guards apply only to this test process.

`ScriptedBackend.PromptFactory` injects owned prepared prompts with independent
input-token usage, context consumption, and returned decoder positions.
`ScriptedPreparedPrompt` tracks images, rendered PDF pages, extracted text, and
resource lifetimes. Image decoding, PDF opening, text extraction, and page rendering
can independently return fixtures, fail, or cancel. Scripted tokens can contain
tool-protocol output; parsing and exposing executable calls belong to later phases.
Public attachment/tool support is unchanged by this harness.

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
plan. The client smoke test uses `Llama-3.2-3B-Instruct-bf16`, checks effective
services and catalog refresh, and generates one token in each response mode.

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
