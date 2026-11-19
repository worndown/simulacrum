# Phase 01: Application API, internal contracts, and state invariants

Prerequisite: [source assessment](tool-execution-journal-plan.md). Next: [SQLite implementation](tool-execution-journal-phase-02-sqlite.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Design boundary and implementation status

Phase 01 is implemented. The initial implementation published the backend write protocol and overlapping invocation representations. The revised design exposes application operations and review data; SQLite is the supported v1 backend. Third-party journal backends and executor/context implementations are not public extension points.

The persistence-independent implementation protocol remains under `src/Abstractions/Execution/`, shared with the bundled Core, AI and SQLite assemblies through explicit friend-assembly access. This does not add a Core dependency on AI or Storage. Atomic conversation commit adapters live in AI and are internal. An existing custom `IConversationStore` continues to work with journaling disabled; it is not required or promised to implement the internal journal protocol.

Phase 01 public surface: **18 execution types and 7 conversation types**, down from 41 and 15. Implemented Phase 04 adds only the application-facing `JournaledTurnScope` and `ModelRequestCapture`, bringing the current execution total to **20** across Abstractions and Core. Phases 02, 03, 05, 06 and 07 introduce no further execution protocol types into the public API. The API allowlist covers both assemblies; public mutation records, storage capability interfaces, serializer DTOs and validator helpers remain prohibited.

## Public application API

`ToolExecutionJournal` is a sealed facade obtained from `SqliteConversationStore.Journal` or DI. Its constructor and backend access are internal. SQLite supplies one cached facade over the same store instance used for atomic conversation completion and maintenance. The facade exists in Phase 01; its SQLite integration is Phase 02, and DI integration is Phase 07.

All methods have final `CancellationToken cancellationToken = default`:

| Signature before cancellation | Behavior |
| --- | --- |
| `Task<ExecutionReviewRecord?> GetReviewAsync(Guid turnId)` | Detached evidence or null. Never mutate execution or run tools. |
| `Task<ExecutionReviewPage> QueryReviewsAsync(ExecutionReviewQuery query)` | Deterministic typed paging; default unfinished/unreviewed selection. |
| `Task AcknowledgeReviewAsync(ExecutionReviewRecord review, string reviewerId, string? note = null)` | Mark exactly the supplied execution/review revision reviewed. Changes only review metadata. |
| `Task PurgeAsync(ExecutionReviewRecord review, bool allowActiveTurn = false)` | Explicit atomic single-turn deletion with both revision checks. Active deletion requires opt-in. |
| `Task<JournalPurgeResult> PurgeOrphanedAsync(bool allowActiveTurns = false, DateTimeOffset? createdBefore = null)` | Explicit same-backend orphan sweep with current transactional predicates and counts. |

Acknowledgement and single-turn purge consume journal-issued, read-only review records rather than command DTOs or caller-managed concurrency tokens. The facade binds detail and page records to its backend; a record from another backend is rejected before a write. Multiple facades over the exact same backend instance are compatible. A stale record causes `JournalConcurrencyConflictException`; refresh it before another review/purge operation. After acknowledgement, refresh to obtain the new review revision. A missing target on a write raises `KeyNotFoundException`.

The 18 public execution types are:

| Purpose | Types |
| --- | --- |
| Application access/configuration | `ToolExecutionJournal`, `ToolExecutionJournalOptions` |
| Read-only review data | `ExecutionReviewRecord`, `ToolExecutionReview`, `ExecutionSnapshot`, `ExecutionReviewQuery`, `ExecutionReviewPage` |
| Call selection/maintenance result | `ToolCallReference`, `JournalPurgeResult` |
| Observed state/reasons | `ExecutionPersistenceMode`, `ExecutionTurnStatus`, `ToolObservation`, `NotInvokedReason`, `TurnInterruptionReason` |
| Diagnostics/failures | `ToolErrorDiagnostic`, `EvidenceCaptureError`, `JournalConcurrencyConflictException`, `ToolExecutionJournalException` |

`ExecutionReviewRecord` exposes turn/conversation/owner IDs, mode/status, execution/review revisions, timestamps, ordered attempts/snapshots, flattened interruption and acknowledgement fields, cleanup errors and acknowledgement freshness. It does not expose the writable internal turn record. `ExecutionSnapshot` exposes ordered captured messages/partial updates, capture errors and stream completion information, without a payload-encoding version or write API.

`ToolExecutionReview` is the single public invocation representation. It exposes attempt ID/sequence, original call ID/name/arguments, four scalar response-position indices, checkpoint/start/observation timestamps, observed outcome/non-dispatch reason, result and `ResultCaptured`, diagnostics and advisory. Checkpoint/outcome/ledger objects and dispatch state are internal. There is no separate review-state enum: `ToolObservation.OutcomeUnknown` classifies a checkpoint without a terminal observation, and cannot be written as an observation. Returned null remains `Returned` with `ResultCaptured = true`.

`ToolCallReference` is issued only by a successful scope response collection. Its construction is internal; applications select a pending reference and submit it to the owning turn. It retains the original function call and scalar positions without exposing an internal position type.

The 7 conversation types are `IConversationTurn`, `ConversationTurnRequest`, `ConversationTurnCommitResult`, `PostCommitDiagnostic`, `JournaledTurnIncompleteException`, `JournaledConversationCommitException`, and `JournaledConversationPostCommitException`. The commit result exposes turn/conversation IDs, completion time, responses and ancillary diagnostics; the authoritative internal turn record is used only by the scope/adapter.

Keep `IConversationStore`, `IConversation` and existing constructors/methods unchanged. `IConversationService.BeginTurnAsync` has a compatibility default throwing `NotSupportedException`. The repository service inherits that rejection through the interface until its operational adapter is implemented in phase 06. The explicit entry point opts into journaling independently of the automatic-method option; legacy streaming remains request-scoped.

## Internal protocol and persistence obligations

The internal protocol has one shared `ExecutionWrite` token: turn ID, owner ID, expected execution version, next detached snapshot and update time. Operation-specific methods carry checkpoint, outcome, interruption or exchange-complete values as additional arguments. There is no mutation hierarchy, per-method command record, or catch-all operation enum.

`IToolExecutionJournalStore` is internal. All methods return detached records and accept final optional cancellation:

| Internal method inputs | Atomic obligation |
| --- | --- |
| `BeginTurnAsync(BeginExecutionTurn)` | Insert Active with identity/mode/base count/initial snapshot; reject turn ID reuse. |
| `SaveSnapshotAsync(ExecutionWrite)` | Append the next boundary under active owner/version checks. |
| `CheckpointInvocationAsync(ExecutionWrite, ToolInvocationCheckpoint)` | Append snapshot and a fresh unresolved attempt before entry. |
| `RecordNotInvokedAsync(ExecutionWrite, FunctionCallContent, ToolCallPosition, ToolInvocationOutcome)` | Capture original call data and terminal known rejection, without inserting an unresolved checkpoint. |
| `RecordOutcomeAsync(ExecutionWrite, ToolInvocationOutcome)` | Terminate one unresolved attempt and append its correlated-result snapshot. |
| `InterruptTurnAsync(ExecutionWrite, TurnInterruption, cleanupErrors)` | Append available capture and first causal interruption, without inferring unresolved outcomes. |
| `CompleteTurnAsync(ExecutionWrite, bool exchangeComplete)` | Final snapshot/completion for Raw/InMemory only. |
| Read/query methods | Project public review data without transitions or execution. |
| Acknowledge/purge methods | Take scalar IDs/revisions extracted by the facade and enforce both revisions transactionally. |

`JournaledTurnIdentity`, `ToolCallPosition`, `TurnInterruption`, `TurnTranscriptSnapshot`, `ToolInvocationCheckpoint`, `ToolInvocationOutcome`, `ToolExecutionRecord`, `ExecutionTurnRecord` and `ExecutionReviewAcknowledgement` are internal coordination/evidence records. Mutable AI content and nested values are detached by the versioned serializer in phase 02; a record wrapper alone does not deep-clone those objects.

`IToolExecutor` and `IToolExecutionContext` are internal. The existing executor/context signatures retain explicit call/options/position/context/cancellation inputs and checkpoint/non-dispatch/outcome methods. Phase 03 adds internal `GetCleanupToken(TimeSpan timeout, TimeProvider timeProvider)` to the context: its owner retains one independent budget through outcome persistence and interruption unwinding, and releases it after the operation. Null context preserves disabled-mode behavior. Applications invoke tools through their turn scope, and customize functions through ordinary `ChatOptions.Tools`. No ambient turn state, implicit interception or public executor replacement is introduced.

`IJournaledConversationCommitStore` and its create/append/commit-result DTOs are internal, extending neither public conversation store nor journal facade. SQLite implements them explicitly over the same journal backend. The adapter validates conversation identity, loaded message count, final messages, owner/version and complete exchange, then commits ordinary history and journal completion in one transaction. The result supplies the authoritative completed record to Core without a Core-to-AI dependency. Internal configuration checks reject a journal backend other than the atomic adapter's exact instance before tool work.

`IJournalOrphanMaintenanceStore` and its request are internal in Abstractions. SQLite implements the predicate against its authoritative conversation table. The facade discovers maintenance on its own backend instance; there is no separately supplied maintenance backend or public maintenance capability interface.

## Invariant matrix

| Condition | Allowed behavior / failure contract |
| --- | --- |
| Identity/allocation | Turn and optional conversation GUIDs are nonempty; owner is nonblank and compared ordinally. Allocate a fresh global attempt GUID for every explicit submission, including identical call IDs/positions/arguments. Call ID is correlation only. |
| Initial/mutation versions | Initial execution version and snapshot sequence are zero; first attempt sequence is zero. Each successful execution mutation advances execution version and snapshot sequence exactly once. New attempts advance their independent per-turn sequence. Review starts at version zero and advances independently. |
| Timestamps | Compare UTC instants. Initial update time is the later of creation/capture. Update and snapshot capture times cannot regress; equal update times are allowed because versions govern concurrency. Paging order is ascending updated UTC time then ordinal canonical D-format turn GUID. |
| Active, healthy, no unresolved attempt | Snapshot, checkpoint, definitive non-dispatch, interrupt, or complete a verified exchange. |
| Checkpoint without outcome | Only observed outcome or interruption. Block another attempt, snapshot-only continuation and completion. A checkpoint proves durable permission, not entry or external effect. |
| Known preflight rejection | Terminal NotInvoked with reason, null start time, no checkpoint timestamp. Capture any correlated model-facing result. Invalid scope/unfinished-stream usage is rejected before an attempt unless a completed call was submitted. |
| Cancellation after checkpoint before entry | On the same attempt, retain checkpoint time and record NotInvoked/CancelledBeforeDispatch with null start time. Failed observation write leaves the checkpoint unknown. |
| Returned/Threw/Cancelled | Post-entry observations require a start time. Return requires captured value (including explicit null) or capture-loss marker; throw/cancel require flattened diagnostics. None certifies external effects. |
| Capture failure or observed cancellation | Only interruption follows. A minimal durable observation/capture-error marker can advance the scope's authoritative version while failure remains latched. |
| Completion | Scope asserts successful final generation; persistence independently checks no active/failed stream, no unknown attempt/cancellation/capture loss, one preceding call occurrence per result, no outstanding calls, and final assistant response without calls. Raw/InMemory complete standalone; ConversationStore requires atomic history commit. |
| Interrupted/Completed | Terminal execution state. Read, acknowledge, explicit purge only. No resume, replay, observation overwrite, history promotion, or completed-to-interrupted regression after ancillary failure. |
| Owner/version conflict | Fail without mutation; no age-based takeover or automatic re-execution. Required journal errors are never converted to tool-result text. |
| Review | Review uses its own version and never invalidates the live execution token. New evidence makes earlier acknowledgement stale. Reads/review/purge confer no effects guarantee or execution consent. |
| Orphan maintenance | Only ConversationStore mode with non-null ID and no authoritative conversation row. Exclude raw/in-memory/unassociated records. Strict optional creation cutoff; skip Active regardless of age unless caller has quiesced execution and explicitly includes it. Delete selected turns/attempts atomically without changing surviving history/FTS/usage. |

Checkpoint and model operations use request cancellation. After function entry, outcome and related interruption cleanup share an independent bounded budget, default five seconds. Do not reset it in nested cleanup or abandon a still-running function that ignores cancellation. Configuration rejects nonpositive/infinite durations and values beyond the .NET timer limit.

`ToolExecutionJournalException` exposes IDs, operation/stage, primary journal error, original execution error, observed scalar outcome, provisional result, possible-entry flag and whether a minimal marker was persisted. Its constructor, internal observation and authoritative durable turn are not public. Default message/ToString omit payloads and inner diagnostic text. A typed journal conflict remains public for review races; illegal lifecycle transitions use InvalidOperationException through the internal subtype.

## Verification and revised exit gate

[Contract tests](../tests/AI.Tests/Execution/ExecutionContractTests.cs) retain the original 42 state/identity/compatibility cases. [Application API tests](../tests/AI.Tests/Execution/JournalApplicationApiTests.cs) add six checks for the exact 18-type public allowlist, hidden construction/protocol types, flattened observation/null/capture-loss semantics, issued revision/backend provenance, cancellation forwarding, conflict propagation and same-backend orphan flags.

The test state model has test-only operation notation; those records are not production or package APIs. Production validation uses named operation methods and one shared write token. These tests establish semantics and API boundaries, not SQLite durability, detachment, commit atomicity or actual executor ordering; those remain later phase gates.

Validation on 2026-11-19:

- `dotnet build Simulacrum.slnx --no-restore -v minimal`: all projects built with zero warnings/errors.
- `dotnet test tests/AI.Tests/AI.Tests.csproj --no-restore -v minimal`: 131 passed, including 48 execution contract/API cases.
- `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --no-build --no-restore -v minimal`: 104 passed.
- `dotnet test tests/Core.Tests/Core.Tests.csproj --no-build --no-restore --filter 'TestCategory=Unit|FullyQualifiedName~StreamingResponseExtensionsTests' -v minimal`: 347 offline checks passed.
- Links and heading anchors resolve across all 10 journal documents; all 51 phase 08 failure cases remain. The API guard covers both execution and conversation declarations, excluding compiler-generated extension-block metadata types.
- `git -c core.whitespace=blank-at-eol,blank-at-eof,space-before-tab,cr-at-eol diff --check`: passed, retaining the existing project-file BOM/CRLF convention.

Revised exit gate is satisfied: public inventory is deliberate and allowlisted; no backend protocol or writable ledger type escapes through public signatures; original safety invariants and legacy compatibility pass; all later phase documents use the application facade and internal adapters. Phase 02 can implement SQLite against this internal protocol without publishing additional backend types.
