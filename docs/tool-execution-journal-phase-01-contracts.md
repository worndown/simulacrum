# Phase 01: Contracts, identities, and state invariants

Prerequisite: [source assessment](tool-execution-journal-plan.md). Next: [SQLite implementation](tool-execution-journal-phase-02-sqlite.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Objective and implementation locations

Specify persistence-independent execution contracts under proposed `src/Abstractions/Execution/`, namespace `Simulacrum.AI.Execution`. Place the conversation-specific atomic commit capability and `IConversationTurn` under `src/AI/Chat/`. Core can then supply the raw executor/scope without referencing the conversation assembly or SQLite. SQLite references these contracts through its existing project dependencies.

Keep `IConversationStore` and `IConversation` unchanged. Preserve existing public constructors and methods when new overloads or collaborators are added. Add `IConversationService.BeginTurnAsync` with a default interface implementation that throws `NotSupportedException` for implementations that have not adopted scopes; `ConversationService` implements the capability. Document this compatibility choice and test an external implementation containing only the existing members.

## Identity and evidence model

The following are proposed immutable records. Names, types, nullability, and meaning form the implementation contract; none are executable implementations here.

| Record/type | Required members and semantics |
| --- | --- |
| `JournaledTurnIdentity` | `Guid TurnId`, `Guid? ConversationId`, `string OwnerId`. Generate a turn ID before executing tools; owner is an application-supplied execution-instance identifier, with a process-instance default. Reject empty IDs/owner values. |
| `ExecutionPersistenceMode` | `Raw`, `InMemory`, `ConversationStore`. Mode distinguishes standalone journal completion from required atomic history completion; presence of a conversation ID alone is insufficient. |
| `ExecutionTurnStatus` | `Active`, `Interrupted`, `Completed`. Active records on restart are unfinished evidence, not presumed cancelled. Interrupted records cannot resume execution in v1. |
| `ToolCallPosition` | `int ModelRequestIndex`, `int MessageIndex`, `int ContentIndex`, `int CallOccurrenceIndex`, all zero-based. The first three locate content in the completed response; occurrence disambiguates repeated calls in collection order. Partial updates retain arrival positions separately. |
| `ToolDispatchState` | `Checkpointed`, `NotInvoked`. `Checkpointed` means permission to enter the tool was durably recorded, not that dispatch is proven. A cancellation recheck after checkpoint but before entry can record terminal `NotInvoked` on that same attempt, retaining its checkpoint timestamp. |
| `ToolObservation` | `NotInvoked`, `Returned`, `Threw`, `Cancelled`. Nullable on an invocation record; null after a checkpoint projects to `OutcomeUnknown` in review data. |
| `NotInvokedReason` | `MissingTool`, `CancelledBeforeDispatch`, `LocalPreflightFailed`. Invalid scope/unfinished-stream usage is rejected before producing an attempt unless a completed call was actually submitted for invocation. |
| `ToolErrorDiagnostic` | `string Type`, `string Message`, `string? StackTrace`, `string? Code`. Flatten exceptions; do not persist live exceptions or arbitrary `Exception.Data`. |
| `EvidenceCaptureError` | `string Stage`, `string Type`, `string Message`, `string? ContentPath`. Identifies argument/result/transcript capture loss. Do not call arbitrary result `ToString()` as a fallback. |
| `TurnInterruption` | `TurnInterruptionReason Reason`, `DateTimeOffset ObservedAt`, optional diagnostic and capture error. Reasons: `ModelFailure`, `ToolCancellation`, `RequestCancellation`, `StreamFailure`, `StreamDisposed`, `RoundtripLimit`, `OutstandingToolCalls`, `ExplicitAbort`, `Abandoned`, `JournalFailure`, `CommitFailure`. Preserve the first causal interruption; attach cleanup errors separately. |
| `TurnTranscriptSnapshot` | `int PayloadVersion`, `long Sequence`, `DateTimeOffset CapturedAt`, current-turn `IReadOnlyList<ChatMessage> Messages`, optional active model-request index, `IReadOnlyList<ChatResponseUpdate> PartialUpdates`, `bool StreamCompleted`, capture diagnostics. Snapshots contain detached capture data; baseline completed history is not copied into every snapshot. |
| `ToolInvocationCheckpoint` | `Guid AttemptId`, identity, position, provider `string? CallId`, `string ToolName`, structured arguments, `DateTimeOffset CheckpointedAt`. Arguments are captured before dispatch. |
| `ToolInvocationOutcome` | `Guid AttemptId`, observation, optional `NotInvokedReason`, `DateTimeOffset? InvocationStartedAt`, `DateTimeOffset ObservedAt`, structured result or diagnostic, optional capture error. A returned null is distinguished from missing/uncaptured result by `bool ResultCaptured`. Confirmed non-dispatch after checkpoint requires reason and a null start time. |
| `ToolExecutionRecord` | Checkpoint or definitive non-dispatch evidence, optional outcome, per-turn `long AttemptSequence`. Attempts are immutable after their terminal observation; `AttemptId` is globally unique independently of call IDs. |
| `ExecutionTurnRecord` | Identity, mode, status, `long Version`, optional base message count, created/updated/completed timestamps, ordered snapshots, interruption, and review acknowledgement. `Version` governs execution mutations. |
| `ExecutionReviewAcknowledgement` | `string ReviewerId`, `DateTimeOffset ReviewedAt`, `long ReviewedExecutionVersion`, optional plain note, `long ReviewVersion`. An acknowledgement applies only to the evidence revision reviewed. |

Preserve original message/content ordering, call IDs, author/message identifiers, structured arguments, result values, and supported provider metadata. Persist serializable provider strings/JSON, including replay properties when supported. Exclude live SDK raw representations and objects. Runtime requests retain the original provider data in memory; persisted review data is not promised to be a resumable provider request.

## Journal store port

Proposed interface: `IToolExecutionJournalStore`. All methods return detached records and accept `CancellationToken cancellationToken = default` as their final parameter.

| Method signature, before final cancellation parameter | Contract |
| --- | --- |
| `Task<ExecutionTurnRecord> BeginTurnAsync(BeginExecutionTurn request, ...)` | Insert one active turn and its initial snapshot. Reject reuse of an existing turn ID; never overwrite it. |
| `Task<ExecutionTurnRecord> SaveSnapshotAsync(SaveTurnSnapshot request, ...)` | Append a boundary snapshot atomically under expected version/owner; advance execution version and snapshot sequence. |
| `Task<ExecutionTurnRecord> CheckpointInvocationAsync(CheckpointToolInvocation request, ...)` | Atomically append the supplied snapshot and insert a new unresolved attempt. The write must complete before invocation. |
| `Task<ExecutionTurnRecord> RecordNotInvokedAsync(RecordNotInvokedTool request, ...)` | Atomically append evidence, snapshot, and terminal `NotInvoked` observation; never create an unresolved checkpoint for a known preflight rejection. |
| `Task<ExecutionTurnRecord> RecordOutcomeAsync(RecordToolOutcome request, ...)` | Atomically set the unresolved attempt's observation and append the snapshot containing its correlated result when available. Allow terminal confirmed non-dispatch only when the owner observed cancellation after checkpoint and before entering the function; retain the original checkpoint. |
| `Task<ExecutionTurnRecord> InterruptTurnAsync(InterruptExecutionTurn request, ...)` | Capture available transcript and mark active turn interrupted, even if unresolved attempts exist. Never change an attempt's observation to infer cancellation. |
| `Task<ExecutionTurnRecord> CompleteTurnAsync(CompleteExecutionTurn request, ...)` | Final snapshot plus completion for `Raw`/`InMemory` only. Reject `ConversationStore` mode and unresolved exchanges. |
| `Task<ExecutionReviewRecord?> GetReviewAsync(Guid turnId, ...)` | Fetch full evidence or null if absent, including active/completed status and acknowledgement. |
| `Task<ExecutionReviewPage> QueryReviewsAsync(ExecutionReviewQuery query, ...)` | Typed, deterministic paging; default selects unfinished, unreviewed records. No state transitions during a query. |
| `Task<ExecutionReviewAcknowledgement> AcknowledgeReviewAsync(AcknowledgeExecutionReview request, ...)` | Compare expected execution/review revisions and mark exactly that evidence reviewed. Keep execution version/status unchanged. |
| `Task PurgeAsync(PurgeExecutionEvidence request, ...)` | Explicitly remove one turn and its attempts atomically. Check expected revisions; require an explicit `AllowActiveTurn` flag for active records. No background expiration. |

Command shapes:

- `BeginExecutionTurn`: identity, mode, optional `BaseMessageCount`, initial snapshot, creation time. `ConversationStore` requires a conversation ID and base count (zero for new creation).
- Execution mutations share `Guid TurnId`, `string OwnerId`, `long ExpectedVersion`; add snapshot and timestamp where applicable. The store validates active status and legal snapshot sequence. Outcome includes `AttemptId`; non-dispatch includes a fresh attempt ID and reason.
- `CompleteExecutionTurn` includes final snapshot and `bool ExchangeComplete`, independently validated by the scope and persistence layer for unresolved attempts. Completion is allowed only after successful final generation and all executable call occurrences have correlated results.
- `AcknowledgeExecutionReview`: turn ID, expected execution and review versions, reviewer ID, optional note. If evidence changes after acknowledgement, query projection reports the new revision as unreviewed.
- `PurgeExecutionEvidence`: turn ID, expected execution/review versions, `bool AllowActiveTurn = false`. Deletion is explicit even for already acknowledged or completed evidence. A missing turn raises `KeyNotFoundException`.
- `ExecutionReviewQuery`: optional conversation/owner/status filters, `bool IncludeReviewed = false`, `int PageSize = 50` (valid 1-500), opaque continuation cursor. Order by updated UTC timestamp then turn ID; a cursor is paging, not a long-lived database snapshot.
- `ExecutionReviewRecord` contains turn data, ordered attempts, snapshots, derived evidence classifications, and acknowledgement freshness. `ExecutionReviewPage` contains records and an optional next cursor.

Use `JournalConcurrencyConflictException` for execution/review version or owner mismatch and a distinct invalid-transition error for terminal writes. Never translate these failures into tool-result text.

## Executor and explicit context contracts

Proposed `IToolExecutor` signature:

`Task<FunctionResultContent> InvokeAsync(FunctionCallContent call, ChatOptions? options, ToolCallPosition position, IToolExecutionContext? context = null, CancellationToken cancellationToken = default)`.

Proposed `IToolExecutionContext` exposes `JournaledTurnIdentity Identity` and these methods:

| Signature | Purpose |
| --- | --- |
| `Task<ToolInvocationCheckpoint> CheckpointInvocationAsync(FunctionCallContent call, ToolCallPosition position, CancellationToken cancellationToken)` | Allocate a fresh attempt and persist current transcript plus arguments |
| `Task RecordNotInvokedAsync(FunctionCallContent call, ToolCallPosition position, NotInvokedReason reason, FunctionResultContent? result, CancellationToken cancellationToken)` | Capture confirmed non-dispatch and any model-facing result |
| `Task RecordOutcomeAsync(ToolInvocationOutcome outcome, FunctionResultContent? result, CancellationToken cancellationToken)` | Capture observation plus correlated result before execution can proceed |

The scope implements this context. All context calls are explicit. Do not use static current-turn state, `AsyncLocal`, or implicit `IChatClient` interception. Null context means journaling is disabled, preserving the existing invocation behavior.

Define `ToolExecutionJournalException` with identity, optional attempt ID, operation/stage, `Exception JournalError`, optional original execution error, optional in-memory observation/result, `ExecutionTurnRecord? DurableTurn`, and `bool InvocationMayHaveStarted`. `DurableTurn` is supplied when a minimal capture-error marker was successfully committed before the operation failed; it is absent when durability is unknown. The scope can adopt its version for interruption cleanup while still latching failure. The journal error is primary when a required write fails; a tool exception or cancellation remains separately inspectable. Do not expose arguments/results through default exception text or telemetry.

## Conversation commit capability

Proposed `IJournaledConversationCommitStore` extends neither `IConversationStore` nor the journal port. It exposes `IToolExecutionJournalStore JournalStore` and these signatures:

- `Task<JournaledConversationCommitResult> CommitCreateAsync(JournaledConversationCreate request, CancellationToken cancellationToken = default)`.
- `Task<JournaledConversationCommitResult> CommitAppendAsync(JournaledConversationAppend request, CancellationToken cancellationToken = default)`.

`JournaledConversationCreate` carries `ConversationData Conversation`, turn identity, expected journal version, and final snapshot. `JournaledConversationAppend` carries conversation ID, `IReadOnlyList<ChatMessage> NewMessages`, `int ExpectedNextOrderIndex`, turn identity, expected journal version, and final snapshot. `JournaledConversationCommitResult` carries `ExecutionTurnRecord CompletedTurn`, turn/conversation IDs, committed message count, and updated conversation timestamp. The completed record supplies the authoritative journal version to the Core scope without a Core-to-conversation dependency.

The new service entry point is `Task<IConversationTurn> BeginTurnAsync(ConversationTurnRequest request, IChatClient client, CancellationToken cancellationToken = default)`. Its request/turn contracts and `ConversationTurnCommitResult` are detailed in phase 06. This explicit method opts into journaling even when automatic-method journaling is disabled.

The capability's `JournalStore` supplies the journal used by the service. Reject a separately configured service journal unless it is that exact instance; a future backend identity abstraction can relax this. This avoids promising atomicity across unrelated databases. SQLite implements both ports on the same object. Preserve normal message-count append concurrency and missing-conversation errors.

## Explicit orphan-journal maintenance capability

Conversation deletion does not cascade into the journal. In addition to single-turn `PurgeAsync`, expose proposed `IConversationJournalMaintenanceStore` under `src/AI/Chat/` for applications that want to clean up all orphaned conversation-backed evidence. It is a separate optional capability: keep `IConversationStore` and the persistence-independent `IToolExecutionJournalStore` unchanged because a generic journal cannot determine whether a conversation exists.

The capability exposes `IToolExecutionJournalStore JournalStore` and:

`Task<JournalPurgeResult> PurgeOrphanedAsync(OrphanedJournalPurgeRequest request, CancellationToken cancellationToken = default)`.

| Request/result | Members and semantics |
| --- | --- |
| `OrphanedJournalPurgeRequest` | `bool AllowActiveTurns = false`, `DateTimeOffset? CreatedBefore = null`. A cutoff, when supplied, matches turn creation strictly before that UTC instant. Null cutoff selects all eligible orphans; it does not enable automatic expiry. |
| `JournalPurgeResult` | `long PurgedTurns`, `long PurgedToolExecutions`, `long SkippedActiveTurns`, reflecting the transaction's selection. Return zero counts when nothing matches. |

An orphan is a turn with `PersistenceMode = ConversationStore`, a non-null `ConversationId`, and no row with that ID in the same authoritative conversation database. This includes deleted conversations and failed initial creation. Raw/in-memory turns are excluded even if they have an informational conversation ID; null-ID turns are not orphans.

Default cleanup removes eligible completed/interrupted turns and their attempts, including unreviewed evidence, because the maintenance call explicitly requests deletion. Active turns are skipped regardless of age: a new conversation's first turn legitimately has no conversation row until commit, and an old active turn may still have a live owner. To remove every orphan including active crash remnants, applications first quiesce execution and explicitly set `AllowActiveTurns = true`. This flag neither cancels tools nor certifies that an owner stopped.

SQLite reevaluates existence/status/cutoff and deletes parent/attempt rows inside one immediate write transaction. This bulk operation uses current database predicates rather than per-turn expected revisions; it never uses IDs from a stale client-side orphan scan. It affects no surviving conversations, ordinary messages, FTS rows, or usage records. Acknowledgement is not a prerequisite; no automatic sweep, conversation-delete cascade, database reset, or physical file compaction is implied.

## State transition and visibility rules

| Current condition | Allowed next step | Disallowed inference/action |
| --- | --- | --- |
| Active, no unresolved attempt | Checkpoint, non-dispatch, snapshot, interrupt, or complete exchange | Completion while there are outstanding calls or a failed stream |
| Active, checkpoint without outcome | Record observed outcome, confirmed pre-entry non-dispatch, or interrupt | Dispatch another tool, request continuation, infer cancellation from age/crash, or mark completed |
| Outcome recorded | Next call/model continuation; interrupt; final completion | Treat return/exception/cancellation as proof of external effects |
| Interrupted | Read, acknowledge, explicit purge | Resume, replay, mutate outcomes, or merge its messages into history |
| Completed | Read, acknowledge, explicit purge | Rewrite status to interrupted because usage/naming later failed |
| Owner differs or execution version is stale | Fail the mutation and expose conflict | Steal ownership based on age or automatically execute again |

Review changes use their own version and cannot invalidate a live owner's execution token. Single-turn `PurgeAsync` still compares both revisions; explicit bulk orphan maintenance reevaluates its database predicates transactionally. No successful checkpoint/outcome write is retried automatically at the tool layer after ambiguous storage acknowledgement.

## Success verification criteria

| Verification | Passing evidence |
| --- | --- |
| Contract completeness | Every signature references a defined DTO; command fields specify IDs, expected versions, snapshots, and cancellation behavior |
| Identity tests | Same provider call ID across responses/turns and intentional repeated executor calls produce distinct attempt IDs and retain original correlation |
| State tests | Illegal completion/resume/outcome overwrite and stale-owner/version writes fail without changing evidence |
| Compatibility fixture | A custom `IConversationStore` compiles unchanged; an old `IConversationService` implementation still works for existing methods and rejects unsupported scopes explicitly |
| Dependency review | Abstractions has no EF/SQLite/conversation implementation dependency; Core does not reference AI or Storage |
| Failure contract review | Confirmed non-dispatch, unresolved checkpoint, observed cancellation, journal failure, and ancillary post-commit failure are distinguishable |
| Orphan maintenance contract | Missing conversations qualify only in conversation-store mode; active turns are skipped by default; an explicit sweep deletes all eligible evidence without changing history/usage |

Exit gate: approve the contracts and invariant matrix before adding the migration or executor. There must be no unresolved decision about uniqueness, ownership, completion eligibility, or journal/history atomicity.
