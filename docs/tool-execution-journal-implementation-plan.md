# Tool-execution journal: implementation roadmap

This is the implementation plan for [Generic tool-execution journal for interrupted-turn recovery](tool-execution-journal-plan.md). Phases 01-08 are implemented; completion evidence is recorded in the [contracts phase](tool-execution-journal-phase-01-contracts.md#verification-and-revised-exit-gate), [SQLite phase](tool-execution-journal-phase-02-sqlite.md#implementation-evidence-and-exit-gate), [executor phase](tool-execution-journal-phase-03-executor.md#implementation-evidence-and-exit-gate), [scope phase](tool-execution-journal-phase-04-turn-scope.md#implementation-evidence-and-exit-gate), [conversation phase](tool-execution-journal-phase-05-conversations.md#implementation-evidence-and-exit-gate), [manual/streaming phase](tool-execution-journal-phase-06-manual-streaming.md#implementation-evidence-and-exit-gate), [review/configuration phase](tool-execution-journal-phase-07-review-configuration.md#implementation-evidence-and-exit-gate), and [release verification phase](tool-execution-journal-phase-08-verification.md#implementation-evidence-and-exit-gate). The source assessment remains unchanged.

## Public API boundary

V1 supports application usage with SQLite as the journal backend. `ToolExecutionJournal` supplies review, acknowledgement and explicit purge operations; raw/manual callers invoke tools through their scopes. Backend writes, executor/context ports, atomic commit capabilities, serializer DTOs and validation helpers are internal. Phase 01 exposes 18 execution types and 7 conversation types, with an API allowlist test. Phase 04 adds only `JournaledTurnScope` and `ModelRequestCapture`; other phases do not publish additional protocol types. See [phase 01](tool-execution-journal-phase-01-contracts.md) for the definitive boundary. Existing custom conversation stores remain supported with journaling disabled; third-party journal backends are not a v1 extension promise.

## Phase files and dependencies

| Phase | Deliverable | Prerequisites | Exit gate |
| --- | --- | --- | --- |
| [01: Contracts and invariants](tool-execution-journal-phase-01-contracts.md) | Application facade/review API, internal write token/ports, state invariants | Source assessment | Every state transition and failure has an unambiguous contract |
| [02: SQLite ledger and serialization](tool-execution-journal-phase-02-sqlite.md) | Additive migration, versioned evidence, durable store operations | 01 | Evidence survives reopening; transitions are atomic; existing data is preserved |
| [03: Shared tool executor](tool-execution-journal-phase-03-executor.md) | One invocation boundary for local and MCP-backed `AIFunction` tools | 01, 02 | Checkpoint precedes invocation; outcome precedes further work; existing result behavior is preserved |
| [04: Raw and in-memory turn scopes](tool-execution-journal-phase-04-turn-scope.md) | Explicit scope identity, transcript buffering, raw-client capture and cleanup | 01-03 | Failed/abandoned scopes remain reviewable and never replay tools |
| [05: Automatic conversations and atomic commit](tool-execution-journal-phase-05-conversations.md) | Domain integration, service orchestration, atomic SQLite history/journal completion | 01-04 | A tool can finish while the turn fails without entering ordinary history |
| [06: Manual and streaming workflows](tool-execution-journal-phase-06-manual-streaming.md) | `IConversationTurn`, grouped generation/invocation/continuation, early-disposal cleanup | 04, 05 | A complete manual exchange uses one scope; unsuccessful streams dispatch no collected tools |
| [07: Review, configuration, and documentation](tool-execution-journal-phase-07-review-configuration.md) | Typed review data, acknowledgement, single-turn/orphan purge, opt-in registration and guidance | 02, 05, 06 | Applications can review and explicitly clean up evidence without changing surviving model history or execution policy |
| [08: Failure verification and release gates](tool-execution-journal-phase-08-verification.md) | Deterministic failure matrix, real-process crash tests, compatibility/package checks | 01-07 | All specified invariants pass offline and on SQLite restart |

Execute the phases in this order for integration simplicity. Phase-specific tests accompany each implementation; phase 08 adds cross-boundary and process-termination coverage rather than postponing testing until the end. Each phase is intended to be a reviewable change with its own exit gate.

## Repository integration map

The repository was inspected on 2026-11-19. The relevant existing boundaries are:

| Current location | Observed behavior | Planned responsibility |
| --- | --- | --- |
| [Conversation.cs](../src/AI/Chat/Conversation.cs) | `RunToolLoopAsync` invokes tools serially; exceptions become correlated results; cancellation rolls back messages | Use the shared executor and explicit turn context; capture evidence before rollback |
| [ConversationService.cs](../src/AI/Chat/ConversationService.cs) | Runs completion before appending messages/creating history, then records usage | Own journaled conversation scopes and atomic commit; distinguish ancillary failure after commit |
| [IConversationStore.cs](../src/AI/Chat/IConversationStore.cs) | Appends use message-count concurrency; metadata mutations use `UpdatedAt` | Keep the interface unchanged; add an internal optional atomic commit capability |
| [StreamingFunctionCallAccumulator.cs](../src/Core/StreamingFunctionCallAccumulator.cs) | Collects original calls, including duplicates; does not track successful stream completion | Reuse collection behavior; the new scope owns completion eligibility |
| [StreamingResponseExtensions.cs](../src/Core/StreamingResponseExtensions.cs) | Aggregates updates while preserving provider reasoning and LLama replay data in memory | Reuse for live completed responses; sanitize separately for journal persistence |
| [ConversationDbContext.cs](../src/Storage/Sqlite/ConversationDbContext.cs) | Normalized history plus usage; UTC timestamp conversion; search outside the EF model | Add two journal tables without history/search relationships |
| [MessageMapper.cs](../src/Storage/Sqlite/Mapping/MessageMapper.cs) | Serializes polymorphic AI content with `AIJsonUtilities.DefaultOptions`; omits message raw runtime state | Match AI JSON conventions and add journal-specific capture diagnostics |
| [SqliteConversationStore.cs](../src/Storage/Sqlite/SqliteConversationStore.cs) | Short-lived contexts and immediate SQLite write transactions | Implement journal writes and history completion without transactions across network/tool awaits |
| [FreshSchemaTests.cs](../tests/Storage.Sqlite.Tests/FreshSchemaTests.cs) | Asserts one current initial migration and preservation of incompatible legacy databases | Update expected migration count for the additive journal migration; preserve legacy rejection behavior |

The existing supported schema starts at `20261116221642_InitialCreate`. The new migration upgrades that schema. It does not replace the historical pre-hierarchy export/import requirement described in [storage-sqlite.md](storage-sqlite.md).

## Decisions shared by every phase

1. Journaling is opt-in. Existing method signatures and non-journaled persistence behavior remain available. Adding `BeginTurnAsync` to `IConversationService` requires a compatibility-preserving default interface implementation for external service implementations, as specified in phase 01.
2. Invocation evidence is separate from ordinary conversation history and full-text search. An incomplete journaled logical turn contributes no ordinary messages, including the user message and intermediate calls/results.
3. `TurnId` identifies a logical exchange; `AttemptId` identifies one execution attempt. Provider `CallId` is preserved for correlation and is never a uniqueness, retry, or idempotency key.
4. A persisted checkpoint without an outcome is unknown. It cannot establish whether dispatch began or whether external state changed. `Returned`, `Threw`, and `Cancelled` describe observations, not external-state guarantees.
5. Required journal writes fail closed: checkpoint failure prevents dispatch; outcome/snapshot capture failure stops later tool invocation and model continuation. Journal failures are exposed separately from ordinary tool errors.
6. Once invocation begins, persistence of its observation and interruption cleanup use an independent bounded cancellation budget, default five seconds. Request cancellation continues to govern pre-dispatch checkpoints and model execution.
7. SQLite atomically commits history and journal completion. Configuration for a store-backed scope must provide that capability against the same journal backend before tools can run. A raw/in-memory scope can complete its journal without a conversation-store commit.
8. Streaming remains manual. A stream must be fully and successfully consumed and assembled before its calls become eligible for execution. Early disposal is interruption, handled in `finally`.
9. Review and acknowledgement never execute tools, certify effects, change history, or imply consent for another execution. There is no automatic retry, deduplication, recovery replay, effect rollback, retention expiry, or age-based ownership takeover.
10. This is an invocation ledger with boundary snapshots, not token-level persistence or full event sourcing. Snapshots are ordered and versioned; process termination can lose output since the last persisted boundary.
11. Conversation deletion preserves journal evidence. Applications can explicitly invoke `ToolExecutionJournal.PurgeOrphanedAsync` over the same backend to purge conversation-backed journals whose conversation no longer exists. Bulk orphan cleanup skips active turns by default and excludes raw/in-memory/unassociated journals; quiesced callers can expressly include active orphans. No automatic cleanup or database-file reset is implied.

## Completion evidence

| Source requirement | Implementation phases | Verification |
| --- | --- | --- |
| Internal journal/executor/commit protocol, public application scopes/facade; unchanged conversation-store port | 01, 03-06 | V19, V28, V43, compatibility fixtures |
| Fresh attempt IDs, reused call IDs, serial checkpoint/outcome gating | 01-03 | V06-V15, V30 |
| Raw/in-memory, automatic, and grouped manual streaming workflows | 04-06 | V01-V05, V19-V28 |
| Cancellation cleanup, partial capture, early disposal, checkpoint-boundary crash loss | 03, 04, 06 | V07-V08, V16-V18, V22-V25, crash matrix |
| Additive SQLite migration, version checks, AI JSON, minimal capture-error outcome | 02 | V11, V30, V37, V39, serialization matrix |
| Atomic history/journal completion, append conflicts, failed creation, usage after commit | 05 | V29, V31-V36, commit crash boundaries |
| Reviewable unfinished/orphaned evidence, no replay/age-based cancellation, acknowledgement | 01, 02, 07 | V20, V34, V40-V41, restart query checks |
| Separate search/history visibility, retention after deletion, explicit single-turn/orphan purge | 01, 02, 05, 07 | V33, V38, V42, V45, V47-V51, isolation checks |
| Opt-in defaults and unchanged existing streaming request boundaries | 05-07 | V43-V44, existing streaming suites |

Each phase file defines implementation targets, signatures, behavior, and success verification. The final release gate is the matrix in phase 08. The assessment's previously reported 24 conversation/tool checks and 23 SQLite/service checks are historical observations only; fresh implementation commands/results are recorded in the completed phase files.

Original planning-deliverable acceptance: all eight phase files were present in `docs`, links between existing documents resolved, proposed contracts were consistent across phases, every source requirement mapped to implementation and verification, and that planning change modified no source code, migrations, tests, or package files. Subsequent implementation uses each phase's exit gate.
