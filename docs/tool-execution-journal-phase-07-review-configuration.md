# Phase 07: Review data, opt-in configuration, retention, and guides

Prerequisites: [journal store](tool-execution-journal-phase-02-sqlite.md), [service integration](tool-execution-journal-phase-05-conversations.md), [manual scopes](tool-execution-journal-phase-06-manual-streaming.md). Next: [verification/release](tool-execution-journal-phase-08-verification.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Objective and implementation surface

Finish typed review projections, explicit acknowledgement/purge behavior, dependency-injection registration, and public workflow documentation. Use the phase 01 journal query contract; do not add an opinionated UI, a hosted retry/expiry service, or an application message sender.

Provide explicit bulk orphan cleanup through `IConversationJournalMaintenanceStore` in addition to the journal's single-turn purge. Conversation deletion still preserves evidence until the application calls one of these cleanup APIs.

Planned changes are in proposed `src/Abstractions/Execution/` review/options types, existing AI/SQLite service-collection extensions and factory, existing conversation/storage/package guides, and a new execution-journal guide. Any sample changes demonstrate user-driven review and opt-in workflows without automatic replay.

## Review projection and presentation semantics

`ExecutionReviewRecord` includes identity/owner, persistence mode/status, created/updated times, all boundary snapshots, ordered attempt evidence, interruption diagnostics, capture errors, and acknowledgement freshness. Expose reviewable scalar evidence even when a payload cannot be decoded. A caller can distinguish active ownership from confirmed interruption without inferring cancellation from elapsed time.

Add `ToolExecutionReviewState` with `NotInvoked`, `Returned`, `Threw`, `Cancelled`, `OutcomeUnknown`, and a plain `string? Advisory` per attempt. Projection rules:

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

Implement/document phase 01 signatures `GetReviewAsync`, `QueryReviewsAsync`, `AcknowledgeReviewAsync`, and `PurgeAsync`. Default review listing includes both interrupted records and active unfinished records whose latest execution revision is unreviewed. Completed records can be retrieved explicitly and included by status filter. Conversation/owner filters are optional; orphaned/new-creation records remain accessible without a conversation row.

Paging is deterministic by `(UpdatedAt, TurnId)` with bounded page size. Validate cursors/filter combinations and parameterize query inputs. A page cursor does not reserve an execution or freeze concurrent activity; applications refresh a detail record before acknowledging/purging.

Acknowledgement compares expected execution/review versions and records reviewer/time/note for that exact evidence revision. It does not change `Status`, remove evidence, update execution `Version`, certify external state, or grant permission to run again. New evidence makes an earlier acknowledgement stale. Concurrent reviewers use `ReviewVersion`; another owner's execution writes do not conflict solely because review metadata changed.

Purge is explicit and transactional for one turn's evidence. Compare execution/review revisions; active purge requires `AllowActiveTurn = true`. Explain that an active record may belong to a live owner, and purge neither cancels that execution nor rolls back its effects. A later write to purged evidence fails closed. Do not add automatic age checks, expiry, purge-on-acknowledge, purge-on-conversation-delete, or a bulk deletion hidden inside history cleanup.

Applications can explicitly call `IConversationJournalMaintenanceStore.PurgeOrphanedAsync(OrphanedJournalPurgeRequest request, CancellationToken cancellationToken = default)` to remove all eligible orphaned conversation-backed turns and their attempts. The capability must use the authoritative conversation and journal tables in the same backend; a generic journal store cannot infer orphan status from its informational IDs.

Orphan eligibility requires `ConversationStore` mode, non-null conversation ID, and no matching conversation row. With `CreatedBefore = null`, cleanup covers all eligible completed/interrupted orphans, including failed initial creation and unreviewed evidence. Raw/in-memory journals and journals for existing conversations are retained. `AllowActiveTurns = false` skips active turns and reports their count, even if they look old or lack a conversation row. A first turn is temporarily in this state before its conversation is atomically created.

For a full orphan cleanup including crash-left active records, the caller quiesces execution and opts into `AllowActiveTurns = true`; age alone is insufficient. A cutoff can limit an explicit sweep to turns created strictly before an instant. The operation returns purged turn/attempt counts and skipped-active count, reevaluates eligibility transactionally, and does not change surviving history or usage. It removes rows; database-file reset, secure erasure, and SQLite file compaction are separate operations. There is no scheduled/background cleanup or required acknowledgement step.

No automatic retention is enabled. Single/bulk conversation deletion and recursive folder deletion leave execution evidence and usage untouched. Completed journals also remain until explicit purge. Document that tool payloads may contain sensitive application data and that applications own storage/access policy; do not introduce a new warning/approval flow into tool execution.

## Options and registration contracts

Proposed `ToolExecutionJournalOptions`:

| Property | Default/validation |
| --- | --- |
| `bool Enabled` | `false`; controls existing automatic non-streaming service methods only |
| `TimeSpan CleanupTimeout` | Five seconds; positive and finite |
| `string? OwnerId` | If null, resolve a process-instance identifier once per application execution instance; reject whitespace |

Use a single resolved owner identifier across scopes from the same execution instance. Do not use owner IDs as authentication, leases, or idempotency keys. Do not expose retry/deduplication/retention switches in v1 because those behaviors are not implemented.

Proposed registrations:

- `IServiceCollection AddToolExecutionJournaling(this IServiceCollection services, Action<ToolExecutionJournalOptions>? configure = null)` registers validated options, default executor/time provider, and enables automatic journaling by setting `Enabled = true` before applying overrides. It does not fabricate an atomic capability or replace a custom journal registration silently.
- Existing `AddConversations()` uses `TryAdd` for the default `IToolExecutor`/journal options so explicit configuration is preserved; absent explicit configuration, automatic journaling is disabled. Keep the configured context builder and existing scoped conversation-service registration behavior.
- Existing `AddSqliteConversations(...)` keeps automatic journaling disabled by default. Register one concrete singleton `SqliteConversationStore`, then alias `IConversationStore`, `IToolExecutionJournalStore`, `IJournaledConversationCommitStore`, and `IConversationJournalMaintenanceStore` to that same instance using `TryAdd` semantics. Do not create separate stores/factories for each port.
- `SqliteConversationStoreFactory.CreateAsync(...)` retains its signature and returns the concrete store implementing all four capabilities. Raw scopes use it through the journal port; service scopes use its atomic capability; applications can call its orphan maintenance method directly or through the optional port.

If custom stores/ports are already registered, validate that automatic journaled service execution uses the configured conversation store's atomic capability and its exact journal instance. Reject mixed stores before executing tools. Standalone raw scopes may use any journal store without a history capability. Explicit `BeginTurnAsync` can opt into the available capability even when `Enabled` is false; enabled automatic methods require valid configuration, while legacy streaming retains its separate request boundary.

Options are consumed as immutable validated values by a scope. Do not change cleanup/owner semantics mid-turn through hot-reloaded options. Registration and service construction must not run schema-changing commands until normal store initialization; initialization applies the additive migration on first use.

## Documentation and sample deliverables

Create a future `docs/tool-execution-journal.md` guide and link it from existing documentation when the feature is implemented. Explain:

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
