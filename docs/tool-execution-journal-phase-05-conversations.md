# Phase 05: Automatic conversations and atomic history completion

Prerequisites: [contracts](tool-execution-journal-phase-01-contracts.md), [ledger](tool-execution-journal-phase-02-sqlite.md), [executor](tool-execution-journal-phase-03-executor.md), [scope](tool-execution-journal-phase-04-turn-scope.md). Next: [manual streaming](tool-execution-journal-phase-06-manual-streaming.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Objective and existing boundaries

Route the existing automatic conversation tool loop through internal `IToolExecutor`, and add a journal-enabled orchestration path in `ConversationService`. SQLite explicitly implements internal `IJournaledConversationCommitStore` so history and journal completion become visible together. Preserve `IConversationStore` and disabled-mode request behavior.

The existing `Conversation.CompleteAsync` appends a user message, runs tools and model continuation, and rolls back its live messages on failure. `ConversationService` only then appends history/creates the conversation and writes usage. The journal-enabled path must preserve observed execution evidence independently of that rollback and must not persist unfinished messages.

## Domain integration

Keep model interaction, message ordering, tool-call selection, serial iteration, and roundtrip limits in the conversation domain. Persistence implementations and commit/cleanup ownership remain in the scope/service. Do not inject `IConversationStore` or EF types into `Conversation`.

Implemented internal domain signatures:

- `Task<JournaledAutomaticTurnResult> RunJournaledToolLoopAsync(JournaledTurnScope scope, ChatOptions? options, CancellationToken cancellationToken)`.
- `IReadOnlyList<ToolCallReference> CollectCalls(ChatResponse response, int modelRequestIndex, Guid turnId)` (or equivalent shared scope collector).

`JournaledAutomaticTurnResult` contains ordered responses, `bool ExchangeComplete`, and optional incomplete reason. The scope is the canonical current-turn buffer on this path; loaded `Conversation.Messages` provides completed baseline history and is not promoted to persisted/live completed history before success. This avoids a second independent journal transcript or a rollback that destroys evidence. Existing non-journaled methods retain their documented live append/rollback behavior.

For the journaled loop:

1. The service begins a scope with the initial user message and outbound shaped baseline history.
2. The domain requests one response through `scope.GenerateResponseAsync`, which appends/registers it.
3. If there are executable calls and the roundtrip budget allows them, invoke serially through `scope.InvokeToolAsync`. Its shared executor receives the explicit scope context and appends correlated results after durable outcomes.
4. Only after the whole call batch has durable results can the next model request occur. Increment the roundtrip count consistently with the existing loop.
5. A final successful response with no executable calls is exchange-complete. Calls left at the roundtrip limit are incomplete, even though legacy `CompleteAsync` returns its last call-producing response.
6. Model failure/cancellation interrupts the scope before buffers are released; ordinary history remains at the loaded baseline. A caught ordinary tool exception can still be delivered to the model after its `Threw` observation is durable, matching existing behavior.

Replace the legacy private invocation implementation with the shared executor using null context on the disabled path. Preserve exact tool resolution, result correlation, exception mapping, sequential execution, and telemetry counts. Preserve current provider flag handling; this refactor must not introduce an unrelated tool-selection policy.

## Service construction and compatibility

Retain the existing `ConversationService` constructor signature exactly. Add a distinct internal overload accepting an internal `ConversationJournalDependencies` collaborator after the existing four required parameters, followed by optional summarizer/context builder. It contains the internal executor, optional configured `ToolExecutionJournal` facade, and captured options; the old constructor delegates to disabled defaults. DI chooses an explicit factory, avoiding constructor-selection ambiguity.

Do not add optional parameters to an existing compiled constructor and remove the old signature. Keep `CompleteAsync`, `CompleteStreamingAsync`, and `CreateConversationAsync` signatures unchanged. `IConversationService.BeginTurnAsync` is added as defined in phase 06 with the compatibility default described in phase 01.

When `ToolExecutionJournalOptions.Enabled` is false, existing methods follow their existing persistence path. When true, non-streaming automatic completion and initial-message creation use a journaled scope and the atomic commit capability. Calling the new explicit `BeginTurnAsync` is itself opt-in to journaling, irrespective of the automatic-method switch.

Before model/tool work, validate:

- A store-backed journal adapter is available on the configured `IConversationStore`.
- Its internal `JournalStore` is used; a separately configured `ToolExecutionJournal` must wrap that exact backend instance. No best-effort two-store commit is permitted.
- Cleanup timeout and owner identifier are valid, path is canonical, supplied client/message are valid, and an existing conversation can be loaded.
- Context shaping runs once over loaded completed history using the existing `IChatContextBuilder` and client/options metadata. Current-turn messages bypass shaping. Failure here dispatches no current-turn tools.

Do not reject a non-journaled custom store merely because it lacks the optional capability. Journaled configuration failure occurs before tool dispatch and is explicit rather than silently disabling evidence capture.

## Automatic completion and initial creation

For enabled `CompleteAsync`:

1. Load history and its message count; allocate one turn ID and owner identity shared by journal, telemetry, and usage rows.
2. Begin the durable scope with `ConversationStore` mode, loaded count, user message, and shaped request history.
3. Run the domain tool loop through that scope.
4. On successful complete exchange, assign stable GUID message IDs once, prepare a detached final snapshot, and call atomic append.
5. Apply the authoritative completed journal record to the scope, then record per-response usage and trigger naming as applicable.
6. Return existing response shape; include any post-commit failures through the explicit reporting policy below.

For enabled `CreateConversationAsync` with an initial message, allocate the conversation ID and validate path before execution, but do not create its ordinary row yet. Begin the journal associated with that ID/base count zero. Run the same loop and atomically create conversation, missing folders/ancestors, messages, and journal completion. If generation/tools/commit fail, journal evidence survives even though no conversation row exists.

Empty conversation creation remains its existing atomic operation with no model/tool invocation; no artificial execution attempt is required. Disabling journaling preserves existing initial-creation behavior.

Roundtrip exhaustion or outstanding manual calls on the automatic journaled path raise `JournaledTurnIncompleteException`, containing turn ID, reason, and available responses. The scope is interrupted and not committed. Do not silently save an unfinished call exchange or automatically run beyond the configured limit.

## Atomic SQLite commit implementation

Implement these phase 01 signatures explicitly through internal `IJournaledConversationCommitStore` on `SqliteConversationStore`; do not publish its request/result DTOs or protocol methods:

- `Task<JournaledConversationCommitResult> CommitCreateAsync(JournaledConversationCreate request, CancellationToken cancellationToken = default)`.
- `Task<JournaledConversationCommitResult> CommitAppendAsync(JournaledConversationAppend request, CancellationToken cancellationToken = default)`.
- Property `IToolExecutionJournalStore JournalStore` returns this same object.

`JournaledConversationCommitResult` includes `ExecutionTurnRecord CompletedTurn`, turn/conversation IDs, committed message count, and updated conversation timestamp. Return it only after the transaction has committed. Use helpers sharing the same context/transaction; do not call public `CreateAsync`, `AppendMessagesAsync`, or `CompleteTurnAsync` in separate transactions.

Both commits:

1. Pre-capture final transcript and pre-map safe message content before opening the write transaction where possible. A serialization failure must not partially write history.
2. Obtain one immediate SQLite write transaction and validate active journal, expected version/owner, matching conversation ID, `ConversationStore` mode, complete exchange, and no unresolved attempts.
3. For append, require an existing conversation and the expected next message-order index, exactly as the existing store contract specifies. Preserve metadata/path changes made since load; use the current stored row, and advance `UpdatedAt` strictly.
4. For create, require no existing conversation ID, validate canonical path, create missing folder ancestors within this transaction, and write conversation metadata/messages.
5. Write all message/content rows in order; let the existing history FTS triggers run normally. Do not index snapshots or attempt payloads.
6. Append final snapshot, set journal completed/timestamp, increment journal version, save, and commit the same transaction.

Concurrent appends yield one success and one `ConcurrencyConflictException`; the losing turn retains invocation evidence and is interrupted on cleanup. A rename/flag/path change should not become a false append conflict when the message count is unchanged. A deleted conversation yields `KeyNotFoundException`, leaving journal evidence intact. Never reload and re-execute tools automatically after a conflict.

## Commit ambiguity and ancillary failure

A commit can become durable before its acknowledgement is received. On an exception at/after commit, perform bounded read-only reconciliation through `GetReviewAsync` where possible:

- If this turn is completed and committed message IDs agree with the prepared commit, adopt completion and report the acknowledgement/ancillary error with `HistoryCommitted = true`.
- If the transaction is confirmed not committed, interrupt the active scope under its current version and keep history unchanged.
- If durable state cannot be established, expose `JournaledConversationCommitException` with `CommitMayHaveSucceeded = true`. Do not claim rollback, replay, or change a possibly completed journal. A later query resolves its evidence.

Interruption writes use active-status/version checks, so cleanup can never rewrite a completed journal. Cleanup conflict after successful commit is resolved as completed-state observation, not an unfinished turn. No automatic append/create retry follows ambiguous commit acknowledgement.

Usage recording and naming happen after history/journal commit. Usage failure cannot roll back either or change journal status. Public scope result `ConversationTurnCommitResult` exposes turn/conversation IDs, completion time, ordered responses, and `IReadOnlyList<PostCommitDiagnostic> Diagnostics`. `PostCommitDiagnostic` contains `string Stage` (such as usage or commit acknowledgement), `ToolErrorDiagnostic Error`, and optional affected model-request index. Explicit `CommitAsync` returns a committed result with usage diagnostics rather than reporting the exchange as interrupted. For existing automatic methods with journaling enabled, preserve failure visibility by throwing `JournaledConversationPostCommitException` with `HistoryCommitted = true`, turn/conversation IDs, responses, and original usage error. Applications can distinguish this from an uncommitted turn. Auto-naming retains its existing caught/logged failure behavior.

Usage uses the scope's turn ID and one row per completed model response. Assign stable usage row IDs before attempting writes; do not repeat history or tools to repair missing usage. v1 may leave partial usage rows after usage failure; automatic reconciliation of usage is out of scope.

All collaborator, automatic-loop result and prepared/atomic-completion types remain internal. `ConversationTurnCommitResult.CompletedTurn` is internal for scope adoption; applications receive its flattened success metadata and diagnostics. The phase adds no public backend capabilities or construction dependencies. Preserve [phase 01's application API boundary](tool-execution-journal-phase-01-contracts.md).

## Success verification criteria

| Scenario | Required assertion |
| --- | --- |
| Tool returns, then final generation throws/cancels | Durable returned observation/result remains; ordinary history contains none of the unfinished turn |
| Tool changes state before throwing | Durable `Threw`; correlated error can reach model; no claim of rollback of external state |
| Checkpoint/outcome failure | Entry blocked or later calls stopped; service cannot save unfinished history |
| Automatic success | All user/call/result/final messages committed in order and journal completed in the same transaction |
| Roundtrip limit | Disabled path retains old last-response behavior; enabled path leaves interrupted journal and unchanged history |
| Concurrent append | One history append wins; losing turn keeps evidence; no silent re-execution |
| Initial turn fails/create transaction fails | No conversation/messages/folders from failed creation; associated journal remains queryable |
| Conversation deletion/path/metadata race | Deletion retains evidence; metadata races preserve current row/path and normal append concurrency semantics |
| Usage failure after commit | History/journal stay complete; caller receives a committed result/typed post-commit error; no attempt duplicated |
| Commit acknowledgement ambiguity | Reconciliation is read-only; completed state is never changed to interrupted; unresolved ambiguity is reported accurately |
| Disabled/custom-store compatibility | Existing automatic tests pass without journal calls or optional commit capability |

Exit gate: real SQLite integration and injected commit faults prove all-or-nothing history/journal completion, while failed automatic turns remain outside ordinary history.

## Implementation evidence and exit gate

Phase 05 is implemented. [Conversation.cs](../src/AI/Chat/Conversation.cs) routes legacy tool
invocation through the shared executor with null context and drives the enabled automatic loop
using the scope's canonical buffer. Completed baseline history is shaped once; current-turn
messages bypass shaping. Roundtrip exhaustion interrupts the journaled exchange and raises the
typed incomplete exception while the disabled path preserves its last-response behavior.

[ConversationService.Journal.cs](../src/AI/Chat/ConversationService.Journal.cs) validates the
optional atomic capability and exact journal backend before model work, begins store-backed
scopes, and defers initial conversation creation until the exchange completes. The existing
public constructor remains exactly available; an internal collaborator and the explicit DI
factory supply captured journal options and the executor. Registering
`ToolExecutionJournalOptions { Enabled = true }` opts existing non-streaming automatic methods
into this path. Empty creation remains independent of journal capabilities. Grouped manual
`BeginTurnAsync` implementation and streaming integration remain Phase 06 work.

[SqliteConversationStore.JournalCommit.cs](../src/Storage/Sqlite/SqliteConversationStore.JournalCommit.cs)
explicitly implements the internal atomic commit capability. Safe final evidence and history
rows are prepared before the immediate write transaction. Owner/version, conversation identity,
base count, complete exchange, durable call occurrences and stable message IDs are validated
before writing history. Creation includes missing folder ancestors; append reads the current
metadata and retains message-count concurrency. History/FTS updates and the final completed
journal snapshot commit together. No transaction spans model/tool awaits.

The scope assigns message IDs once and carries them into responses, history, snapshots and
usage references. Commit errors trigger bounded read-only review. Confirmed completion is
adopted, including a terminal-state race during cleanup; an unresolved commit suppresses
disposal writes and reports `CommitMayHaveSucceeded`. Usage runs after commit with preassigned
row IDs. Ancillary failures produce committed diagnostics and the automatic methods' typed
`HistoryCommitted` exception. Neither reconciliation nor usage repair replays tools or retries
history. Naming keeps its existing caught/logged background behavior.

Verification on 2026-11-19:

- [SQLite automatic conversation tests](../tests/Storage.Sqlite.Tests/JournalConversationTests.cs)
  and [atomic commit validation tests](../tests/Storage.Sqlite.Tests/JournalConversationCommitTests.cs):
  **39 passed**. They cover returned tools followed by model failure/cancellation and SQLite
  reopening, duplicate call IDs, ordered successful history/usage, context shaping, external
  state changes followed by a durable throw, checkpoint/outcome/final-capture failures,
  roundtrip exhaustion, initial-generation failure, empty creation and configuration rejection.
  Faults after actual history/journal writes prove rollback of both and of new folders;
  independent readers paused before commit observe neither history nor journal completion.
  Concurrent automatic appends produce one winner and one conflict with retained evidence.
  Deletion retains orphan evidence; path/name/flag races preserve the current metadata.
  Lost commit acknowledgement, unavailable reconciliation, cleanup racing a completed commit,
  partial usage failure, and invalid atomic requests never duplicate tool execution.
- `dotnet test tests/AI.Tests/AI.Tests.csproj --no-restore --verbosity quiet`: **134 passed**,
  including the exact public API allowlist, original constructor signature, and custom-store
  enabled/disabled compatibility.
- `dotnet test tests/Core.Tests/Core.Tests.csproj --no-restore --verbosity quiet`: **617 passed**,
  including shared executor and raw/in-memory scope regressions.
- `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --no-build --no-restore --verbosity quiet`:
  **276 passed**.
- `dotnet build Simulacrum.slnx --no-restore --verbosity minimal`: all projects built with
  **zero warnings/errors**.
- Modified documentation links and `git -c core.whitespace=cr-at-eol diff --check` passed,
  respecting the existing CRLF conversation source files.

Exit gate is satisfied for Phase 05: real SQLite transactions, independent readers, reopening
and injected commit faults prove all-or-nothing history/journal completion. A tool can finish
while its automatic turn fails, leaving durable review evidence without any unfinished turn
messages in ordinary history or search.
