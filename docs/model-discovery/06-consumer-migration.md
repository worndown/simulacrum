# Phase 6 — Migrate the chat sample and SDK consumers

[Previous phase](05-cloud-discovery.md) · [Plan](../model-discovery-plan.md) · [Next phase](07-release-verification.md)

**Inputs from phases 1–5.** The sample can now choose between a discovered record and a manually supplied cloud ID. Migrate the full path from configuration to sending a request, then update examples and package consumers.

## Selection and execution

In the [chat sample](../../src/Samples/Chat), replace registry membership checks in `ChatModelCatalog`, `ChatSettings` and `ChatApplication`. Let callers supply a manual ID without discovery. For interactive discovery, collect the connection information before listing models. Keep manual entry available when the catalog is empty or unavailable, including unconfigured Azure discovery.

```csharp
IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();

// Models confirmed to support chat.
var confirmed = models.Where(
    m => m.Supports(ModelOperations.Chat) == true);

// Models that may be used for chat, including unknown support.
var candidates = models.Where(
    m => m.Supports(ModelOperations.Chat) != false);
```

Show unknown support explicitly. Preserve distinct entries and select the actual record by position when IDs repeat. For a model advertising both operations on a host implementing both, use the same selection without casts.

```csharp
ModelInfo model = models[selectedIndex];
using IChatClient client = provider.GetChatClient(model);
using var generator = provider.GetEmbeddingGenerator(model);
var vectors = await generator.GenerateAsync(["Hello"]);
```

Callers can also choose a named definition directly.

```csharp
using var client =
    provider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);
```

- Persist the exact cloud ID and explicit protocol choice. Restore them without a registry check. Explain that Azure deployments formerly routed by publisher may need an explicit Messages or Chat Completions setting.
- Keep local selection by file path and local context checks. Manual cloud entry must never bypass LLama validation.
- Review `CreateTurnOptions` and auxiliary requests such as title generation. Remove implicit reasoning and format choices from default cloud turns. Provide a way to pass a caller-selected budget through to requests that require one, including title generation when enabled. Surface missing required settings without inventing defaults.
- Update [README](../../README.md), [packages](../packages.md), [embeddings](../embeddings.md), [reranking](../reranking.md), [LLama](../llama.md), [conversations](../conversations.md), XML documentation and release notes for the breaking API. Explain how to recompile custom providers and replace subtype filters, `MaxTokens` and legacy service lookups.
- Update the [package consumer](../../tests/EmbeddingPackageConsumer), [minimal provider](../../tests/EmbeddingCompatibilityFixture), [packed client tests](../../tests/OpenAIResponses.Package.Tests) and [integration fixtures](../../tests/Integration.Tests). Keep the example block selections in [Test-PackageConsumers.ps1](../../scripts/Test-PackageConsumers.ps1) aligned with the shipped guides.

## Acceptance criteria

- [x] [Chat tests](../../tests/Chat.Tests) show confirmed and unknown candidates, label unknown support, exclude confirmed non-chat entries from chat candidates and allow manual IDs independently of this list.
- [x] Manual entry and reopening saved settings work with zero discovery calls, including an arbitrary Azure deployment. A saved explicit protocol survives a restart. Local duplicate IDs remain distinguishable by file path.
- [x] The interactive picker lists models after connection setup and handles unavailable or empty catalogs. An SDK consumer uses one dual-operation record for both operations without casts.
- [x] Ordinary cloud turns send only requested settings. A Messages route requiring a budget receives the caller's value on each enabled request path. Missing required input produces actionable feedback.
- [x] The migration examples cover ID-only and descriptor use, optional `GetService(typeof(ModelInfo))`, nullable metadata and local requirements. Consumer sources use the new contract and are ready for verification against freshly built packages.

## Verification

- `dotnet test Simulacrum.Tests.slnx -c Release /p:TreatWarningsAsErrors=true`: 4,884 passed, including 67 Chat tests.
- `dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=Unit" /p:TreatWarningsAsErrors=true`: 11 passed.
- `scripts/Test-PackageConsumers.ps1`: fresh AI/SQLite packages passed package checks, 113 packed client tests, compiled guide examples, embedding/reranking consumers, and journal/backup consumers. The packed test project now includes its required Anthropic helper source.
