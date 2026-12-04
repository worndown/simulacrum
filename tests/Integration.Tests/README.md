# Live conversation integration tests

Run from the repository root with .NET 10 or later. Select these live tests explicitly;
they send billable cloud requests or load native GGUF models. Conversation cases are tagged
`ConversationIntegration` and either `CloudIntegration` or `NativeIntegration`.

```powershell
dotnet test tests/Integration.Tests/Integration.Tests.csproj --filter "TestCategory=ConversationIntegration&TestCategory=CloudIntegration"
dotnet test tests/Integration.Tests/Integration.Tests.csproj --filter "TestCategory=ConversationIntegration&TestCategory=NativeIntegration"
# One cloud model, including all its data-driven scenarios:
dotnet test tests/Integration.Tests/Integration.Tests.csproj --filter "TestCategory=ConversationIntegration&Name~gpt-6.1-terra"
```

Cloud rows require `AZURE_OPENAI_API_KEY` and `AZURE_OPENAI_ENDPOINT` (with the
`gpt-5.4-mini` deployment), `OPENAI_API_KEY` (`gpt-6.1-terra`), `ANTHROPIC_API_KEY`
(`claude-haiku-5-5`), `GEMINI_API_KEY` (`gemini-3.8-flash`), `DEEPSEEK_API_KEY`
(`deepseek-flash`), and `OPENROUTER_API_KEY` (`qwen/qwen3.8-27b`). Each selected row needs only its provider's credentials. The test
environment initializer loads the nearest `.env` above the test output; `SIMULACRUM_TEST_ENV_FILE` can select
another existing file. File entries overwrite process environment values, including empty
values; omit entries that should retain their existing environment values. Selected rows
fail with setup guidance when credentials/models are absent.

Native rows require `LLAMA_MODELS_PATH` containing `Llama-3.2-3B-Instruct-bf16.gguf`
and `Qwen3.5-4B-Q4_K_M.gguf`. Sizes and SHA-256 revisions are pinned in the shared
[fixture manifest](../LLama.Tests/Fixtures/tool-profiles/models.json), copied to the test
output directory. See the [native fixture guide](../LLama.Tests/README.md) for provenance
and acquisition helpers. Tests never download models.
The conversation suite matches local model IDs without regard to case, so the
`Llama-3.2-3B-Instruct-BF16.gguf` filename required by `LLama.Tests` also works here.
Tests explicitly select `llama3-json`/`qwen-xml`, require verified function support, disable vision, use an
8,192-token context and full GPU offloading through the packaged CUDA 13 backend.
Native cases run serially and load one client per case. Sampling uses temperature 0,
seed 42, and 1,024 output tokens. Cloud reasoning matches the existing tool tests.

Each case uses a temporary SQLite database and reopens it between exchanges. Deterministic in-process tools produce receipt codes that the model must recall alongside the original trip code. Coverage includes automatic completion with journaling off/on, request-level streaming with manual tools, and grouped journaled turns.

Manual exchanges allow at most ten model requests; cooperative deadlines are two minutes
per cloud exchange and ten minutes per native exchange. Cancellation, stream abandonment,
manual abort, and OpenAI auto-naming exercise rollback/evidence and separate summary usage.
Failures print request histories, finish reasons, partial updates, tool traces, usage, history, and journal status.

```powershell
dotnet test tests/Integration.Tests/Integration.Tests.csproj --filter "FullyQualifiedName~DiscoveryTests"
```

Discovery tests refresh isolated catalogs and report inconclusive results when API keys are missing. Azure uses the bundled registry and has no live discovery test. For offline conversation/storage checks, see the [build and test commands](../../docs/packages.md#building-and-testing).
