# Tool-execution journal

A tool can change external state and return successfully before a later model request fails or the application exits. The execution journal keeps invocation evidence separate from conversation history so an application can inspect that unfinished exchange before requesting another execution. It never retries or replays stored calls.

SQLite is the supported backend. Use `ToolExecutionJournal` for review/cleanup, `IConversationTurn` for service-backed turns, and `JournaledTurnScope` with `ModelRequestCapture` for raw workflows. Evidence is typed and detached; applications supply their own review UI.

## What the evidence means

Every explicit invocation gets a fresh attempt ID. Provider call IDs are retained for correlation, including duplicates; they are not idempotency keys. A checkpoint must commit before entry, and an observed outcome must commit before another tool or model continuation can run. Required capture or persistence failures stop the exchange and surface as `ToolExecutionJournalException`, separately from ordinary tool errors.

| Observation | Meaning |
| --- | --- |
| `NotInvoked` | Entry was prevented; `NotInvokedReason` identifies a missing tool, pre-dispatch cancellation, or local preflight failure. |
| `OutcomeUnknown` | A checkpoint exists without a recorded outcome. Dispatch or external effects cannot be determined. |
| `Returned` | The function returned. `ResultCaptured` records whether a value was captured (including explicit null); check `CaptureError` before interpreting a null result when payload decoding failed. This does not certify that the requested action succeeded. |
| `Threw` | The function threw; the flattened diagnostic is available. External effects may still have occurred. |
| `Cancelled` | Cancellation was observed after entry. External effects may still have occurred. |

An unknown outcome carries this advisory:

> A tool may already have run; check its outcome before requesting another execution.

An observed tool outcome can coexist with an interrupted turn. Exactly-once effects require tool-side idempotency or transactions; the journal cannot deduplicate or roll back effects.

## Configure automatic journaling

Install `Simulacrum.AI.Storage.Sqlite`. Automatic journaling is disabled by default; `AddToolExecutionJournaling(...)` enables **non-streaming** completion and initial creation. It can precede or follow SQLite registration.

