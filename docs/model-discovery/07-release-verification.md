# Phase 7 — Verify the coordinated release

[Previous phase](06-consumer-migration.md) · [Plan](../model-discovery-plan.md)

**Inputs from phases 1–6.** Complete the earlier checklists on the same revision. Verify the SDK and its consumers as one release. The earlier focused baseline of 221 tests is historical context. Judge this change by scenario coverage and the full suite results.

## Verification commands

Follow the [Verify workflow](../../.github/workflows/verify.yml) and [package guide](../packages.md) on Windows x64 with the .NET 10 SDK, PowerShell 7.3 or later and NuGet access for restore. The offline test runs require no cloud credentials, GGUF downloads or GPU.

```powershell
dotnet restore Simulacrum.Tests.slnx
dotnet build Simulacrum.Tests.slnx -c Release --no-restore
dotnet test Simulacrum.Tests.slnx -c Release --no-build --no-restore
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=Unit"

dotnet restore tests/LLama.Tests/LLama.Tests.csproj
dotnet build tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --settings tests/LLama.Tests/offline.runsettings

./scripts/Test-PackageConsumers.ps1
```

Run the [package check](../../scripts/Test-PackageConsumers.ps1) from a clean checkout. It builds a fresh local AI and SQLite package pair, recompiles consumer projects and checks the packaged examples and client assemblies. Keep live cloud calls and opt-in native inference separate from these offline checks.

## Acceptance criteria

- [ ] The Release build, repository offline tests and integration unit subset pass. Record results for the tested revision, including failures or skips that affect required scenarios.
- [ ] The separate LLama offline suite passes, including local discovery, incomplete-metadata rejection before native initialization and verified capability updates.
- [ ] Fresh package consumers pass with the updated guide examples, minimal custom provider, embedding and reranking calls, mocked client requests and existing storage checks.
- [ ] Review the integrated results against phases 3–6. Confirm that a new cloud ID works with discovery disabled, discovery retains uncertain models, both overloads produce equivalent requests, and the sample can reopen the selected route.
- [ ] The same release includes the revised public contracts, implementations, migration guidance, sample and package consumers. No phase requires publishing an intermediate SDK.
