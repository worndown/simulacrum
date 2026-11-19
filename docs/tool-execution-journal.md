# Tool-execution journal

A tool can change external state and return successfully before a later model request fails or the application exits. The execution journal keeps invocation evidence separate from conversation history so an application can inspect that unfinished exchange before requesting another execution. It never retries or replays stored calls.

SQLite is the supported journal backend. The public surface is `ToolExecutionJournal`, `JournaledTurnScope`, `ModelRequestCapture`, and the conversation service's `IConversationTurn`. Review returns typed, detached evidence; the package supplies no review UI or background recovery worker.

## What the evidence means

Every explicit invocation gets a fresh attempt ID. Provider call IDs are retained for correlation, including duplicates; they are not idempotency keys. A checkpoint must commit before entry, and an observed outcome must commit before another tool or model continuation can run. Required capture or persistence failures stop the exchange and surface as `ToolExecutionJournalException`, separately from ordinary tool errors.

| Observation | Meaning |
| --- | --- |
| `NotInvoked` | Entry was prevented; `NotInvokedReason` identifies a missing tool, pre-dispatch cancellation, or local preflight failure. |
| `OutcomeUnknown` | A checkpoint exists without a recorded outcome. Dispatch or external effects cannot be determined. |
| `Returned` | The function returned. `ResultCaptured` records whether a value was captured (including explicit null); check `CaptureError` before interpreting a null result when payload decoding failed. This does not certify that the requested action succeeded. |
| `Threw` | The function threw; the flattened diagnostic is available. External effects may still have occurred. |
| `Cancelled` | Cancellation was observed after entry. External effects may still have occurred. |

The exact unknown-outcome advisory is:

> A tool may already have run; check its outcome before requesting another execution.

An observed outcome can coexist with an interrupted response or logical turn. Its advisory explains that distinction. Exactly-once effects require tool-side idempotency or transactions; the journal does not supply deduplication, effects rollback, or permission to execute again.

## Configure automatic journaling

Install `Simulacrum.AI.Storage.Sqlite` alongside `Simulacrum.AI`. `AddConversations()` and `AddSqliteConversations(...)` leave automatic journaling disabled. Add `AddToolExecutionJournaling(...)` to enable existing automatic **non-streaming** completion and initial creation methods. You can register it before or after the SQLite registration.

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

Dispose the returned provider when your application shuts down, for example with `await using`. The store and its cached `.Journal` facade are shared across scopes. Registration and service construction do not migrate the database; normal first use initializes it.

| Option | Default and behavior |
| --- | --- |
| `Enabled` | `false` without explicit opt-in; the registration sets it to `true` before applying your callback. Set it back to `false` to configure grouped manual service turns without enabling automatic completion. |
| `CleanupTimeout` | Five seconds; must be positive and within the finite timer range. Observation persistence and interruption cleanup after entry use an independent bounded token even when the request token is cancelled. |
| `OwnerId` | Null resolves to one process-instance ID. An explicit ID must not be whitespace. It identifies the execution instance, not authentication, a lease, or an idempotency key. |

Configuration is copied and validated for a scope. Changing a configuration object does not change owner or cleanup semantics inside an existing turn. A tool that ignores request cancellation is awaited until it actually finishes; the cleanup timeout is not a tool-execution timeout.

The registration options configure conversation-service turns. Raw scopes use the cached
`store.Journal` defaults unless you pass `journalOptions` to `JournaledTurnScope.BeginAsync`;
they do not inherit the `AddToolExecutionJournaling` callback. Explicit raw and manual scopes
journal regardless of the automatic `Enabled` switch.

Store-backed journaled execution requires SQLite's atomic history/journal completion on the same backend as the configured facade. An existing custom store or separately registered facade is preserved, and an incompatible or mixed-backend configuration is rejected before model/tool work. Custom `IConversationStore` implementations remain supported with automatic journaling disabled. V1 does not expose third-party journal backend interfaces.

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

An enabled exchange checkpoints each tool and atomically appends/creates ordinary history with journal completion. An unsuccessful logical turn contributes no ordinary messages, including its user message and intermediate calls/results. A failed initial creation retains its allocated conversation ID in the journal without creating a conversation or folders.

Automatic execution must receive a final model response after resolving calls. An outstanding call or exhausted tool-roundtrip limit raises `JournaledTurnIncompleteException` and retains interrupted evidence. Disabled mode retains the existing roundtrip behavior.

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

Generation does not invoke tools. Full successful stream exhaustion, provider disposal, and assembly make its collected calls eligible. A failed, cancelled, or early-disposed stream retains incomplete output and releases no calls for execution. A failed continuation preserves earlier tool outcomes while excluding the entire grouped turn from ordinary history.

`GenerateResponseAsync` can replace a streamed request within the same turn. `InvokeToolAsync` uses the originating request's snapshotted tool registrations unless you supply an explicit override. Invocations are serial, and results are buffered once for continuation. Deliberately submitting a reference from the current completed response again, before continuing the model, creates another attempt. References from older responses or other turns are rejected.

