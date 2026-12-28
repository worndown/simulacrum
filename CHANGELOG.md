# Changelog

## [Unreleased]

- **Breaking API change.** Removed `SimulacrumException`. `SimulacrumChatException` now derives directly from `Exception` and retains its constructors and provider/model diagnostics. Unsupported reasoning settings and Chat Completions response formats use `NotSupportedException`. Local projector setup uses standard argument, missing-file, unsupported-feature, and loading exceptions across chat, embeddings, and reranking. Update exception handlers and recompile consumers. See [exception migration](docs/packages.md#migrating-exception-handlers).
- **Breaking API change.** Unified model metadata in immutable `ModelInfo`, replacing `IModelInfo`, chat/embedding/reranking subtypes, `MaxTokens`, and legacy model service lookups. Recompile custom providers with `Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)` and shared descriptor factories. Filter with nullable `Supports` flags; `!= false` includes unknown chat candidates. See [consumer migration](docs/packages.md#migrating-model-consumers).
- **Breaking API change.** Renamed `IAIProvider` to `IModelProvider`, `IAIProviderFactory` to `IModelProviderFactory`, and `AIProviderFactory` to `ModelProviderFactory`. Update application, custom provider, factory, dependent-library, reflection, and stored type-name references and recompile. Existing binaries referencing the removed types are incompatible; no aliases or wrappers are provided. Internally, `AIProvider` is now `ModelProvider`, and the OpenAI, Azure, Anthropic, Google, DeepSeek, LLama, and OpenRouter implementations use `{Vendor}ModelProvider` names. Frozen-binary compatibility checks and their recorded DLL/manifest have been removed; recompiled source-contract tests cover provider defaults against current abstractions and fresh packages.
- Cloud factories accept exact IDs or descriptors without discovery or registry membership. Connection options select the protocol; metadata does not change requests. Cloud discovery preserves unknown metadata and distinct records, including multiple operations. Azure deployments formerly routed by publisher may require explicit Messages or Chat Completions.
- Cloud turns send only requested inference settings. Messages requires caller-supplied `ChatOptions.MaxOutputTokens`, including title generation through `CreateSummarizer(options)`. Model metadata services are optional on ID-only clients. Local LLama still requires complete descriptors, file paths, and validated execution options.
- Migrated the Chat sample to connection-first discovery, confirmed/unknown candidate labels, positional duplicate selection, manual IDs, saved protocols and budgets, and optional `--generate-title`. Saved cloud settings reopen without discovery; local file identity and validation remain enforced.
- **Breaking API change.** Replaced `SupportedModels`, `SupportedEmbeddingModels`, `SupportedRerankingModels`, and `RefreshModelsAsync` with `Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)`. Recompile custom providers and consumers. The first call discovers models; subsequent calls reuse one immutable snapshot, including successful empty results. Pass `refresh: true` for fresh discovery. Select models with nullable `ModelInfo.Supports` flags. Factory signatures now use the shared descriptor.
- Discovery preserves order and distinct entries with duplicate IDs, includes multi-operation descriptors once, shares concurrent initial discovery, and serializes every explicit refresh. Cached reads return immediately during refresh; failure or cancellation preserves the previous snapshot and allows unsuccessful first discovery to retry. LLaMA chat capability updates preserve other entries and old snapshots and do not initialize an undiscovered cache.
- Model catalogs now live only in memory per provider instance. The SDK leaves existing cache files untouched. Applications control persistence, expiration, and offline access.

- Discovering and loading of multimodal projectors for LLama reranker models.
- Added support for dimension reduction to local LLama embedding models.

## [1.7.2] - 2026-12-10

- Added vision projector discovery and loading for local LLama embedding models. Discovery pairs unambiguous sibling GGUF files or uses an explicit `ProjectorPath`. It reports inferred vision support in `llama.capabilities`, and generator creation verifies support when the native backend can load the pair.
- Bumped local catalog snapshots to version 6 so existing catalogs are rescanned for embedding projectors.
- Reverted `System.Drawing.Common` from 11.0.1 to 10.0.16 to avoid pulling in .NET 11's `System.Reflection.Metadata` 11.0.0.

## [1.7.1] - 2026-12-10

- Expanded conversation telemetry to cover initial, streamed, and journaled service turns, including a dedicated `Conversation.Turn.Commit` span for explicit journaled commits. Turn spans distinguish completion, failure, cancellation, early stream disposal, and post-commit errors. The `turns.completed` counter measures confirmed history writes and `model.calls` counts the model responses on those turns, even if usage recording later fails. See [conversation telemetry](docs/conversations.md#telemetry).
- Added tool span outcomes for dispatch, rejection, and journal write failures. The `tool.calls` counter records actual dispatches by registered tool name.
- Suppressed llama.cpp and GGML diagnostics for local chat, embeddings, and reranking. The first native load installs a process-wide log callback that hosts can replace afterward. See [native logging](docs/llama.md#native-logging).
- Updated NuGet dependencies, including Anthropic 13.19.0, Google.GenAI 2.5.0, Microsoft.Extensions.AI.Abstractions 11.1.0, EF Core 10.0.16, ModelContextProtocol 2.4.1, PDFtoImage 6.0.0, and SkiaSharp 4.159.0. Relaxed exact version constraints for EF Core, Microsoft.Extensions.DependencyInjection.Abstractions, SkiaSharp, and System.Drawing.Common.
- Gemini now exposes a supplied `finishMessage` as `google.finish_message` through the updated Google SDK. Google test coverage verifies finish-message preservation on Gemini and Vertex and verbatim pass-through for additional SDK finish reasons. Updated Anthropic streaming I/O and Azure multi-tool test fixtures.

## [1.7.0] - 2026-12-09

- Added separate `SupportedEmbeddingModels` catalogs for OpenAI, Google, and metadata-only local LLaMA discovery. Chat catalogs and existing `AllModels` registries remain chat-only; new `AllEmbeddingModels` registries define three OpenAI models and `gemini-embedding-001`.
- Added `ModelOperations`, `IEmbeddingModelInfo`, immutable `EmbeddingModelInfo`, `Modalities.Vector`, and immutable `LLamaEmbeddingOptions` with context, GPU layer, batch, and micro-batch settings. Local embeddings use model/native defaults for pooling and attention, require supported effective sequence pooling, and retain LLamaSharp's unconditional L2 normalization. Existing model/provider implementations retain default chat/unsupported behavior without new required members or a changed `ModelInfo` constructor.
- Added `LLamaModelOptions.Operations` and `EmbeddingDimensions`, including schema-version-1 sidecar configuration. The embedding catalog includes pooled encoders and explicitly configured embeddings and excludes projectors, rank-pooled models, and incomplete encoders. Version-5 local snapshots restore the chat, embedding, and reranking catalogs. Older snapshots trigger rediscovery.
- Added embedding generation for OpenAI, Google, Azure-hosted OpenAI models, and local LLaMA models through `GetEmbeddingGenerator(IEmbeddingModelInfo)` and Microsoft's `IEmbeddingGenerator<string, Embedding<float>>`. LLaMA also accepts `LLamaEmbeddingOptions`.
- Added the packaged [embeddings guide](docs/embeddings.md), local configuration examples, explicit offline LLaMA CI checks, and fresh prerelease-package API/legacy compatibility verification without credentials, model weights, or publishing.
- Added local text reranking for Qwen3 two-class rank-head GGUF models. Discover models through `SupportedRerankingModels` and create an `IReranker` with `GetReranker`. Results include relevance probabilities and original candidate indices, with optional top-N selection. See the [reranking guide](docs/reranking.md).

## [1.6.0] - 2026-12-04

- Added required `IConversationStore.ExportStoreAsync`, `ImportStoreAsync`, `ExportConversationAsync`, and `ImportConversationAsync` members. Custom store implementations and forwarding wrappers must implement these APIs.
- Added readable Markdown backups with an authoritative encoded payload preserving conversation metadata, original IDs and paths, ordered messages, attachments, reasoning, tool content, and opaque application properties and replay data. Assistant messages containing reasoning label text sections with **Response** to separate them from reasoning. Editing the visible Markdown does not change restored data; usage history and execution journals are excluded.
- Implemented SQLite directory and single-conversation export with consistent batched snapshots, portable filenames, empty folder preservation, archive filtering, staged overwrite-safe publication, and a checksum inventory published last.
- Implemented atomic SQLite restore from individual files, indexed backups, and loose Markdown directories. Imports preserve original identities, restore missing folders and search data, ignore unlisted stale files in indexed backups, validate checksums and safe paths, reject duplicate IDs, and roll back completely on cancellation or failure. No database migration is required.
- Expanded codec and SQLite coverage for export/import/reopen round trips, provider replay, naming collisions, concurrent snapshots, overwrite behavior, malformed inputs, and rollback after writes. Added checked Markdown fixtures with Markdig rendering coverage and packed-package backup/restore verification in pull-request and publishing workflows.
- Raised the SQLite package's default minimum `Simulacrum.AI` dependency to **1.6.0** for the Markdown APIs and codec, and documented coordinated package delivery and backup boundaries.
- Added `IConversationStore.CompactAsync` and SQLite `VACUUM` support to reclaim unused storage without changing persisted data.

## [1.5.6] - 2026-12-03

- Refactored code and namespaces.
- Cleanup up, updated and streamlined documentation.
- Minor bug fixes and improvements.
- Reworked journal package consumer verification workflow.

## [1.5.5] - 2026-12-02

- Added Claude Fable 5.2 and GPT-6.2 Sol/Astra model definitions; replaced deprecated `Gemini4Argon` with Gemini 4 Hydrogen, Neon, and Carbon. Updated Anthropic to 13.15.0.
- Preserved response text, whitespace, signed thinking, and initial Anthropic streaming block content. Improved streamed aggregation to retain native text blocks, reasoning, ordering, and replay data.
- Fixed Anthropic and OpenAI citation metadata, coordinates, and replay. Added Google Search grounding, queries, sources, entry points, and citation attribution, including streaming and persisted-history coverage.
- Fixed streaming refusals, content filtering, blocked prompts, content-free completions, and finish-reason mapping. Preserved native diagnostics, including Anthropic context-window exhaustion and `pause_turn`, and Google error outcomes.
- Surfaced OpenAI Responses provider failures as `SimulacrumChatException`. Changed Anthropic and OpenAI hosted-search failures to return nonfatal diagnostics alongside usable content and completion metadata.
- Fixed Anthropic and OpenAI tool-call finalization: retain unusable or unfinished calls as non-executable diagnostics and preserve valid Chat Completions calls ending with `Stop`. Fixed Google function-result correlation for missing provider IDs, with validation before dispatch and replay after persistence.
- Fixed Google hosted code-execution call/result identities and matching; retained results without output, error outcomes, and replay metadata across JSON and SQLite history.
- Corrected streaming usage retention, Anthropic cached-input and reasoning counts, Google output counts including reasoning, and OpenAI Responses handling of absent usage and usage details.
- Added premature stream termination checks across Anthropic, OpenAI Responses/Chat Completions, and Google, preserving conversation rollback. Expanded response, metadata, conversation, persistence, and lifecycle regressions; added provider review documentation and standardized provider source formatting.

## [1.5.4] - 2026-11-29

- Added Phi-family `<think>` block parsing to the LLama client in streaming and non-streaming responses, separating reasoning from answer text while preserving raw framing for replay. Added regression coverage for template-supplied opening tags, split markers, and output limits.
- Improved local LLama model publisher discovery to use GGUF `general.organization`, falling back to `general.base_model.0.organization` and then `Unknown`, instead of using the model author.
- Preserved publisher capitalization in model metadata and updated built-in publisher identifiers to `OpenAI`, `Anthropic`, `Google`, `DeepSeek`, and `Unknown`. Updated the SQLite schema's default publisher to `Unknown`; callers using case-sensitive publisher comparisons or filters should use the current identifiers.
- Updated Anthropic to 13.14.0, Google.GenAI to 2.2.0, and Microsoft.Extensions.AI.Abstractions to 11.0.1; pinned SkiaSharp to 4.150.1.
- Fixed release versioning so `SimulacrumAiVersion` sets the NuGet version and assembly, file, and informational versions for all six bundled AI assemblies, while `StoragePackageVersion` versions SQLite independently. Updated release workflows and package checks to validate DLL metadata against the package version and Git commit, and documented passing consistent version properties through build and pack.
- Raised the SQLite package's default minimum `Simulacrum.AI` dependency to **1.5.4**.

## [1.5.3] - 2026-11-25

- Fixed a bug when failing to handle `JsonElement` containing numeric function argument leads to exception and function call failure.

## [1.5.1] - 2026-11-21

- Fixed OpenAI Responses tool-result output in both request modes: text and JSON retain their usable values, content lists preserve order and duplicates, other supported values use JSON, and null results retain call correlation. Mixed media uses polymorphic JSON text with the current SDK.
- Regenerate function outputs from the canonical result instead of replaying cached SDK outputs; preserve function-call and signed reasoning replay. Preparation failures stop dispatch without mutating the supplied result.
- Fixed related Anthropic, Gemini, and OpenAI Chat Completions tool-result issues: regenerate canonical results instead of replaying stale SDK outputs, retain null/error diagnostics, and stop dispatch on unsupported or unserializable values. Share text/JSON rendering with Responses while preserving Gemini's native media output and structured values; added payload regressions in both request modes and package-consumer coverage.
- Added deterministic HTTP payload regressions and a fresh NuGet consumer qualification that verifies the loaded client binary against the package, integrated into the release workflow.

## [1.5.0] - 2026-11-19

- Added tool-execution journaling contracts and the `ToolExecutionJournal` facade, with turn and attempt identities, typed transcript snapshots, interruption diagnostics, and observed outcomes. Unresolved checkpoints remain `OutcomeUnknown`; review never resumes an interrupted turn or replays tools.
- Centralized local and MCP `AIFunction` invocation in a shared serial executor while preserving tool-call telemetry and non-journaled behavior. Journaled execution persists arguments before dispatch and outcomes afterward, records missing tools and pre-dispatch cancellation, and uses bounded cleanup independent of request cancellation. Required journal or capture failures stop later tool invocation and model continuation.
- Added `JournaledTurnScope` and `ModelRequestCapture` for raw-client and in-memory exchanges, supporting streaming and non-streaming generation, explicit invocation, completion, abort, and abandonment. Tool calls become executable only after successful response collection, provider disposal, and assembly; request-specific function registrations are snapshotted, duplicate provider call IDs remain separate occurrences, and repeated submissions create new attempts.
- Added opt-in automatic non-streaming journaling through `AddToolExecutionJournaling(...)`, with configurable enablement, owner identity, and cleanup timeout. Conversation creation and continuation require a matching atomic history/journal backend when enabled; existing custom stores and service implementations retain their default behavior.
- Added `IConversationService.BeginTurnAsync`, `IConversationTurn`, and `ConversationTurnRequest` for grouping manual tool invocation and streamed or non-streamed model continuation into one exchange. New conversation creation is deferred until commit; abort, failed streams, and uncommitted disposal retain evidence without appending ordinary history. Successful repeated commit/disposal does not duplicate messages or usage.
- Added explicit incomplete-turn, uncertain-commit, and post-commit exceptions, plus manual commit diagnostics. Roundtrip exhaustion and outstanding calls prevent journaled completion; commit acknowledgement failures use read-only reconciliation, and usage or naming failures after a confirmed commit do not change completed history or journal status.
- Fixed conversation streaming rollback on early disposal, cancellation, provider disposal failures, and response assembly failures. Existing `CompleteStreamingAsync` remains a manual, single-request persistence boundary; grouped journaled exchanges use `BeginTurnAsync`.
- Fixed Anthropic and native LLama clients to report their provider identity.
- Invalidated local model catalog caches after case-only filename changes so model IDs and paths refresh correctly, and updated affected native test model names with regression coverage.
- Expanded execution-contract, executor, scope, configuration, and streaming lifecycle tests. Added cloud and native conversation integration scenarios covering automatic journaling on/off, legacy streaming, grouped manual turns, SQLite reopen and recall, cancellation, abandonment, abort, and automatic naming, with setup documentation and failure diagnostics. Updated package and conversation documentation with journal configuration and usage examples.
- Normalize Gemini function-call arguments in streaming and non-streaming responses to CLR primitives, matching the OpenAI and Anthropic clients. Preserve nested JSON values and provider replay data so custom tools, including Google web search, can consume SDK-deserialized arguments.
- Added `StreamingFunctionCallAccumulator` for collecting typed function calls while displaying streaming output.

## [Storage 1.3.0] - 2026-11-19

- Added the additive `AddToolExecutionJournal` migration with indexed `ExecutionTurns` and ordered `ToolExecutions` tables, schema constraints, and independent execution/review revisions. Supported existing databases upgrade without losing conversation history, folders, content, usage, or search data.
- Persisted versioned, detached boundary snapshots, structured tool arguments/results, and flattened error and capture diagnostics. Corrupt or unsupported payloads retain readable scalar evidence and report capture errors; live provider replay state is excluded from persisted evidence.
- Added atomic conversation creation/append and journal completion, including message content and FTS updates. Serialized writes enforce journal revisions and history concurrency without holding a transaction across model or tool awaits; incomplete evidence stays outside ordinary history and search.
- Registered one SQLite store for history, journal, atomic commit, and orphan-maintenance roles, exposed its cached `Journal` facade directly and through DI, and preserved explicit registrations. Automatic journaling remains opt-in; explicit raw and manual scopes work with it disabled.
- Added filtered, cursor-paged reviews, revision-checked acknowledgement, and explicit single-turn purge. Acknowledgement uses a separate review revision; acknowledgement and purge require current evidence from the same backend and never execute tools. Acknowledgement does not remove evidence.
- Retained journals after conversation and recursive folder deletion until explicit purge. Added `PurgeOrphanedAsync` with an optional strict creation-time cutoff and deletion counts; it rechecks eligibility transactionally, skips active turns by default, and excludes raw/in-memory evidence and surviving conversations. Purge preserves surviving history, search, and usage.
- Raised the minimum `Simulacrum.AI` dependency to **1.5.0** for the bundled journal contracts and added a private Core project reference. Expanded package checks for assemblies, symbols, dependency versions, and accidental runtime, native, test, or design-asset inclusion.
- Added SQLite schema, serialization, concurrency, rollback, retention, and conversation completion coverage, a forced process termination/restart harness, and a fresh packaged public-API consumer. Added an offline verification script and CI workflow mapping 51 verification cases to named assertions and preserving verification artifacts; updated the SQLite reference with migration, journaling, review, and cleanup behavior.

## [1.4.2] - 2026-11-16

- This release contains breaking changes to conversation constructors, data records, `IConversationService.CreateConversationAsync`, and `IConversationStore`. Positional creation calls must supply the new path argument immediately before the cancellation token; no compatibility overloads are provided.
- Added a containing-folder `Path` to `IConversation`, `Conversation`, `ConversationMetadata`, and `ConversationData`, while retaining `Name` as the title. New conversations default to `/`, with optional explicit paths for both empty and first-turn creation; rehydration preserves the stored path.
- Added provider-independent `ConversationPath` validation for absolute, canonical, case-sensitive paths. Invalid paths fail before model invocation or persistence; case, spaces, Unicode, and wildcard characters are preserved without normalization.
- Added nullable `ConversationQuery.Path` and `IncludeDescendants` for direct-folder or subtree queries. A null path retains all-folder querying, and folder selection combines with existing flag filters, sorting, and paging.
- Extended `IConversationStore` with folder listing, creation, subtree moves/renames, deletion, and conditional conversation moves. Added `TryMoveAsync`, which re-reads and retries once on concurrency conflicts and returns the existing mutation results.
- Verified that loaded objects retain snapshot paths until reloaded, while service continuation, streaming, and background naming preserve the conversation's current stored location after moves. Updated affected constructors, callers, and test doubles, expanded path and mutation coverage, and documented the new APIs and upgrade requirements.
- Updated dependency-injection and logging dependencies to 10.0.15.

## [Storage 1.2.0] - 2026-11-16

- Added persistent folders with case-sensitive paths, parent foreign keys, and a seeded root `/`. Conversations now store a required containing-folder path with a foreign key and a `(Path, UpdatedAt)` index; conversation projections and mappings include the path.
- Added atomic ancestor creation when creating or moving conversations, idempotent folder creation, and sorted direct/recursive folder listing. Empty folders and source ancestors remain after conversations or subtrees move away.
- Added atomic subtree moves and renames that preserve conversation IDs, titles, flags, messages, content, and usage history. Moves reject missing sources, destination collisions, and destinations inside the source subtree; root cannot be moved or deleted.
- Applied exact and recursive folder filters to listing and both full-text search methods before sorting and paging. Matching is case-sensitive and slash-bounded, with Unicode and wildcard characters treated literally.
- Added explicit recursive folder deletion that removes subtree conversations, messages, content, and FTS entries while preserving usage records. Nonrecursive deletion requires an empty folder.
- Serialized competing writes across store instances using non-deferred SQLite transactions enlisted with EF Core before mutable-state checks. Conversation moves enforce optimistic concurrency, and every moved conversation receives a strictly newer token, including same-path conversation writes under a frozen clock. Cancellation before commit rolls back folder, conversation, content, and search-index changes.
- Replaced both historical migrations with one fresh initial migration and regenerated its designer and model snapshot, preserving publisher defaults/indexes and all FTS tables/triggers. Existing development databases must be recreated explicitly; initialization never silently deletes or replaces an existing database.
- Expanded SQLite coverage to 104 passing tests, including reopening, nested service creation, streaming and naming after moves, snapshot paths, two-store races, stale-token rejection, cancellation rollback, foreign-key integrity, and preservation of incompatible existing databases. Updated the SQLite guide with folder operations, concurrency behavior, and reset instructions.
- Updated EF Core SQLite and Design dependencies to 10.0.15.

## [1.4.1] - 2026-11-16

- Chat completions client discards multiple finish reasons from certain providers.
- Provider specific reasoning configuration changes.
- Updated publishing workflows to use NuGet trusted publishing.

## [1.4.0] - 2026-11-08

- This release contains breaking changes to provider, client, model metadata, and reasoning APIs.
- Separation of hosting and discovery adapters from reusable protocol clients.
- Initialized model catalogs with discovery, caching, offline restoration, and explicit refresh.
- Publisher-based model identity, separate hosting metadata, and publisher-aware usage tracking.
- OpenRouter support and publisher-based Azure routing.
- Simplified reasoning capabilities with stricter validation and preserved streaming replay data.
- Consolidated integration tests, expanded offline coverage, and updated dependencies and documentation.

## [Storage 1.1.0] - 2026-11-08

- Added model publisher tracking to usage records, with publisher filtering alongside existing criteria.
- Added an indexed Publisher column and EF migration; existing records retain their data and default to "unknown". Updated the EF model snapshot.
- Added a private Abstractions project reference and exposed internals to Sqlite tests.
- Upgraded EF Core SQLite and Design from 10.0.10 to 10.0.14.
- Expanded tests for migration compatibility, publisher queries, persistence, deletion, sorting, search, and tool-content serialization; removed local test-package version overrides.
- Updated documentation for initialization, DI lifetimes, usage examples, and migration behavior.

## [1.3.6] - 2026-10-31

- Fix PDF prompt truncation in LLama provider caused by extracted NUL characters.
- Latest OpenAI model definitions.

## [1.3.5] - 2026-10-30

- Updated the Anthropic SDK to 13.3.0 and migrated request and streaming-replay messages to its separate assistant/user parameter types, preserving the zero-width-space placeholder for empty input.
- Replaced older public Anthropic registry entries with `ClaudeHaiku55`, `ClaudeSonnet55`, and `ClaudeOpus55`, each with a 1,000,000-token context and 128,000-token output limit; retained Claude Fable 5.1 and Mythos 5.1. Consumers referencing removed registry fields must migrate to the current entries. Updated the Chat sample default and Anthropic integration tests to Claude Sonnet 5.5.
- Restricted Anthropic request conversion to adaptive thinking and removed token-budget handling. Unspecified reasoning effort now uses the API default; `ReasoningEffort.None` disables thinking where supported and otherwise selects between-tools thinking. Sonnet 5.5, Opus 5.5, Fable 5.1, and Mythos 5.1 now report that thinking cannot be fully disabled.
- Added user-prompt logging to non-streaming provider test requests, relaxed assertions for optional reasoning text, and removed non-streaming developer-role integration tests.
- Enabled local LLama models in the Chat console sample, with metadata-only directory discovery, selection by numbered entry/unique ID/GGUF path, saved file identity, configurable context size and GPU layers, CPU fallback, and text/streaming conversation continuation. Local configuration skips credentials and projector loading, and streamed local turns omit unsupported cloud reasoning controls.
- Added the local `Provider.LLama` adapter using LLamaSharp 0.30.0, with text chat and streaming through `IChatClient`, recursive GGUF discovery via `LLAMA_MODELS_PATH` or an explicit directory, configurable context size and CPU/GPU layer offloading, sampling controls, token usage, and native timing diagnostics.
- Added bounded, managed GGUF metadata discovery that reads model names, architectures, context lengths, and quantization information without loading native libraries or model weights, excludes vision projectors from the chat-model catalog, and skips malformed or unsupported files.
- Added `CreateLLamaProvider(LLamaProviderOptions)`, per-model `LLamaModelOptions`, input-processing options, optional `.gguf.simulacrum.json` sidecars, canonical-path overrides, and conservative model/projector pairing. Added immutable `LLamaCapabilityReport` evidence distinguishing discovery inference from loaded-client verification, with effective model/capability services and catalog snapshot refresh.
- Added ordered, named UTF-8 text, JSON, XML, and image `DataContent` attachments, including historical attachments and content-bearing function results. Image processing uses SkiaSharp and explicitly owned MTMD embeddings with verified vision projectors.
- Added PDF text extraction and selected-page rendering through PdfPig and PDFtoImage/PDFium, with `Auto`, `TextOnly`, and `TextAndImages` modes, scanned-page support through vision rendering, and clear rejection of pages without extractable text in text-only mode. `llama.pdf.pages` selects pages, and configurable byte, image, page, pixel, and rendering limits reject oversized requests without truncation.
- Added LLama function calling through native `qwen-json`, `qwen-xml`, `llama3-json`, and `gpt-oss-harmony` profiles, plus an explicitly enabled `generic-json` fallback. Supports automatic, disabled, required-any, and required-named tool modes, multiple calls where the profile allows them, schema-directed XML arguments, GBNF constraints, and complete JSON-schema validation before publishing executable calls.
- Added correlated tool-result continuation, stable response-scoped call IDs, and typed conversation replay that preserves reasoning and attachments when raw framing is missing or stale. The provider returns calls for the existing `Conversation` invocation loop; streamed turns retain manual tool execution.
- Unified LLama generation and response parsing across response modes. Native answer/reasoning text streams while protocol markers and incomplete calls remain private; generic envelopes and executable calls wait for complete validation. Added `ToChatResponseWithRawRepresentation()` and integrated it into `Conversation` so aggregated streams preserve message framing, call IDs, usage, and finish reasons for replay.
- Added request snapshots, serialized client requests with fresh per-request contexts and shared model/projector weights, correct media token/context/decoder-position accounting, explicit context-overflow and unsupported-option errors, and cleanup for cancellation, queued requests, preparation failures, early stream disposal, and client disposal.
- Bundled the LLama provider assembly and symbols in `Simulacrum.AI`, added its image/PDF dependencies and packaged documentation, and fixed CUDA13/MTMD build-asset propagation and native runtime layout. Added shared package validation and fresh-consumer asset checks to the publish workflow.
- Added guarded offline LLama tests, scripted generation/media fixtures, pinned native model/template/image/PDF fixtures, grammar and tool round-trip checks, and streaming/replay/lifecycle regressions. Added combined media/tool scenarios covering SQLite reopen and context processing, plus a standalone packaged acceptance sample that reads an image and scanned PDF, invokes a function, and continues the conversation in both response modes.
- Migrated the Azure provider from `Azure.AI.OpenAI` to the `OpenAI` SDK using Azure's `openai/v1/` endpoint, and added Azure model definitions for `gpt-5.6-sol` and `gpt-6.1-sol`.
- Updated `OpenAI` to 2.14.0, `Microsoft.Extensions.AI.Abstractions` to 10.11.0, and supporting dependency versions; added SkiaSharp 4.150.1, PdfPig 0.1.16, and PDFtoImage 5.4.0; and removed outdated Core test-package version overrides so tests use the centrally managed versions.
- Consolidated LLama documentation into a user reference and test/fixture guide covering configuration, capability evidence, PDF modes and limits, tool profiles, streaming and replay, backend requirements, fixture provenance and licensing, and package acceptance commands.

## [1.3.4] - 2026-09-03

- Added support for OpenAI GPT 5.6 models.
- Added support for Anthropic version 5.1 models.
- Updated dependencies to the latest versions.

## [Storage 1.0.2] - 2026-08-14

- Updated `SQLitePCLRaw.bundle_e_sqlite3` dependency to version 3.0.5.
- Updated fallback `SimulacrumAiVersion` to `1.3.3`.

## [1.3.3] - 2026-08-14

- Added a new `src/Samples/Chat` console sample app with `config` and `run` modes, persisted provider/model/API-key settings, provider-aware model validation, interactive slash commands (`/help`, `/new`, `/history`, `/config`, `/exit`), and new `Chat.Tests` coverage for command parsing, settings, and session flows.
- Refined the console chat UX with colored prompt/input rendering, cleaner streamed assistant output, better conversation-history replay, and explicit streamed reasoning sections during `--stream` runs.
- Updated OpenAI reasoning handling so `ReasoningOptions.Output` now maps to concise versus detailed reasoning summaries, and streaming reasoning summary parts are separated with newlines for cleaner incremental rendering.
- Updated Anthropic, Google GenAI, `Microsoft.Extensions.AI.Abstractions`, EF Core, SQLitePCLRaw, MSTest, and related supporting dependencies; updated `Storage.Sqlite.Tests` package references to match; and changed test environment bootstrapping so repository-root `.env` values overwrite existing environment variables during test runs.
- Updated `Simulacrum.AI.Storage.Sqlite`'s fallback `SimulacrumAiVersion` to `1.3.2` so local packing defaults to the latest released core package when the workflow property is not supplied.

## [Storage 1.0.1] - 2026-06-24

- Updated `SQLitePCLRaw.bundle_e_sqlite3` dependency containing vulnerability to the latest version.

## [1.3.2] - 2026-06-24

- Clarified that `Simulacrum.AI.Storage.Sqlite`'s emitted `Simulacrum.AI` nuspec dependency is a minimum NuGet version, not an exact pin, and updated the storage docs/workflow comments to match that behavior.
- Added integration-test environment bootstrapping from a gitignored repository-root `.env` file, plus a committed `.env.example` template documenting the supported Anthropic, OpenAI, Azure OpenAI, Google, and DeepSeek variables. Existing process, user, or machine environment variables still take precedence, so CI and local overrides continue to work unchanged.
- Updated Anthropic and Google dependencies, and replaced `ModelRegistry.Google.Gemini3Flash` with `Gemini35Flash`, moving the Google Flash registry entry to the `gemini-3.5-flash` model id.
- Updated `Simulacrum.AI.Storage.Sqlite`'s fallback `SimulacrumAiVersion` to `1.3.1` so local packing defaults to the latest released core package when the workflow property is not supplied.

## [1.3.1] - 2026-06-16

- Added a new optional `Simulacrum.AI.Storage.Sqlite` package and `src/Storage/Sqlite` assembly, providing a SQLite + EF Core 10 implementation of `IConversationStore`, `AddSqliteConversations(...)` DI registration, EF migrations, a separate publish workflow, and offline `Storage.Sqlite.Tests` coverage for CRUD, concurrency, search, usage tracking, and end-to-end conversation flows.
- Exposed Anthropic `Claude Fable 5` and `Claude Mythos 5` in `ModelRegistry`, and updated Anthropic model conversion so those model ids round-trip through the provider layer.
- Reworked the documentation: shortened `README.md`, added focused docs under `docs/` for packages/setup, conversations, and SQLite storage, and converted the former storage plan into user-facing reference documentation.

## [1.3.0] - 2026-06-05

- Fixed an unresolvable type/namespace collision that prevented the `Simulacrum.AI` package from being referenced by other projects, where a static `Extensions` type in the `Simulacrum.AI` namespace clashed with the `Simulacrum.AI.Extensions` namespace once both bundled assemblies were referenced. Moved the conversation registration extension to the conventional `Microsoft.Extensions.DependencyInjection` namespace as `ConversationServiceCollectionExtensions`, and split the former `Extensions` helper into `ChatMessageExtensions`, `ChatClientExtensions`, and `DataContentExtensions`. Existing call sites (`message.ReasoningText`, `client.ModelInfo`, `services.AddConversations()`) are unaffected; consumers that imported `Simulacrum.AI.Extensions` should drop that using, as the registration extension now resolves through `using Microsoft.Extensions.DependencyInjection;`.
- Added `AI.Tests` coverage for `ConversationService` automatic naming, backed by a new in-memory conversation store test double, and promoted `ConversationService.DrainNamingTasksAsync` to public so in-flight auto-naming can be awaited deterministically.
- Documented the conversation APIs in the README - service registration, running and streaming turns, listing and full-text search, the optimistic-concurrency mutation helpers, usage tracking, and automatic titling.

## [1.2.0] - 2026-06-05

- Added conversation APIs and services, including `Conversation`/`IConversationService`, persistence and querying abstractions, optimistic-concurrency helpers, usage tracking, automatic conversation naming, and dependency injection registration for conversation workflows.
- Added chat context processing and telemetry support, including reasoning-stripping context builders plus activity and metric instrumentation for turns, model calls, tool calls, and store operations.
- Added `AI.Tests` coverage for conversation flows, streaming and manual tool modes, rollback behavior, context processing, and conversation store helper methods.
- Updated Anthropic request conversion to stop sending `temperature` and `top_p`, and bumped Google GenAI, Model Context Protocol, and supporting `Microsoft.Extensions.*` dependencies.

## [1.1.2] - 2026-06-03

- Added chat client metadata for provider clients.

## [1.1.1] - 2026-06-01

- Updated reasoning handling for Anthropic models.
- Added support for Anthropic Opus 4.7 and Opus 4.8.

## [1.1.0] - 2026-05-31

- Added summarization service abstractions (`ISummarizer`, `ITokenizer`, and `SummaryResponse<T>`) and a core `Summarizer` implementation for generating conversation titles from user prompts.
- Updated OpenAI, Azure OpenAI, Anthropic, Google, and DeepSeek chat clients to expose `ISummarizer` through `IChatClient.GetService(...)`.
- Added an OpenAI tokenizer implementation backed by `Tiktoken` and wired the dependency into the OpenAI and Azure provider projects.
- Added unit tests covering summarizer request shaping, fallback behavior, and provider service registration for the new summarization service.

## [1.0.0] - 2026-05-30

- Initial release