The examples below are methods placed in your application class, with these imports:

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite;
```

```csharp
static ServiceProvider ConfigureJournal(string databasePath)
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSqliteConversations(databasePath);
    services.AddToolExecutionJournaling(options =>
    {
        options.CleanupTimeout = TimeSpan.FromSeconds(5);
        // Leave OwnerId null to use one process-instance ID, or supply your instance ID.
    });
    return services.BuildServiceProvider();
}
```

Dispose the returned provider on shutdown. The store and `.Journal` facade are shared across scopes; first use initializes the database.

| Option | Default and behavior |
| --- | --- |
| `Enabled` | `false` without explicit opt-in; the registration sets it to `true` before applying your callback. Set it back to `false` to configure grouped manual service turns without enabling automatic completion. |
| `CleanupTimeout` | Five seconds; must be positive and within the finite timer range. Observation persistence and interruption cleanup after entry use an independent bounded token even when the request token is cancelled. |
| `OwnerId` | Null resolves to one process-instance ID. An explicit ID must not be whitespace. It identifies the execution instance, not authentication, a lease, or an idempotency key. |

Configuration is copied and validated per scope. Cleanup timeout bounds persistence, not tool execution; a tool ignoring cancellation is awaited until it finishes.

The registration options configure conversation-service turns. Raw scopes use the cached
`store.Journal` defaults unless you pass `journalOptions` to `JournaledTurnScope.BeginAsync`;
they do not inherit the `AddToolExecutionJournaling` callback. Explicit raw and manual scopes
journal regardless of the automatic `Enabled` switch.

Service-backed journaling requires SQLite's atomic history/journal capability on the same backend as the facade. Registrations preserve custom stores/facades; incompatible configurations fail before model/tool work. Custom stores remain supported with automatic journaling disabled.

## Automatic conversations

```csharp
static async Task<Guid> RunAutomaticAsync(
    ServiceProvider app, IChatClient client, ChatOptions options, CancellationToken cancellationToken)
{
    using IServiceScope lifetime = app.CreateScope();
    IConversationService conversations = lifetime.ServiceProvider.GetRequiredService<IConversationService>();
    Guid id = await conversations.CreateConversationAsync(
        client, new ChatMessage(ChatRole.User, "Use the available tools."), options,
        path: "/work", cancellationToken: cancellationToken);
    await conversations.CompleteAsync(
        id, client, new ChatMessage(ChatRole.User, "Summarize the result."), options, cancellationToken);
    return id;
}
```

Successful exchanges commit history and journal completion atomically. Unsuccessful turns append no messages; failed creation retains its allocated ID in evidence without creating a conversation or folders.

Automatic execution requires a final response after resolving calls. Outstanding calls or roundtrip exhaustion raise `JournaledTurnIncompleteException` and retain evidence. Without journaling, reaching the limit returns the collected responses, potentially with unresolved calls.

Usage recording happens after the atomic commit. `JournaledConversationPostCommitException` carries the confirmed turn/conversation IDs, responses, and underlying ancillary error if usage recording fails or a lost commit acknowledgement is reconciled to confirmed completion; history and journal remain complete. `JournaledConversationCommitException.CommitMayHaveSucceeded` identifies uncertain durability when read-only reconciliation cannot confirm the commit. Inspect the journal and history before taking another application action. Neither exception initiates another execution.

Existing `CompleteStreamingAsync` keeps its separate request boundary and manual tool handling, even when `Enabled` is true. Use a grouped manual turn for journaled streaming with tools.

## Grouped manual streaming

`BeginTurnAsync` explicitly opts into journaling even with automatic mode disabled. A null conversation ID allocates a new ID and defers creation until commit; a request `Path` applies only to new conversations. An existing-conversation request must use the default `/` path and does not move the conversation. All requests use the client supplied at begin.

```csharp
static async Task<ConversationTurnCommitResult> RunManualAsync(
    IConversationService conversations, Guid? conversationId, IChatClient client,
    ChatOptions options, CancellationToken cancellationToken)
{
    await using IConversationTurn turn = await conversations.BeginTurnAsync(
        new ConversationTurnRequest(conversationId, new ChatMessage(ChatRole.User, "Use the available tools."), options),
        client, cancellationToken);
    while (true)
    {
        await foreach (ChatResponseUpdate update in turn.GenerateStreamingResponseAsync(
            cancellationToken: cancellationToken))
        {
            Console.Write(update.Text);
        }
        if (turn.PendingToolCalls.Count == 0) break;
        foreach (ToolCallReference call in turn.PendingToolCalls)
            await turn.InvokeToolAsync(call, cancellationToken: cancellationToken);
    }
    return await turn.CommitAsync(cancellationToken);
}
```

Generation never invokes tools. Successful stream exhaustion, disposal, and assembly make calls eligible. Failed/cancelled/abandoned streams release no calls for execution. Failed continuation retains earlier tool outcomes without committing grouped history.

`GenerateResponseAsync` also works within the turn. Invocation uses the originating request's snapshotted tools unless overridden, runs serially, and buffers results for continuation. Reinvoking a current-response reference creates a new attempt; older-response or other-turn references are rejected.

Commit requires a final response, no outstanding calls, and no open stream. A rejected incomplete commit leaves an active turn available for resolving its outstanding calls. Use `AbortAsync` to explicitly interrupt; disposal of an uncommitted turn records abandonment. Interrupted turns cannot resume. A successful repeated commit returns the cached result. `ConversationTurnCommitResult.Diagnostics` reports ancillary failures after confirmed completion. Keep `turn.TurnId` if the application needs to inspect a failed exchange later. Manual workflows own their request limit and cancellation policy.

## Raw and in-memory scopes

Without DI, use `await SqliteConversationStoreFactory.CreateAsync(databasePath)` and pass `store.Journal` to the workflow. Keep the store alive until scope operations finish.

Raw scopes write evidence without ordinary history. The default mode is `Raw`; `ExecutionPersistenceMode.InMemory` identifies an application-owned transcript while evidence still uses SQLite. Optional `history` supplies baseline messages excluded from current-turn review snapshots. Use the service for `ConversationStore` mode, and a fresh turn ID for each exchange.

Scope generation methods handle capture automatically:

```csharp
static async Task<Guid> RunRawAsync(
    ToolExecutionJournal journal, IChatClient client, ChatOptions options, CancellationToken cancellationToken)
{
    await using JournaledTurnScope turn = await JournaledTurnScope.BeginAsync(
        journal, [new ChatMessage(ChatRole.User, "Use the available tools.")],
        cancellationToken: cancellationToken);
    while (true)
    {
        await turn.GenerateResponseAsync(client, options, cancellationToken);
        if (turn.PendingToolCalls.Count == 0) break;
        foreach (ToolCallReference call in turn.PendingToolCalls)
            await turn.InvokeToolAsync(call, cancellationToken: cancellationToken);
    }
    await turn.CompleteAsync(cancellationToken);
    return turn.TurnId;
}
```

When calling the client directly, use `BeginModelRequest` and its `RequestMessages`. Accept non-streaming responses with `AcceptResponse` and record failures with `AbortAsync`. For streams, collect every update and call `CompleteStream()` only after full enumeration **and disposal**. It is the caller's success assertion; never call it after `break`, cancellation, or failure.

```csharp
static async Task<ChatResponse> CaptureRawStreamAsync(
    JournaledTurnScope turn, IChatClient client, ChatOptions options, CancellationToken cancellationToken)
{
    await using ModelRequestCapture capture = turn.BeginModelRequest(options);
    try
    {
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
            capture.RequestMessages, options, cancellationToken))
        {
            capture.AddUpdate(update);
            Console.Write(update.Text);
        }
        // Reached only after successful exhaustion AND enumerator disposal; never after break.
        cancellationToken.ThrowIfCancellationRequested();
        return capture.CompleteStream();
    }
    catch (Exception error)
    {
        await capture.AbortAsync(error, error is OperationCanceledException
            ? TurnInterruptionReason.RequestCancellation : TurnInterruptionReason.StreamFailure);
        throw;
    }
}
```

After this method succeeds, explicitly invoke `turn.PendingToolCalls`, then capture the continuation on the same scope. Complete with `turn.CompleteAsync()` only after a final response. Disposing an unfinished capture or scope interrupts it without replaying anything. Serialize scope operations and dispose after an owned operation unwinds; disposal does not cancel a live tool.

## Review and acknowledgement

`ExecutionReviewRecord` exposes owner/identity, mode/status, times, ordered snapshots and attempts, interruption/cleanup diagnostics, capture errors, and acknowledgement freshness. Scalar evidence stays reviewable when an encoded payload cannot be decoded. `PartialUpdates` with `StreamCompleted == false` are incomplete output, not a complete answer or an eligible saved call stream.

Default listing includes unreviewed interrupted and active unfinished evidence. Completed records can be fetched by `GetReviewAsync` or selected with `Status: ExecutionTurnStatus.Completed`; use `IncludeReviewed: true` to include currently acknowledged revisions. Conversation and owner filters are optional, so failed creations and evidence whose conversation was deleted remain discoverable.

```csharp
static async Task ShowReviewsAsync(ToolExecutionJournal journal, CancellationToken cancellationToken)
{
    ExecutionReviewQuery query = new(PageSize: 50);
    do
    {
        ExecutionReviewPage page = await journal.QueryReviewsAsync(query, cancellationToken);
        foreach (ExecutionReviewRecord review in page.Records)
        {
            Console.WriteLine($"{review.TurnId}: {review.Status}, owner {review.OwnerId}");
            foreach (ToolExecutionReview attempt in review.Attempts)
            {
                Console.WriteLine($"{attempt.ToolName}: {attempt.Observation}");
                if (attempt.Advisory is not null) Console.WriteLine(attempt.Advisory);
                if (attempt.ResultCaptured && attempt.CaptureError is null)
                    Console.WriteLine(attempt.Result ?? "(observed null)");
                if (attempt.Error is not null) Console.WriteLine(attempt.Error.Message);
                if (attempt.CaptureError is not null) Console.WriteLine(attempt.CaptureError.Message);
            }
            foreach (ExecutionSnapshot snapshot in review.Snapshots)
                if (snapshot.PartialUpdates.Count > 0 && !snapshot.StreamCompleted)
                    Console.WriteLine("Incomplete streamed output; this is not a complete model answer.");
        }
        query = query with { ContinuationCursor = page.NextCursor };
    } while (query.ContinuationCursor is not null);
}
```

Pages sort ascending by `(UpdatedAt, TurnId)` and allow 1–500 records (default 50). Cursor filters must remain unchanged; page size can change. Paging does not freeze concurrent activity. Refresh detail records before acknowledgement or purge.

Old `Active` records may belong to live owners. Reading or reopening never changes ownership/status or treats age as cancellation.

The application invokes acknowledgement only after its explicit review action:

```csharp
static async Task<ExecutionReviewRecord> AcknowledgeAsync(
    ToolExecutionJournal journal, Guid turnId, string reviewerId, CancellationToken cancellationToken)
{
    ExecutionReviewRecord review = await journal.GetReviewAsync(turnId, cancellationToken)
        ?? throw new KeyNotFoundException("Execution evidence was not found.");
    await journal.AcknowledgeReviewAsync(review, reviewerId, "Inspected recorded evidence.", cancellationToken);
    return (await journal.GetReviewAsync(turnId, cancellationToken))!;
}
```

Acknowledgement records reviewer/time/note for that execution revision and increments only the review revision. New execution evidence makes `IsAcknowledgementCurrent` false. Stale acknowledgement/purge records or competing reviewers receive `JournalConcurrencyConflictException`. Records must come from the same backing store instance, even when two stores open the same database file.

Acknowledgement does not certify effects, remove evidence, or grant execution permission.

## Explicit retention and purge

No automatic expiry or retention cleanup runs. Completed journals also remain until an explicit purge. Single/bulk conversation deletion and recursive folder deletion preserve evidence and usage. Tool payloads may contain sensitive application data; applications own their storage and access policy.

Single-turn purge is transactional and checks both execution and review revisions:

```csharp
static async Task PurgeTurnAsync(
    ToolExecutionJournal journal, Guid turnId, CancellationToken cancellationToken)
{
    ExecutionReviewRecord review = await journal.GetReviewAsync(turnId, cancellationToken)
        ?? throw new KeyNotFoundException("Execution evidence was not found.");
    await journal.PurgeAsync(review, cancellationToken: cancellationToken);
}
```

An active turn requires `PurgeAsync(review, allowActiveTurn: true, ...)`. It may belong to a live owner. Purge does not cancel that execution or roll back effects; later writes to removed evidence fail closed. Quiesce execution before intentionally removing active evidence.

Explicit orphan maintenance uses the authoritative history and journal tables in one transaction:

```csharp
static Task<JournalPurgeResult> PurgeOrphansAsync(
    ToolExecutionJournal journal, CancellationToken cancellationToken)
    => journal.PurgeOrphanedAsync(cancellationToken: cancellationToken);
