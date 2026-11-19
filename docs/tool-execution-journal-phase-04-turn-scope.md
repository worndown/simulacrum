# Phase 04: Explicit raw-client and in-memory turn scopes

Prerequisites: [contracts](tool-execution-journal-phase-01-contracts.md), [SQLite ledger](tool-execution-journal-phase-02-sqlite.md), [executor](tool-execution-journal-phase-03-executor.md). Next: [conversation integration](tool-execution-journal-phase-05-conversations.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Objective and implementation surface

Add proposed `src/Core/Execution/JournaledTurnScope.cs` and supporting model-request capture types. The public scope implements internal `IToolExecutionContext` explicitly and public `IAsyncDisposable`, owns execution identity and a buffered current-turn transcript, and coordinates the shared executor. It works with an arbitrary `IChatClient` without requiring `IConversationStore`, `ConversationService`, or SQLite.

An in-memory application can use a durable journal with no conversation persistence. Applications obtain the durable journal facade from SQLite; an internal in-memory test journal only proves orchestration, not restart recovery. Store-backed scopes use the same Core coordinator but require the atomic conversation adapter in phase 05.

## Construction and public contract

Proposed factory signature:

`Task<JournaledTurnScope> BeginAsync(ToolExecutionJournal journal, IReadOnlyList<ChatMessage> initialMessages, IReadOnlyList<ChatMessage>? history = null, ExecutionPersistenceMode mode = ExecutionPersistenceMode.Raw, Guid? conversationId = null, Guid? turnId = null, ToolExecutionJournalOptions? journalOptions = null, CancellationToken cancellationToken = default)`.

Only `JournaledTurnScope` and `ModelRequestCapture` are new public execution types in this phase. Public begin accepts Raw/InMemory and rejects ConversationStore before execution. History is the outbound completed baseline; IDs are optional and nonempty when supplied. The owner resolves from the captured options. Resolve the internal default executor, time provider and backend from the bundled configuration/facade; do not expose executor/context injection. Service integration uses a distinct internal factory accepting its start data, executor and time provider. Update the exact API allowlist to include these two scope types.

Internal `JournaledTurnStart` contains identity (optional caller-assigned turn ID resolved before the begin write), persistence mode, completed baseline history, outbound request history (defaults to baseline), initial current-turn messages, and optional base message count. Conversation IDs are informational for raw/in-memory mode. Constructor/factory validation rejects invalid identities/mode/counts before model/tool execution; `BeginAsync` persists the initial snapshot before returning the scope.

Public properties: `Guid TurnId`, `Guid? ConversationId`, `string OwnerId`, `ExecutionPersistenceMode PersistenceMode`, `ExecutionTurnStatus Status`, `IReadOnlyList<ChatMessage> Transcript`, `IReadOnlyList<ChatResponse> Responses`, `IReadOnlyList<ToolCallReference> PendingToolCalls`, and `bool IsBusy`. Views are read-only; external mutation of supplied messages must not alter saved evidence. These identity fields are available immediately after begin, before generation/invocation. Internal `Identity` and `JournalVersion` remain coordinator details.

| Proposed method signature | Behavior |
| --- | --- |
| `Task<ChatResponse> GenerateResponseAsync(IChatClient client, ChatOptions? options = null, CancellationToken cancellationToken = default)` | Manual single model request; append response, register calls and positions, record response/usage metadata in memory |
| `IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingResponseAsync(IChatClient client, ChatOptions? options = null, CancellationToken cancellationToken = default)` | Manual stream wrapper; buffer observed updates before yielding; only successful end/disposal/assembly registers executable calls |
| `ModelRequestCapture BeginModelRequest(ChatOptions? options = null)` | Start application-owned raw-client capture; assign next request index and provide composed `RequestMessages` |
| `Task<FunctionResultContent> InvokeToolAsync(ToolCallReference call, ChatOptions? options = null, CancellationToken cancellationToken = default)` | Validate call belongs to this successfully collected response, invoke shared executor with this explicit context, append result once after durable outcome |
| `Task CompleteAsync(CancellationToken cancellationToken = default)` | Complete a successful raw/in-memory exchange and final snapshot; reject conversation-store mode |
| Internal `PreparedTurnCompletion PrepareCommit()` | Freeze current transcript and expected journal version for the conversation adapter; no database mutation |
| Internal `void ApplyCommittedCompletion(ExecutionTurnRecord completedTurn)` | Adopt the authoritative completed record returned by the atomic commit adapter; validate identity/owner/mode/version and completed status |
| `Task AbortAsync(TurnInterruptionReason reason = TurnInterruptionReason.ExplicitAbort, CancellationToken cancellationToken = default)` | Stop execution and capture interruption with independent bounded cleanup; does not delete evidence/history or roll back effects |
| `ValueTask DisposeAsync()` | Idempotently capture abandoned active scope; terminal scopes release buffers/resources without rewriting journal state |

`ToolCallReference` exposes turn ID, scalar position indices, and original `FunctionCallContent`; its constructor and position object are internal. It is issued only after successful response/stream collection. Correlation and registry keys use positions/occurrences, never provider call IDs. Selecting only some calls leaves the remaining exchange outstanding and prevents commit. Explicit repeat submissions allocate fresh attempts; do not silently suppress them. A new scope is required after interruption.

Internal `PreparedTurnCompletion` contains identity, expected journal version, detached final snapshot, current-turn messages, all response metadata, and exchange-complete validation result. It contains no SQLite entity or conversation-store dependency. The conversation commit result includes the authoritative `ExecutionTurnRecord` needed by `ApplyCommittedCompletion`.

## Application-owned raw-client capture

`ModelRequestCapture` implements `IAsyncDisposable` and exposes `int ModelRequestIndex`, `IReadOnlyList<ChatMessage> RequestMessages`, and:

- `void AcceptResponse(ChatResponse response)` for a successfully completed non-streaming request. Appends exactly once and closes the capture.
- `void AddUpdate(ChatResponseUpdate update)` for each streaming update in arrival order. It preserves call objects/metadata and partial output but does not make calls eligible.
- `ChatResponse CompleteStream()` to aggregate and close a successfully consumed stream using `ToChatResponseWithRawRepresentation`. It is an explicit success assertion for application-owned enumeration.
- `Task AbortAsync(Exception error, TurnInterruptionReason reason = TurnInterruptionReason.ModelFailure, CancellationToken cancellationToken = default)` for a known failure/cancellation. Internally flatten the error and construct the interruption; no public interruption DTO.
- `ValueTask DisposeAsync()` to record interruption if capture was not successfully closed.

`BeginModelRequest` forbids another open capture, unfinished calls from the previous response, or an unresolved attempt. The convenience generation methods own the capture and prove successful stream exhaustion themselves. An application that drives a raw client must call `CompleteStream` only after full successful enumeration; the library cannot observe a stream executed entirely outside its wrapper. Disposed/failed captures never release collected calls for invocation.

The scope does not persist every model response/update as it arrives. Persistence occurs at initial begin, tool boundaries, interruption cleanup, and final completion. A pure text response is buffered until the final completion write. A process crash may therefore lose all current streamed output since the last boundary, which must be documented explicitly.

## Transcript and request composition

1. Hold completed baseline history separately from the current-turn transcript. Requests contain configured outbound baseline history followed by current-turn messages verbatim.
2. Assign model-request indices monotonically per scope. On a complete response, append all messages in original order and register every call occurrence with its message/content position.
3. On a completed stream, use the existing aggregation helper and preserve runtime provider replay state for subsequent live requests. The scope's collector, not `StreamingFunctionCallAccumulator`, owns the stream-success flag.
4. Before invoking, snapshot the current user/assistant/tool transcript, including the full call-producing response and all prior results. Context checkpoint allocates one attempt and updates `JournalVersion` only after a successful store mutation.
5. On return or ordinary tool error, construct a provisional `ChatRole.Tool` message containing the unchanged correlated result. Persist a snapshot including that provisional message with the observation. On success, append the same message to the live transcript once. The wrapper must not append it a second time.
6. On cancellation or outcome-write failure, retain the available observation/result internally for cleanup/review, but prevent any subsequent model/tool work. Capture cancellation diagnostics even when there is no model-facing result message.
7. Capture interruption before discarding scope buffers or allowing the conversation domain to truncate its live view. Snapshot only observed data; partial updates are explicitly marked incomplete, never presented as a completed assistant response.

Keep runtime objects and durable capture objects distinct. Do not deep-serialize requests to compose live provider input; that would lose SDK/reasoning replay metadata. Snapshot materialization performs the sanitization specified in phase 02.

## Local lifecycle, concurrency, and cleanup

One scope is serial by contract. Use an operation gate to reject overlapping model, streaming, invocation, completion, or abort operations; do not hold that gate across a second independently running operation that could deadlock disposal. Internal checkpoint/outcome callbacks belong to the active invocation and may mutate the journal under that operation.

Allow only one unresolved attempt per scope. After required capture/write failure, latch interruption immediately so a caller that catches the error cannot request continuation. If the failure includes an authoritative `DurableTurn` from a committed minimal capture marker, adopt its version before interruption cleanup. Do not guess an advanced version after an ambiguous database acknowledgement. Successful best-effort cleanup never clears this latch. An interrupted/abandoned scope cannot be resumed in v1; its data remains read-only review evidence.

Streaming cleanup belongs in `finally`. Track successful exhaustion and aggregation explicitly; disposing an enumerator after yielding a partial update must capture `StreamDisposed` and keep calls ineligible. Dispose the provider enumerator before declaring success; a disposal exception is stream failure. If aggregation fails, retain raw available updates for diagnostic capture and interrupt.

Outcome persistence and unwinding share the bounded cleanup budget from phase 03. Implement internal `IToolExecutionContext.GetCleanupToken` by retaining one independent `CancellationTokenSource(timeout, timeProvider)` through outcome persistence and interruption cleanup; release it only after successful operation completion or unwinding. Never replace the source in a nested `finally` or link it to request cancellation. Preserve the original model/tool/cancellation error and surface cleanup failure separately via `ToolExecutionJournalException`. When scope disposal is the only observable failure, report its journal failure to the caller. Repeated disposal must not append duplicate interruption snapshots or overwrite a completed journal.

Do not cancel an in-flight tool by disposing the scope in another thread. Reject concurrent disposal while execution is active or wait for the owned operation to unwind under its cancellation policy; the serial-call contract must be explicit. A crashed process leaves active/unknown records without cleanup, which later queries expose unchanged.

## Completion validation

`CompleteAsync` and `PrepareCommit` require all of the following:

- No open/failed stream, in-flight model request, invocation, journal failure, or interruption.
- No unresolved durable attempt and no outstanding executable call occurrence.
- At least one successfully completed model response in the logical exchange, with the final response producing no executable calls. A request with calls followed by manual execution still requires a successful model continuation for a completed exchange.
- All appended tool results have their correct provider correlation and response occurrence; duplicated provider IDs alone do not collapse exchanges.
- Final capture succeeds; for conversation-store mode only the atomic commit adapter may mark completion.

If a caller stops at outstanding calls or a roundtrip limit, abort/dispose leaves an incomplete reviewable scope rather than committing its buffered transcript. The scope does not automatically execute missing calls or request a final response on behalf of manual callers.

## Success verification criteria

| Scenario | Passing evidence |
| --- | --- |
| Raw non-streaming request/tool/continuation | One turn ID, ordered transcript, correlated result in next request, standalone completion persisted |
| Raw streaming capture | Calls are unavailable before `CompleteStream`; full stream preserves ordered calls and runtime metadata |
| Identity before execution | Application observes turn ID before fake client/function entry signals |
| In-memory workflow with durable SQLite journal | No history store required; reopen shows completed/interrupted evidence |
| Abandonment/disposal | Current transcript captured once, status interrupted, no replay on reopen |
| Partial stream/early break/aggregation failure | Partial output retained where capture succeeds, zero eligible invocations and no completed journal |
| Continuation after journal failure | Rejected even if caller catches original failure and cleanup later succeeds |
| Context shaping | Baseline outbound history may differ; current turn remains verbatim; snapshots never become future completed history automatically |
| Scope concurrency and foreign call reference | Overlapping operations and references from another turn fail before dispatch |
| Standalone versus store-backed completion | Raw/in-memory completes directly; store-backed scope rejects direct completion and requires authoritative atomic commit record |

Exit gate: both convenience wrappers and application-owned capture demonstrate one coherent scope across response collection, invocation, continuation, and interruption with no ambient state.
