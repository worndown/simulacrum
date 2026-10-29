# Packaged local LLama acceptance

This standalone `net10.0` console sample references only the `Simulacrum.AI` NuGet
package. It is intentionally outside the solution so normal repository restores do
not require a locally packed version.

On Windows x64 with the pinned Qwen3.5-4B model/projector and a compatible CUDA GPU:

```powershell
./scripts/Test-LLamaPackage.ps1 -ModelsDirectory 'E:\Models\qwen3.5-4b'
```

The directory must contain the exact files pinned in
[qwen3.5-4b.json](../../../tests/LLama.Tests/Fixtures/qwen3.5-4b.json). The sample verifies
their byte lengths and SHA-256 hashes before loading them. It uses the checked-in
red-square image and page 2 of `pdf-pages.pdf`, an image-only scan with `ORCHID 742`.
No models are downloaded.

Each response mode performs the same sequence:

1. Load the verified vision model with the native `qwen-xml` profile, an 8,192-token
   context, full GPU offloading, temperature 0, and seed 42.
2. Read the image and scanned PDF together and generate `record_observation` arguments.
3. Verify the red square and scanned code, then explicitly invoke the function once.
4. Replay its correlated structured result and require the answer to contain `ACCEPTED915`.
5. Continue without declarations and ask about the historical image and scanned code.

The script packs a unique prerelease version into a local feed, copies the sample to
a fresh temporary directory, restores from that feed plus NuGet.org, checks package
assemblies/symbols/docs and transitive native assets, and publishes for `win-x64`.
Existing external dependency caches may be reused; the unique unified-package version
and absence of project references prevent stale package or repository-output reuse.
Artifacts remain in the printed temporary directory for inspection. `-SkipNative`
runs packaging and asset checks without loading a model.

[AcceptanceScenario.cs](AcceptanceScenario.cs) uses only public APIs and is also
compiled into the native test harness. [CombinedAcceptanceTests](../../../tests/LLama.Tests/CombinedAcceptanceTests.cs)
separately cover all five protocols with scripted media, SQLite reopen, selected pages,
tool identity/results, and follow-up context processing. The complete gate evidence
lives in [the implementation plan](../../../docs/plans/llama-multimodality-function-calling.md).
