# Phase 5 — Discover cloud models without the registry

[Previous phase](04-provider-factories.md) · [Plan](../model-discovery-plan.md) · [Next phase](06-consumer-migration.md)

**Inputs from phases 1 and 4.** Use the common record and snapshot contract when a cloud provider has no configured catalog. Azure stays on the configured path. LLama uses phase 2 local analysis.

## Map provider evidence

Read all pages, validate the response, map each entry to `ModelInfo` and atomically publish the completed immutable snapshot. Remove registry lookups, enrichment and ID-based guesses. Preserve valid IDs and response order, including distinct entries with the same ID.

| Provider | Mapping and regression cases |
|---|---|
| [OpenAI](../../src/Providers/OpenAI) | Return every valid `/v1/models` ID. Preserve ownership and lifecycle metadata when available. Leave operations, limits, dimensions and reasoning unknown without evidence, even for familiar IDs. |
| [Google](../../src/Providers/Google) | Strip the leading `models/` resource prefix once. Include previews. Evaluate `generateContent` and `embedContent` independently on the same record. Keep entries with missing dimensions or limits. Map API limits and thinking evidence directly. |
| [Anthropic](../../src/Providers/Anthropic) | Follow pagination for active models. Keep chat entries regardless of adaptive-thinking support. Map supplied limits, modalities and reasoning without requiring complete metadata. |
| [DeepSeek](../../src/Providers/DeepSeek) | Keep entries with missing limits. Use advertised metadata and documented endpoint behavior. Preserve `api_capabilities`. Remove the unconditional `DeepSeek4` reasoning preset. |
| [OpenRouter](../../src/Providers/OpenRouter) | Keep variants and unsupported endpoints visible. Map operations and advertised protocols from endpoints. Image-only endpoints do not establish chat support. Leave missing output limits unknown instead of substituting context length. |

Distinguish an absent optional field from malformed data. For example, a missing limit is unknown, while a blank required ID or invalid page structure fails the entire discovery. Report errors even on later pages. Respect cancellation throughout pagination and before publishing.

## Cache contract

Keep the existing concurrency behavior in [ModelProvider](../../src/Core/ModelProvider.cs). A successful empty result initializes the cache. Concurrent ordinary first calls share discovery. Each explicit refresh performs its own serialized enumeration. Ordinary reads with a cached snapshot return immediately during refresh. Publish only after complete success.

## Acceptance criteria

Use [provider fixtures](../../tests/Core.Tests/Providers) and [catalog tests](../../tests/Core.Tests/ModelCatalogTests.cs) with controlled responses.

- [x] Each provider passes its row above. A registry-known ID with incomplete remote metadata stays incomplete. No provider discovery path reads `ModelRegistry`.
- [x] An unregistered OpenAI ID appears with unknown support and creates a working client against a mock service. A familiar-looking name alone confirms no operation.
- [x] One Google record advertising both actions works with both factories. An embedding entry without dimensions generates default-width vectors and the catalog stays unchanged.
- [x] Missing optional fields retain valid entries. A malformed later page or cancellation publishes no partial results. A failed first call can retry. A failed refresh preserves the exact previous snapshot.
- [x] Tests count one enumeration for concurrent initial reads, including an empty result, and one per serialized refresh. During a blocked refresh readers immediately receive the old snapshot. Successful replacement leaves earlier snapshots unchanged.

Verified with 2,740 Core unit tests, 828 AI tests, 57 chat sample tests, and 541
SQLite storage tests. The Release test solution builds without warnings. Controlled
responses cover partial metadata, duplicate IDs, previews, endpoint protocols,
later-page failures, cancellation, retries, and immutable refresh snapshots. An
unknown OpenAI ID completes a mock request; one Google descriptor supports both
factories and returns service-default embedding dimensions without changing the
catalog. Live discovery fixtures were updated and compiled; verification used
offline responses.
