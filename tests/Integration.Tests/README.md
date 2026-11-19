# Live conversation integration tests

Run from the repository root with .NET 10 or later. Select these live tests explicitly;
they send billable cloud requests or load native GGUF models. The new cases are tagged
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
(`deepseek-flash`), and `OPENROUTER_API_KEY` (`qwen/qwen3.8-27b`). The existing test
environment initializer loads the root `.env`; `SIMULACRUM_TEST_ENV_FILE` can select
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

Each case owns a temporary SQLite database with connection pooling disabled, disposes
scopes/providers before cleanup, and reopens the database with a new provider between
user exchanges. Tools execute deterministic in-process fixtures for Issaquah on
2026-05-19/20; fixed receipt codes originate only in tool results. Automatic completion
runs with journaling off/on, legacy streaming invokes tools explicitly per request, and
manual journaled exchanges group all requests into one committed turn. Recall verifies
both tool receipts and the original trip code after reopening.

Manual exchanges allow at most ten model requests; cooperative deadlines are two minutes
per cloud exchange and ten minutes per native exchange. Cancellation, stream abandonment,
manual abort, and OpenAI auto-naming exercise rollback/evidence and separate summary usage.
Failures print provider/model, request histories, finish reasons, partial update counts,
tool trace, usage, persisted transcript, and journal statuses.

```powershell
dotnet build Simulacrum.slnx
dotnet test tests/AI.Tests/AI.Tests.csproj --no-build
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --no-build
```
