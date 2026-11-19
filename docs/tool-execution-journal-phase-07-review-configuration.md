# Phase 07: Review data, opt-in configuration, retention, and guides

Prerequisites: [journal store](tool-execution-journal-phase-02-sqlite.md), [service integration](tool-execution-journal-phase-05-conversations.md), [manual scopes](tool-execution-journal-phase-06-manual-streaming.md). Next: [verification/release](tool-execution-journal-phase-08-verification.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

Phase 07 is implemented. See [implementation evidence and exit gate](#implementation-evidence-and-exit-gate) and the public [execution-journal guide](tool-execution-journal.md).

## Objective and implementation surface

Finish typed review projections, explicit acknowledgement/purge behavior, dependency-injection registration, and public workflow documentation. Use the phase 01 journal query contract; do not add an opinionated UI, a hosted retry/expiry service, or an application message sender.

Expose explicit bulk orphan cleanup through `ToolExecutionJournal.PurgeOrphanedAsync` in addition to its single-turn purge. Conversation deletion still preserves evidence until the application calls one of these cleanup APIs.

Planned changes are in proposed `src/Abstractions/Execution/` review/options types, existing AI/SQLite service-collection extensions and factory, existing conversation/storage/package guides, and a new execution-journal guide. Any sample changes demonstrate user-driven review and opt-in workflows without automatic replay.

## Review projection and presentation semantics

`ExecutionReviewRecord` includes identity/owner, persistence mode/status, created/updated times, all boundary snapshots, ordered attempt evidence, interruption diagnostics, capture errors, and acknowledgement freshness. Expose reviewable scalar evidence even when a payload cannot be decoded. A caller can distinguish active ownership from confirmed interruption without inferring cancellation from elapsed time.

Use the existing single `ToolObservation` enum with `NotInvoked`, `Returned`, `Threw`, `Cancelled` and `OutcomeUnknown` on flattened `ToolExecutionReview`, with a plain `string? Advisory` per attempt. Do not add a second review-state enum or publish checkpoint/outcome/ledger wrappers. Projection rules:

| Durable evidence | Application-facing classification/advisory |
| --- | --- |
| Terminal non-dispatch with reason | Not invoked; show missing-tool/pre-dispatch cancellation/local preflight reason |
| Checkpoint and no terminal observation | Outcome unknown; exact advisory: **“A tool may already have run; check its outcome before requesting another execution.”** |
| Returned observation/result | Show observed result, including explicit null or capture failure; explain interruption if the logical turn did not complete |
| Threw observation | Show flattened failure; say external effects may still have occurred |
| Cancelled observation after entry | Show observed cancellation; do not claim that no effect occurred |
| Partial stream snapshot | Clearly incomplete output; not a complete model answer or eligible saved call stream |
| Active turn from another owner | Show active/unfinished evidence and owner; do not relabel it cancelled or abandoned based on age |
| Completed turn with stale/missing usage | Journal remains completed; ancillary diagnostics must not imply another tool execution is needed |

When there are recorded outcomes but an interrupted response/turn, include the advisory that the tool observation was recorded while the response or turn was interrupted. Do not imply that `Returned` means the requested action succeeded, or that exceptions prove no effects.

The package supplies data and stable advisory text, not a visual review component. Applications decide how to display evidence and whether to request another execution. Queries, reads, acknowledgement, and restart discovery never invoke tools or append model history.

## Review query, acknowledgement, and purge

Implement/document the public `ToolExecutionJournal` methods already defined in phase 01. Acknowledge and single-turn purge consume a journal-issued `ExecutionReviewRecord`; the facade extracts both revisions and rejects records from a different backend. Applications refresh the record after acknowledgement or evidence changes. Do not add operation-specific public command DTOs. Default review listing includes both interrupted records and active unfinished records whose latest execution revision is unreviewed. Completed records can be retrieved explicitly and included by status filter. Conversation/owner filters are optional; orphaned/new-creation records remain accessible without a conversation row.

Paging is deterministic by `(UpdatedAt, TurnId)` with bounded page size. Validate cursors/filter combinations and parameterize query inputs. A page cursor does not reserve an execution or freeze concurrent activity; applications refresh a detail record before acknowledging/purging.

Acknowledgement compares expected execution/review versions and records reviewer/time/note for that exact evidence revision. It does not change `Status`, remove evidence, update execution `Version`, certify external state, or grant permission to run again. New evidence makes an earlier acknowledgement stale. Concurrent reviewers use `ReviewVersion`; another owner's execution writes do not conflict solely because review metadata changed.

Purge is explicit and transactional for one turn's evidence. Compare execution/review revisions; active purge requires `AllowActiveTurn = true`. Explain that an active record may belong to a live owner, and purge neither cancels that execution nor rolls back its effects. A later write to purged evidence fails closed. Do not add automatic age checks, expiry, purge-on-acknowledge, purge-on-conversation-delete, or a bulk deletion hidden inside history cleanup.

Applications can explicitly call `ToolExecutionJournal.PurgeOrphanedAsync(bool allowActiveTurns = false, DateTimeOffset? createdBefore = null, CancellationToken cancellationToken = default)` to remove all eligible orphaned conversation-backed turns and their attempts. The capability must use the authoritative conversation and journal tables in the same backend; a generic journal store cannot infer orphan status from its informational IDs.

Orphan eligibility requires `ConversationStore` mode, non-null conversation ID, and no matching conversation row. With `createdBefore = null`, cleanup covers all eligible completed/interrupted orphans, including failed initial creation and unreviewed evidence. Raw/in-memory journals and journals for existing conversations are retained. `allowActiveTurns = false` skips active turns and reports their count, even if they look old or lack a conversation row. A first turn is temporarily in this state before its conversation is atomically created.

For a full orphan cleanup including crash-left active records, the caller quiesces execution and opts into `allowActiveTurns = true`; age alone is insufficient. A cutoff can limit an explicit sweep to turns created strictly before an instant. The operation returns purged turn/attempt counts and skipped-active count, reevaluates eligibility transactionally, and does not change surviving history or usage. It removes rows; database-file reset, secure erasure, and SQLite file compaction are separate operations. There is no scheduled/background cleanup or required acknowledgement step.

No automatic retention is enabled. Single/bulk conversation deletion and recursive folder deletion leave execution evidence and usage untouched. Completed journals also remain until explicit purge. Document that tool payloads may contain sensitive application data and that applications own storage/access policy; do not introduce a new warning/approval flow into tool execution.

## Options and registration contracts

Implemented `ToolExecutionJournalOptions`:

| Property | Default/validation |
| --- | --- |
| `bool Enabled` | `false`; controls existing automatic non-streaming service methods only |
| `TimeSpan CleanupTimeout` | Five seconds; positive and finite |
| `string? OwnerId` | If null, resolve a process-instance identifier once per application execution instance; reject whitespace |

Use a single resolved owner identifier across scopes from the same execution instance. Do not use owner IDs as authentication, leases, or idempotency keys. Do not expose retry/deduplication/retention switches in v1 because those behaviors are not implemented.

Implemented registrations:

- `IServiceCollection AddToolExecutionJournaling(this IServiceCollection services, Action<ToolExecutionJournalOptions>? configure = null)` registers validated options and the internal default executor/time provider, enabling automatic journaling with `Enabled = true` before overrides. It does not fabricate an atomic backend or silently replace an existing facade registration.
- Existing `AddConversations()` uses `TryAdd` for internal default `IToolExecutor` and journal options so explicit configuration is preserved; absent explicit configuration, automatic journaling is disabled. Keep the configured context builder and existing scoped conversation-service registration behavior.
- Existing `AddSqliteConversations(...)` keeps automatic journaling disabled by default. Register one concrete singleton `SqliteConversationStore`; alias `IConversationStore` and internal journal/atomic/orphan capabilities to it with `TryAdd`, and register public `ToolExecutionJournal` as its cached `.Journal` facade. Do not construct separate backend instances for different roles.
- `SqliteConversationStoreFactory.CreateAsync(...)` retains its signature. Applications pass the resulting `store.Journal` facade to raw scopes and use that facade for review/cleanup. Service internals resolve atomic capability on the same concrete backend; its protocol is not public.

If a custom conversation store or separately configured facade is registered, validate that enabled service execution uses the bundled conversation backend's internal atomic capability and that the facade wraps its exact journal instance. Reject mixed backends before tool work. Custom conversation stores remain usable with journaling disabled; v1 does not support third-party journal backend implementations. Standalone raw scopes use the SQLite journal facade without requiring conversation-history commit. Explicit `BeginTurnAsync` can opt into the available capability even when `Enabled` is false; enabled automatic methods require valid configuration, while legacy streaming retains its separate request boundary.

Options are consumed as immutable validated values by a scope. Do not change cleanup/owner semantics mid-turn through hot-reloaded options. Registration and service construction must not run schema-changing commands until normal store initialization; initialization applies the additive migration on first use.

This phase adds no public backend interfaces, review wrappers or validation helpers. Preserve the phase 01 public API allowlist (plus the two phase 04 scope types). Public documentation and examples use the facade/scopes exclusively; internal protocol names belong only in contributor documentation.

## Documentation and sample deliverables

The implemented `docs/tool-execution-journal.md` guide is linked from existing documentation and explains:

1. The durability gap and observed-evidence semantics; exactly-once effects require tool-side idempotency/transactions.
2. Opt-in registration, same-backend atomic capability requirement, default five-second cleanup, owner IDs, and separate retention.
3. Automatic non-streaming service completion/initial creation, including roundtrip-limit and post-commit usage behavior.
4. Grouped manual streaming with `BeginTurnAsync`, full stream consumption, explicit invocation, continuation, and final commit/abort.
5. Raw-client scope wrappers and application-owned capture, including the caller's success assertion obligation for raw streams.
6. Review query, exact unknown-outcome advisory, recorded outcome semantics, acknowledgement, single-turn purge, and explicit bulk orphan cleanup with active/raw/in-memory exclusions.
7. Boundary snapshot loss on process termination; no per-token persistence or automatic recovery/retry/replay.

Update `docs/conversations.md` with new API contracts and examples, `docs/storage-sqlite.md` with additive migration/schema/retention/atomicity, and `docs/packages.md`/README with discoverability. Preserve historical pre-hierarchy migration guidance and explain that the new additive migration upgrades the current supported initial schema. Do not claim a reset is required for a supported existing database.

Sample snippets should use real final API names and compile in phase 08. A sample review path can print typed evidence and acknowledge an explicit user action; it must not auto-execute records on application restart or interpret acknowledgement as execution permission. Product-facing output omits internal schema/version details unless needed to diagnose a conflict.

## Success verification criteria

| Scenario | Required assertion |
| --- | --- |
| Unresolved attempt query | Exact advisory and `OutcomeUnknown`; no hidden cancellation or invocation |
| Recorded return/throw/cancel/non-dispatch | Correct typed classification and diagnostics, with no effects guarantee |
| Another live owner's old record | Query leaves status/owner/outcomes unchanged |
| Review acknowledgement races | Separate review version; execution can advance; stale acknowledgement is visibly stale |
| Purge and history deletion | Only explicit purge removes evidence; history/search/usage stay unchanged by journal purge |
| Bulk orphan maintenance | Default sweep removes all non-active conversation-backed orphans with counts; active/unassociated/raw/in-memory evidence survives; quiesced callers can explicitly include active orphans |
| DI default/opt-in | Existing registrations stay disabled; opting in produces a shared backend instance and correct options |
| Invalid mixed-backend configuration | Failure occurs before tool entry; no silent disable or two-database completion |
| Explicit scope with defaults | New scope journals even with automatic switch disabled; existing streaming boundaries are unchanged |
| Documentation examples | API names/defaults match contracts and compiling sample fixtures; no retry/exactly-once claims |

Exit gate: consumers can configure, execute, inspect, acknowledge, and purge evidence using the documented APIs without an application UI implementation or any automatic recovery behavior.

## Implementation evidence and exit gate

Implemented on 2026-11-19:

- [AI registration](../src/AI/Extensions/ConversationServiceCollectionExtensions.cs) adds `AddToolExecutionJournaling(Action<ToolExecutionJournalOptions>?)`, enabling automatic non-streaming journaling before applying overrides. It validates and copies configuration, preserves facade registrations, and supplies internal defaults with `TryAdd`. `AddConversations()` preserves explicit options/executor/context/time registrations and the scoped service lifetime. Service and raw scopes capture their own validated options so later mutation cannot change an active turn.
- [SQLite registration](../src/Storage/Sqlite/Extensions/SqliteConversationServiceCollectionExtensions.cs) registers one concrete singleton and aliases history/journal/atomic/orphan roles to it. DI exposes its cached `.Journal`; resolving registrations and constructing the service performs no schema commands. The factory signature remains unchanged. The existing service capability check rejects missing/mixed atomic backends before model or tool entry.
- [Review projections](../src/Abstractions/Execution/ExecutionReviews.cs) retain the exact unknown-outcome advisory, add concrete non-dispatch reasons, and explain interrupted/incomplete turns for recorded observations alongside the external-effects caveat for throw/cancel. No public protocol types or additional observation enum were added.
- [SQLite review queries](../src/Storage/Sqlite/SqliteConversationStore.Journal.cs) bind continuation cursors to conversation/owner/status/reviewed filters and validate them before backend initialization. Paging remains parameterized and ordered by `(UpdatedAt, TurnId)`; page size may change. Existing separate acknowledgement revisions, explicit transactional single-turn/orphan purge, scalar review fallbacks, and history retention are exercised by the phase tests.
- The new [public guide](tool-execution-journal.md), conversation/storage/package guides, and README cover automatic, grouped streaming, raw capture, review/acknowledgement, explicit retention and cleanup, observation semantics, and supported additive migration. [Compiling consumer fixtures](../tests/Storage.Sqlite.Tests/JournalGuideExamples.cs) contain the guide's actual methods and execute them offline using public facade/scope APIs only.

The Phase 07 success criteria map to these passing checks:

| Criterion | Named coverage |
| --- | --- |
| Unknown and recorded return/throw/cancel/non-dispatch projections | `JournalApplicationApiTests.FlattenedReview_PreservesUnknownNullCaptureLossAndCheckpointEvidence`, `RecordedObservations_ExplainIncompleteTurnAndNeverGuaranteeEffects`, `NonDispatchReview_ExplainsTheConfirmedReason`; SQLite ledger/serialization and executor suites preserve durable evidence and capture-loss diagnostics. |
| Another owner's old active evidence | `JournalLedgerTests.OldActiveOtherOwner_DiscoveryAndReopenLeaveEvidenceUnchanged` advances fake time one year, queries twice after reopening, checks exact advisory/owner/status, and compares every table before/after. |
| Acknowledgement races and independent execution | `JournalLedgerTests.ReviewPagingAcknowledgementAndPurge_UseIndependentRevisionsAndBackendProvenance`; `JournalTransactionTests.OverlappingWriters_AllowExactlyOneRevisionMutation` for acknowledgement; execution proceeds with its original execution revision and makes the earlier acknowledgement stale. |
| Explicit purge and unchanged surviving history/search/usage | `JournalMaintenanceTests.SingleTurnPurge_DeletesOnlyItsAttemptsAndPreservesHistoryUsageAndOtherJournals`, parameterized history deletion, and `JournalGuideExamplesTests.GuideAutomaticManualRawAndReview_ExecuteAndCleanUpUsingOnlyPublicApis` compare non-journal tables after completed-turn purge. Active flag/stale revisions/wrong backend and fail-closed writes after purge are covered by ledger tests. |
| Bulk orphan eligibility, counts, cutoff, and races | `JournalMaintenanceTests` covers single/bulk/recursive deletion, failed creation, completed orphans, default active skips/explicit override, raw/in-memory/unassociated exclusions, strict cutoff, repeated sweeps and transactional existence/status races. `JournalTransactionTests.FailureAfterActualWritesBeforeCommit_RollsBackAllEvidence` covers orphan cancellation/failure after real deletion. |
| DI defaults, opt-in, shared backend and configuration snapshots | `JournalConfigurationTests.SqliteDefaults_AliasOneLazyBackendAndExplicitBeginOptsIn`, `OptIn_EitherRegistrationOrderPreservesContextAndSnapshotsConfiguration`, `Options_RejectInvalidCleanupAndOwnerWithoutRegisteringABackend`, `RawScope_CapturesOptionsAndUsesOneDefaultOwnerWithoutHotReload`. |
| Mixed/custom backends rejected before entry; disabled custom store works | `JournalConfigurationTests.CustomStoreAndFacade_ArePreservedAndEnabledMismatchFailsBeforeModelOrToolEntry` uses a public-only custom store, preserves a separately registered facade, verifies zero model/tool entries/evidence on rejection, and executes the custom store with automatic journaling disabled. |
| Explicit scopes with defaults; legacy streaming compatibility | Configuration tests journal an explicit turn with `Enabled == false` and check legacy streaming does not add journals under opt-in. Existing manual/streaming suites pass. |
| Public APIs and documentation examples | `JournalApplicationApiTests.PublicSurface_IsLimitedToApplicationTypes` retains the 20 execution application types and conversation allowlist; `JournalGuideExamplesTests` executes automatic/manual/raw non-streamed/raw streamed/review/acknowledgement/single/orphan-purge examples, with unchanged tool effect count during review/cleanup. Local documentation links resolve. |

Final verification commands (Release, offline, 2026-11-19):

- `dotnet build Simulacrum.slnx -c Release --no-restore`: **0 warnings, 0 errors**.
- `dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-restore`: **617 passed**.
- `dotnet test tests/AI.Tests/AI.Tests.csproj -c Release --no-restore`: **145 passed**.
- `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj -c Release --no-restore`: **330 passed**.
- `dotnet test tests/Chat.Tests/Chat.Tests.csproj -c Release --no-restore`: **56 passed**.
- Modified guide links resolve; `git -c core.whitespace=cr-at-eol diff --check` passes.

Exit gate is satisfied for Phase 07: consumers can configure, execute, inspect, acknowledge, and explicitly purge evidence through the documented facade/scopes. Review/cleanup do not change surviving model history or execution policy. No automatic replay, retry, retention worker, expiry, deduplication, or effects rollback was introduced. Phase 08's subsequent process-termination/release evidence is recorded in its [exit gate](tool-execution-journal-phase-08-verification.md#implementation-evidence-and-exit-gate).
