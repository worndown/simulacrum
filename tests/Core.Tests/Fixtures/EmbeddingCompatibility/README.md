# Pre-embedding binary compatibility fixture

`Simulacrum.AI.EmbeddingCompatibilityFixture.dll` was rebuilt with debug information
disabled against the same pre-embedding `Simulacrum.AI.Abstractions` baseline as the
original Phase 0 fixture.
The [manifest](baseline.json) records the baseline Git commit, SDK, assembly identities,
dependency version, SHA-256 hashes, and the confirmed 89/68 test baseline.

The [fixture source](../../../EmbeddingCompatibilityFixture/LegacyImplementations.cs)
implements the original required `IAIProvider` and `IModelInfo` members. It omits
embedding members, operation metadata, and optional chat overloads. It has no SDK
client, network requests, model files, or native dependencies.

The frozen DLL is an intentional checked-in test input. The fixture project is not
referenced by the test project or included in a solution, so normal builds never
recompile or replace it. Only this implementation DLL is copied into the test output;
its abstraction dependencies resolve to the current test host's assemblies. Do not
copy the old abstractions DLL beside it or overwrite the frozen DLL after contracts
change: either action defeats the binary compatibility check.

## Validation and later use

Run from the repository root:

```powershell
dotnet restore tests/Core.Tests/Core.Tests.csproj
dotnet build tests/Core.Tests/Core.Tests.csproj -c Release --no-restore
dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~EmbeddingCompatibilityFixtureTests"
```

The [fixture tests](../../EmbeddingCompatibilityFixtureTests.cs) verify the artifact
hash, absence of embedding implementations, assignability to the current interfaces,
legacy member dispatch, and existing default chat overloads. The Phase 1 tests also
exercise `IModelInfo.Operations`, the empty embedding catalog, and both default
unsupported metadata-based embedding factory overloads on the same frozen
implementation types. These members are supplied by the updated abstractions, not
by the frozen DLL.

To check legacy **source** compatibility separately, build the fixture project:

```powershell
dotnet build tests/EmbeddingCompatibilityFixture/EmbeddingCompatibilityFixture.csproj -c Release
```

This writes to that project's ignored `bin` directory and does not update the frozen
test input. To reproduce the pre-change fixture, use a separate checkout of the
manifest's baseline commit, add the recorded fixture source/project, and run the
manifest's build command there. Preserve the recorded SDK, dependency version, and source files;
the current abstractions must not be used for pre-change reproduction.

## Phase 0 targeted baseline

Both commands passed on the baseline contracts, with no failures or skipped tests:

```powershell
# 89 core/provider tests
dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ModelInfoTests|FullyQualifiedName~ModelCatalogCacheTests|FullyQualifiedName~Providers.OpenAI|FullyQualifiedName~Providers.Google"

# Restore/build the separate LLaMA project first; 68 discovery/cache tests
dotnet restore tests/LLama.Tests/LLama.Tests.csproj
dotnet build tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --settings tests/LLama.Tests/offline.runsettings --filter "FullyQualifiedName~Simulacrum.AI.LLama.Tests.DiscoveryTests|FullyQualifiedName~Simulacrum.AI.LLama.Tests.GgufMetadataReaderTests|FullyQualifiedName~Simulacrum.AI.LLama.Tests.ModelCacheTests"
```

The two new fixture tests are additional to the 89 core/provider baseline. They are
part of the normal offline Core test project and do not require rebuilding the
fixture project.
