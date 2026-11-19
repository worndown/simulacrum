# Generic tool-execution journal for interrupted-turn recovery

## Assessment

**This has real value for tools that change external state.** It preserves evidence when an action outlives the model response or conversation save. Its value is smaller for inexpensive, read-only tools.

Implement it for **both streaming and non-streaming workflows**, at the invocation boundary:

| Workflow | Recovery gap | Integration |
|---|---|---|
| Non-streaming automatic tools | A tool runs, then a later model call or save fails | Journal the existing tool loop |
| Streaming manual tools | The caller executes a collected call, then execution or continuation is interrupted | Use a journaled scope spanning the whole exchange |
| Raw `IChatClient` callers | Application-owned execution has the same risks | Expose the same scope and executor independently |

The current gap is visible in [Conversation.cs](../src/AI/Chat/Conversation.cs#L278): tools execute before [ConversationService.cs](../src/AI/Chat/ConversationService.cs#L200) persists the turn.

The recommended approach is a **durable invocation ledger plus turn snapshots**, kept separately from model history. Full event sourcing and per-token persistence would add substantial complexity without improving certainty about external effects.

This feature records what was requested and observed. Exactly-once execution requires tool-side idempotency or transactional support.

## Interfaces and integration

- Add an internal `IToolExecutionJournalStore`, independent of `IConversationStore`, for the bundled SQLite ledger. Expose application review, acknowledgement and explicit single-turn/orphan cleanup through the sealed `ToolExecutionJournal` facade. The write protocol is not a third-party backend extension point in v1.
- Add a shared internal `IToolExecutor` for `AIFunction` invocation, including MCP-backed functions. Route the automatic conversation loop through it; manual callers invoke explicitly through their turn scope. Preserve existing tool-result correlation and exception behavior.
- Add `JournaledTurnScope` for raw-client and in-memory workflows. It exposes its identity before execution, buffers the current transcript, accepts responses or streaming updates, and coordinates invocation and completion. Use explicit scope references rather than ambient global state.
- Add `IConversationService.BeginTurnAsync(...)`, returning an `IConversationTurn`. The scope provides manual response generation, streaming, tool invocation, `CommitAsync`, and `AbortAsync`. Invocation appends correlated results to its buffered transcript; subsequent model requests include that transcript.
- Add an internal optional `IJournaledConversationCommitStore` capability for atomically creating or appending completed conversation history and marking its journal completed. SQLite implements it. Store-backed journaled scopes require this capability and validate configuration before executing tools.
- Keep `IConversationStore` unchanged. Journaling is opt-in. Existing streaming methods retain their request-level persistence boundaries; grouped manual workflows use the new turn scope.

The conversation domain retains responsibility for messages and model interaction. Persistence remains in the service and journal implementations.

The [revised phase 01 design](tool-execution-journal-phase-01-contracts.md) defines the public API boundary: application configuration/scopes/review data only, SQLite as the supported backend, one public flattened invocation review, and an internal shared write token. The source findings and safety requirements below are unchanged.

## Execution and storage behavior

**Identity and evidence**

Each logical turn has a `TurnId`, optional `ConversationId`, execution-owner identifier, and ordered transcript snapshots. Each invocation receives a fresh `AttemptId`, with its provider `CallId`, model-request position, tool name, arguments, timestamps, and observed outcome.

Provider call IDs are correlation data, not global uniqueness or idempotency keys. A deliberate repeat produces a new attempt.

**Invocation lifecycle**

1. Resolve the tool and perform local preflight checks. Missing tools or cancellation before dispatch are recorded as not invoked.
2. Persist the invocation checkpoint and available current-turn transcript before entering the tool. If this write fails, do not invoke.
3. Await the tool and record `Returned`, `Threw`, or `Cancelled`, together with the available result or error. A checkpoint without an outcome means **execution outcome unknown**: the process could have stopped before invocation or after an external effect.
4. Persist the outcome before invoking another tool or requesting model continuation. If this write fails, stop the turn and expose the journal failure separately from a tool error.
5. Commit a completed exchange to ordinary conversation history. Outstanding tool exchanges, roundtrip-limit exhaustion, failure, cancellation, or abandonment leave an incomplete journaled scope available for review.

`Returned` means the function returned a value; it does not prove the requested action succeeded. Likewise, an exception or cancellation after invocation began does not prove that external effects were absent.

**Cancellation and transcript capture**

- Checkpoint writes obey request cancellation. Once invocation has begun, outcome and interruption cleanup use a separate, configurable timeout, defaulting to five seconds.
- Capture additional available transcript before rollback, including partial streamed output when cleanup runs. Handle early enumerator disposal through `finally`, as well as exceptions and cancellation.
- Persist at tool boundaries, interruption cleanup, and final completion. A process crash can lose streamed output since the last checkpoint.
- Keep streaming tool execution manual and require successful collection of the complete call-producing stream before invocation.

**SQLite conventions**

Add `ExecutionTurns` and `ToolExecutions` tables through an additive migration; preserve existing conversation data. Journal writes and transitions are atomic and version-checked. Never hold a database transaction open during model or tool execution.

Store versioned transcript payloads using the existing polymorphic AI JSON conventions. Preserve structured arguments and results where serializable; omit runtime SDK objects and flatten exceptions to diagnostic fields. If an outcome payload cannot be serialized, retain a minimal outcome marker with a capture error and stop the turn.

Journal payloads stay outside normal chat search and model history. They survive conversation deletion and failed initial conversation creation, remaining until explicitly purged. No automatic expiry is enabled.

## Recovery behavior and application presentation

Expose typed review records containing the transcript, invocation evidence, interruption reason, and review acknowledgement. The package supplies data; applications render their own review interface.

- For unresolved invocation checkpoints, display: **“A tool may already have run; check its outcome before requesting another execution.”**
- For recorded outcomes, display the result or failure and explain that the response or turn was interrupted.
- Show whether an invocation was definitively not dispatched, returned, threw, or has no recorded outcome.
- Keep incomplete journaled turns out of subsequent model history. Completed turns retain their ordinary messages, calls, and results.
- On restart, expose unfinished records without replaying tools. Do not declare another owner’s execution cancelled solely because it is old.
- Acknowledgement marks evidence reviewed; it does not certify external state or authorize execution.

The warning is advisory. There is no automatic retry, deduplication, rollback, or prevention of deliberate re-execution. Explicit recovery using saved results can be a later addition; v1 provides review and evidence.

## Validation and defaults

Add tests covering:

- Tool returns, then final model generation fails or is cancelled: evidence survives; ordinary history excludes the unfinished turn.
- Interruption during invocation, including a tool that changes state before throwing.
- Checkpoint failure prevents invocation; outcome-write failure stops subsequent execution.
- Multiple calls, reused provider call IDs, missing tools, and cancellation before dispatch.
- Manual streaming across call collection, execution, and continuation; failed streams invoke no collected tools.
- Early stream disposal, partial transcript capture, and process termination at invocation and commit boundaries.
- Atomic history/journal completion, concurrent-append conflicts, failed initial creation, and usage-recording failure after history commits.
- SQLite reopen, migration, serialization failures, explicit purge, and retention after conversation deletion.
- Raw-client integration and unchanged behavior when journaling is disabled.

The targeted baseline checks passed: **24 conversation/tool tests and 23 SQLite/service tests**. No source changes were made.

Defaults agreed: automatic and manual coverage, contracts plus SQLite, checkpoints at tool boundaries, one logical scope for manual workflows, stop on required journal-write failure, and separate journal retention.