Commit requires a final response, no outstanding calls, and no open stream. A rejected incomplete commit leaves an active turn available for resolving its outstanding calls. Use `AbortAsync` to explicitly interrupt; disposal of an uncommitted turn records abandonment. Interrupted turns cannot resume. A successful repeated commit returns the cached result. `ConversationTurnCommitResult.Diagnostics` reports ancillary failures after confirmed completion. Keep `turn.TurnId` if the application needs to inspect a failed exchange later. Manual workflows own their request limit and cancellation policy.

## Raw and in-memory scopes

Without DI, obtain a ready store with `await SqliteConversationStoreFactory.CreateAsync(databasePath)` and pass `store.Journal` to the raw workflow. Keep the store alive until scope operations finish, then dispose it. Its factory signature is unchanged.

Raw scopes do not require a conversation-history commit and write no ordinary history. The default mode is `Raw`; `ExecutionPersistenceMode.InMemory` identifies an application-owned transcript while evidence still uses the SQLite journal backend. Supply completed baseline messages via `history` when needed; review snapshots contain the current turn, excluding that baseline. A raw scope cannot use `ConversationStore` mode; use the service for atomic persisted history. A supplied `turnId` must identify a fresh exchange, not an interrupted turn to resume.

`GenerateResponseAsync(client, options)` and `GenerateStreamingResponseAsync(client, options)` wrap model capture for you. For direct client calls, the application owns capture and must supply the scope's `RequestMessages`, accept each complete response, and record failures:

```csharp
static async Task<Guid> RunRawAsync(
    ToolExecutionJournal journal, IChatClient client, ChatOptions options, CancellationToken cancellationToken)
{
    await using JournaledTurnScope turn = await JournaledTurnScope.BeginAsync(
        journal, [new ChatMessage(ChatRole.User, "Use the available tools.")],
        cancellationToken: cancellationToken);
    while (true)
    {
        await using (ModelRequestCapture capture = turn.BeginModelRequest(options))
        {
            try
            {
                ChatResponse response = await client.GetResponseAsync(capture.RequestMessages, options, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                capture.AcceptResponse(response);
            }
            catch (Exception error)
            {
                await capture.AbortAsync(error, error is OperationCanceledException
                    ? TurnInterruptionReason.RequestCancellation : TurnInterruptionReason.ModelFailure);
                throw;
            }
        }
        if (turn.PendingToolCalls.Count == 0) break;
        foreach (ToolCallReference call in turn.PendingToolCalls)
            await turn.InvokeToolAsync(call, cancellationToken: cancellationToken);
    }
    await turn.CompleteAsync(cancellationToken);
    return turn.TurnId;
}
```

For direct raw streams, collect every update and assert success only after full enumeration **and enumerator disposal**. `CompleteStream()` is the caller's success assertion; it cannot determine whether your application skipped output or swallowed a provider error. Never call it after `break`, early disposal, cancellation, or failure.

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

Pages sort ascending by `(UpdatedAt, TurnId)` and allow 1–500 records (default 50). A cursor must use the same conversation, owner, status, and reviewed filters; page size can change. Inputs are parameterized. Paging does not reserve evidence or freeze concurrent activity. Refresh a detail record before acknowledging or purging it.

An old `Active` record can belong to another live owner. Querying, reopening, or starting the application never changes its owner/status or interprets age as cancellation. Reads, queries, acknowledgement, and purge invoke no tools and append no model history.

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

Acknowledgement records reviewer/time/note for exactly that execution revision. It increments a separate review revision, leaving execution version, status, execution timestamps, and evidence unchanged. Execution can advance independently; new evidence makes `IsAcknowledgementCurrent` false. Concurrent reviewers or stale acknowledgement/purge records receive `JournalConcurrencyConflictException`. Use records issued by the same backing store instance; a different backend's record is rejected before writes, even if it opens the same database file.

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

The journal stores ordered, versioned boundary snapshots, not every token or a full event stream. A process exit can lose output since the last durable boundary. A checkpoint with no outcome remains unknown even if a tool had returned before the process exited. Restart discovery only reads evidence; there is no automatic retry, recovery replay, rollback, deduplication, or ownership takeover.

Snapshots capture complete current-turn payloads without truncating transcript, arguments,
or results. Flattened diagnostic fields are capped at 4,096 characters with a truncation
marker. Live SDK `RawRepresentation` objects and exception graphs are excluded; already
materialized string or JSON replay data can be retained under
`AdditionalProperties["journal.raw_representation"]` as detached evidence.

The examples compile and run offline in [JournalGuideExamples.cs](../tests/Storage.Sqlite.Tests/JournalGuideExamples.cs) and against freshly packed NuGet files in [JournalPackageConsumer](../tests/JournalPackageConsumer/JournalPackageConsumer.csproj). Run [Test-ToolExecutionJournal.ps1](../scripts/Test-ToolExecutionJournal.ps1) for the full failure/restart/package gate; its test execution needs no provider credentials, models, or network tools (NuGet restore may fetch dependencies). See [conversations](conversations.md) for broader API usage and [SQLite storage](storage-sqlite.md) for schema, supported additive upgrades, and historical migration guidance.