```

`JournalPurgeResult` reports `PurgedTurns`, `PurgedToolExecutions`, and `SkippedActiveTurns`. With no cutoff, it removes all completed/interrupted conversation-backed orphans, including failed initial creation and unreviewed evidence. Raw/in-memory/unassociated journals and journals for surviving conversations are retained. Active orphans are skipped regardless of age; a live first turn has no conversation row until atomic creation.

After quiescing execution, explicitly pass `allowActiveTurns: true` to include crash-left active orphans. An optional `createdBefore` cutoff selects creation strictly before that instant; age never changes ownership. Selection is reevaluated under the transaction, and cancellation rolls back parent/attempt deletion together. No acknowledgement is required. Purge leaves surviving history, FTS, and usage unchanged; SQLite compaction, secure erasure, and database-file reset are separate operations.

## Durability limits

The journal stores boundary snapshots, not every token. Process exit can lose output since the last durable boundary; a checkpoint without an outcome remains unknown even if the tool returned before exit. Restart only reads evidence and never retries calls or takes ownership.

Snapshots capture complete current-turn payloads without truncating transcript, arguments,
or results. Flattened diagnostic fields are capped at 4,096 characters with a truncation
marker. Live SDK `RawRepresentation` objects and exception graphs are excluded; already
materialized string or JSON replay data can be retained under
`AdditionalProperties["journal.raw_representation"]` as detached evidence.

Offline guide/API coverage lives in [JournalGuideExamples.cs](https://github.com/worndown/simulacrum/blob/master/tests/Storage.Sqlite.Tests/JournalGuideExamples.cs) and the [fresh package consumer](https://github.com/worndown/simulacrum/blob/master/tests/JournalPackageConsumer/JournalPackageConsumer.csproj). The SQLite test suite includes failure/restart checks and runs in pull-request verification. Run [Test-JournalPackageConsumer.ps1](https://github.com/worndown/simulacrum/blob/master/scripts/Test-JournalPackageConsumer.ps1) for package checks; both publish workflows and the manual **Verify journal packages** workflow also run it. See [conversations](conversations.md) and [SQLite storage](storage-sqlite.md) for general usage and migrations.
