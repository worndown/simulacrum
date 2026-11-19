# Phase 06: Grouped manual and streaming conversation turns

Prerequisites: [raw scope](tool-execution-journal-phase-04-turn-scope.md), [conversation/commit integration](tool-execution-journal-phase-05-conversations.md). Next: [review and configuration](tool-execution-journal-phase-07-review-configuration.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Objective and change surface

Use public `IConversationTurn`/`ConversationTurnRequest` from phase 01 and add an internal `ConversationTurn` adapter under `src/AI/Chat/`. Implement `IConversationService.BeginTurnAsync` so collection, caller-selected invocation, model continuation, and final commit share one logical journaled turn. Reuse `JournaledTurnScope` rather than create an independent streaming journal implementation.

Existing `CompleteStreamingAsync` methods remain manual and keep their existing request-level persistence boundaries. They do not acquire a scope spanning a later caller-owned tool invocation or another request. Grouped tool journaling is explicit through `BeginTurnAsync`/`IConversationTurn`; raw callers use phase 04. The automatic-method `Enabled` switch does not silently reinterpret legacy streaming calls as grouped turns.

This phase implements the already-declared conversation API and adds no public adapter, executor, commit or request-state types. The public commit result is flattened success metadata/diagnostics; the internal authoritative turn record is used by the adapter only. See [phase 01](tool-execution-journal-phase-01-contracts.md).

## Service and turn contracts

Implemented service signature:

`Task<IConversationTurn> BeginTurnAsync(ConversationTurnRequest request, IChatClient client, CancellationToken cancellationToken = default)`.

`ConversationTurnRequest` contains `Guid? ConversationId`, required `ChatMessage UserMessage`, `ChatOptions? Options`, and `string Path = ConversationPath.Root`. Null conversation ID requests deferred new creation; existing ID loads its completed history. Path applies to new conversations; reject a non-default path on an existing-conversation request to avoid implying a move. Path changes remain normal store operations.

`IConversationTurn` extends `IAsyncDisposable`. Properties:

- `Guid TurnId`, `Guid ConversationId`, `string OwnerId`, `ExecutionTurnStatus Status`.
- `IReadOnlyList<ChatMessage> Transcript`, `IReadOnlyList<ChatResponse> Responses`, `IReadOnlyList<ToolCallReference> PendingToolCalls`.

| Method signature | Meaning |
| --- | --- |
| `Task<ChatResponse> GenerateResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default)` | One manual non-streaming model response against the buffered transcript |
| `IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default)` | One manual streamed response; emits updates but invokes nothing |
| `Task<FunctionResultContent> InvokeToolAsync(ToolCallReference call, ChatOptions? options = null, CancellationToken cancellationToken = default)` | Execute one complete registered call through the shared executor and append its durable correlated result |
| `Task<ConversationTurnCommitResult> CommitAsync(CancellationToken cancellationToken = default)` | Validate complete exchange and atomically create/append history with journal completion |
| `Task AbortAsync(TurnInterruptionReason reason = TurnInterruptionReason.ExplicitAbort, CancellationToken cancellationToken = default)` | Mark interruption and capture evidence using bounded cleanup |
| `ValueTask DisposeAsync()` | Abandon an uncommitted scope with evidence retained; do not commit on disposal |

Turn methods use the client passed to begin; no globally selected client. Null options default to the request's options. Invocation defaults to the originating response's snapshotted tool registration, preserving which `AIFunction` was offered for that request. Explicit per-operation options can override tool selection; capture original requested arguments and selected tool name regardless. Clone option containers/tool lists at request start while preserving live function references; provider functions themselves are not serialized.

Add the service method with a default interface implementation that throws `NotSupportedException` for external implementations not adopting journaled turns. The repository `ConversationService` fully implements it. Keep all old method/constructor signatures available.

## Begin, generation, invocation, and commit sequence

1. Validate client/message/path/journal options and same-backend atomic commit capability before any current-turn tool can execute.
2. Load existing completed history and message count, or allocate a new conversation ID without storing it. Capture immutable baseline and shape only that history once.
3. Allocate a logical turn ID, begin durable `ConversationStore` scope with the user message, and return `IConversationTurn`. The application can store identity before generation/invocation.
4. Each generation request uses shaped baseline plus the full buffered current-turn transcript. No new user message is required for continuation; the previous assistant call and appended tool result are already included.
5. Invocation uses registered response positions and appends `ChatRole.Tool` results once, only after durable outcome recording. Results and exceptions follow phase 03 behavior. Multiple calls run serially; later calls wait for preceding outcomes.
6. Continue manually through one or more streamed/non-streamed responses. Automatic tool invocation remains disabled for these methods even if an ordinary `Conversation.AutoInvokeTools` setting is true.
7. Commit only after a successful final response, no outstanding calls, no open/failed stream, no unknown attempt, and no latched interruption/journal failure. Use phase 05 atomic create/append and return its commit/usage diagnostics.
8. On error, cancellation, abort, or disposal, capture available current-turn data; no buffered messages are appended to ordinary history. External effects and journal rows remain.

Calls and results already buffered in this scope must never be sent through `CompleteAsync` as a new user/tool message just to continue; that would create a separate logical turn and persistence boundary. Documentation should show the turn object's continuation methods explicitly.

## Streaming eligibility and cleanup

Use a new `StreamingFunctionCallAccumulator` per model request when collecting original calls. Keep that helper unchanged: it preserves duplicates and metadata but does not prove stream success. The enclosing model-request capture owns eligibility and response assembly.

The stream wrapper must:

- Register an active model request before enumeration; reject invocation/commit while it is active.
- Buffer each observed update before yielding it, including partial text/reasoning/call data and request-local arrival positions.
- Set successful completion only after exhaustion, provider enumerator disposal, and `ToChatResponseWithRawRepresentation` aggregation all succeed.
- Register call references against the assembled response, preserving original call IDs, order, structured arguments, and available metadata. Do not deduplicate repeated IDs or reconstruct fragmented JSON in the accumulator.
- On exception/cancellation/early consumer disposal, execute interruption capture in `finally`, including the available partial updates. Discard invocation eligibility for every call collected from the unsuccessful request.
- Leave the entire grouped scope incomplete if a continuation stream fails after earlier tools ran. Earlier durable observations survive; ordinary history receives none of this scope.

Classify early disposal separately from request cancellation when no more specific error exists. Exceptions from provider `DisposeAsync` and response aggregation also cause interruption. Do not execute collected calls from a failed stream merely because they appear syntactically complete.

Legacy streaming rollback also needs a verified `finally` path so early enumeration disposal does not leave a stray user message in the domain live view. This restores its documented rollback intent without grouping multiple requests or changing its successful request-level history save. Limit that fix to cleanup behavior and validate existing stream tests.

## Completion, abandonment, and identity behavior

`CommitAsync` freezes the prepared transcript and message IDs before its atomic write. Once committed, repeated commit/dispose on the same in-memory turn returns the cached successful result/releases resources without appending history or recording usage again. This is lifecycle idempotence, not tool execution deduplication. A failed/ambiguous commit follows phase 05 reconciliation and is not blindly retried.

Unexecuted call occurrences remain outstanding. Calling commit on them raises a typed incomplete-turn error; the application may still execute them only if the scope remains healthy. Disposing or explicitly aborting then marks incomplete evidence. A journal failure or unsuccessful stream immediately latches terminal interruption, so those cannot be repaired by catching the error and continuing.

Each new generation request increments the model-request index. Provider call IDs reused in a later response remain separate occurrences; deliberate repeated executor submissions receive fresh attempt IDs. Invocation evidence and transcript correlation must not use a dictionary keyed only by call ID.

Applications render review data themselves; a manual turn API does not automatically show a warning, replay a saved result, approve another call, or perform recovery. An application may start a new turn after reviewing an incomplete scope, which is a distinct logical exchange.

## Success verification criteria

| Scenario | Required assertion |
| --- | --- |
| Stream calls -> execute -> stream final answer -> commit | One turn ID across responses/attempts/usage; history written once after final completion |
| Non-streaming manual -> execute -> non-streaming continuation | Same buffering/correlation/atomicity as streaming, with no automatic invocation |
| Mixed streaming and non-streaming requests | Correct request indices, current transcript included once, final history ordering preserved |
| Call arrives then stream throws/cancels | Zero invocation of all calls from that request; partial evidence captured; history unchanged |
| Early `break`, explicit enumerator disposal, provider disposal failure | Cleanup runs once, calls stay ineligible, stream is incomplete and reviewable |
| Tool returns then continuation stream fails/disposes | Returned result survives reopen; no grouped messages in ordinary history |
| Multiple calls/reused provider IDs | Distinct occurrences/attempts; serial invocation and correlation preserved |
| Commit with outstanding call or active stream | Rejected before any history write; no hidden invocation/continuation |
| Abandoned new conversation | No ordinary conversation row; journal is discoverable by its allocated conversation/turn IDs |
| Repeated commit/dispose after success | No duplicate messages/usage or overwritten completed status |
| Existing streaming APIs | Existing request-level successful persistence and manual behavior retained; early-disposal rollback meets documentation |

Exit gate: a real SQLite manual streamed exchange completes atomically, and interruption at every collection/execution/continuation boundary preserves evidence without adding grouped messages to ordinary history.

## Implementation evidence and exit gate

Phase 06 is implemented. [ConversationTurn.cs](../src/AI/Chat/ConversationTurn.cs) is the
internal manual adapter over `JournaledTurnScope`. The repository service implements
`BeginTurnAsync` through the same begin/atomic-commit orchestration as automatic turns.
An explicit turn works with automatic journaling disabled, validates the exact backend
capability before generation, shapes completed history once, and defers new conversation
creation. No public types or legacy constructors/store signatures were added.

Generation uses the begin client and request defaults, buffers the full current exchange,
and never invokes tools. The shared scope snapshots option containers and tool lists while
retaining live functions; null invocation options select the originating request's
registration, and explicit invocation options override it. Each model request has its own
accumulator. Only successful provider exhaustion, disposal and assembly register its calls;
assembly checks that every collected occurrence survived. Repeated provider IDs and
deliberate repeated submissions retain distinct positions and fresh attempt IDs.

The adapter serializes operations across streaming, execution, commit and ancillary usage.
Commit validation rejects outstanding calls, missing final continuation and active streams
before freezing or writing history. A healthy incomplete turn can still finish its exchange.
Atomic commit failures reuse Phase 05 reconciliation; confirmed completion returns flattened
diagnostics for acknowledgement/usage failures. Repeated successful commit, including after
disposal, returns the cached result without repeating history or usage. Disposal releases
buffers, registrations and adapter references to the client/commit collaborators without
disposing the caller's client.

Unsuccessful streams latch interruption and capture partial updates in `finally`; their
collected calls never become eligible. Earlier tool observations survive continuation
failure and SQLite reopening, with no grouped messages or usage in ordinary history.
Malformed content that cannot be serialized retains the existing capture-error marker and
earlier durable boundaries. [Conversation.cs](../src/AI/Chat/Conversation.cs) also rolls back
legacy streaming in an enclosing `finally`, covering early disposal, provider disposal
failure and assembly failure while preserving successful request-level persistence.

Verification on 2026-11-19:

- [SQLite manual turn tests](../tests/Storage.Sqlite.Tests/JournalManualTurnTests.cs):
  **44 passed**. They cover streamed/non-streamed/mixed creation and append, one-time
  history/usage and stable message IDs, originating/override registration snapshots,
  duplicate IDs and deliberate repeated submissions, serial invocation with independent
  durable reads, active-stream rejection, abandonment/explicit abort, and validation before
  journal allocation. Failure cases cover stream setup, iteration, cancellation, early break,
  explicit/provider disposal, assembly, checkpoint/outcome writes, tool cancellation/late
  return, commit rejection, lost acknowledgement, ambiguous reconciliation and usage failure.
  Collection and continuation cases reopen SQLite and verify retained evidence, unchanged
  completed history, no unfinished search results, and cleanup exactly once. Legacy service
  streaming remains manual with its original successful request boundary under both settings
  of the automatic journaling switch.
- `dotnet test tests/AI.Tests/AI.Tests.csproj --no-build --no-restore --verbosity quiet`:
  **139 passed**, including four new live-view streaming cleanup cases, explicit manual
  custom-store rejection, public API allowlist and external-service/constructor compatibility.
- `dotnet test tests/Core.Tests/Core.Tests.csproj --no-build --no-restore --verbosity quiet`:
  **617 passed**, including shared executor, raw/in-memory scopes and aggregation regressions.
- `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --no-build --no-restore --verbosity quiet`:
  **320 passed**, including existing real atomic-transaction rollback, independent-reader and
  commit-reconciliation coverage reused by the manual adapter.
- `dotnet build Simulacrum.slnx --no-restore --verbosity minimal`: **zero warnings/errors**.
- Modified documentation links and `git -c core.whitespace=cr-at-eol diff --check` passed.

Exit gate is satisfied for Phase 06: a real SQLite manual streamed exchange completes through
the atomic history/journal capability with one logical turn ID. Interruptions across collection,
execution and continuation retain review evidence without promoting grouped messages to
ordinary history. The manual continuation example is in [the conversation guide](conversations.md#grouped-journaled-manual-turns).
