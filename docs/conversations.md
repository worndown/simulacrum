# Conversations

Simulacrum.AI exposes a conversation layer on top of `IChatClient`.

- `IConversationService` orchestrates each turn.
- `IConversationStore` persists conversations, messages, flags, and usage records.
- `ISummarizer` is optional and enables automatic conversation titling.

The caller supplies an `IChatClient` for each turn, so the same conversation flow works
with any configured provider. See [provider setup and model selection](packages.md#supported-providers).

## In-memory conversations

Use `Conversation` to retain history without a store or dependency injection:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

Conversation conversation = new(client); // IChatClient created as in the quick start
await conversation.CompleteAsync(new(ChatRole.User, "Plan a three-day trip to Kyoto."));
IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(
    new(ChatRole.User, "Make day two rainy-day friendly."));
Console.WriteLine(responses.Last().Text);
```

Calls on a single `Conversation` must be serialized. `CompleteAsync` invokes supplied
`AIFunction` tools automatically by default; set `AutoInvokeTools = false` for manual
invocation. Streaming always returns tool calls for manual handling.

For persistence, use `Simulacrum.AI.Storage.Sqlite`, or register your own `IConversationStore` and call `AddConversations()`.

## Registering Services

With the SQLite package:

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddSqliteConversations("chats.db");

await using ServiceProvider app = services.BuildServiceProvider();
```

With a custom store:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;

static ServiceProvider ConfigureConversations(IConversationStore store)
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton(store);
    services.AddConversations();
    return services.BuildServiceProvider();
}
```

`AddConversations()` registers `IConversationService` (scoped), `TimeProvider`, and the default outbound-context builder. Supply logging via `AddLogging()` (or your application's host), an `IConversationStore`, and the client used for each turn; the registration does not choose a client or register an `ISummarizer`.

Automatic execution journaling is disabled by default. With SQLite, add
`services.AddToolExecutionJournaling()` before or after `AddSqliteConversations(...)` to enable
automatic non-streaming turn capture. The registration accepts an options callback for `Enabled`,
`CleanupTimeout` (default five seconds), and `OwnerId` (default one process-instance ID).
It preserves explicit facade, `TimeProvider`, and outbound context builder registrations; an enabled mixed backend is rejected before
model/tool work. Custom stores remain supported with journaling disabled. See the
[execution-journal guide](tool-execution-journal.md) for complete compiling examples and review/cleanup APIs.

## Creating And Continuing Conversations

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI;
using Simulacrum.AI.Chat;

using IAIProvider aiProvider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IChatClient client = aiProvider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);

using IServiceScope scope = app.CreateScope();
IConversationService conversations = scope.ServiceProvider.GetRequiredService<IConversationService>();

Guid id = await conversations.CreateConversationAsync(
    client,
    await MessageBuilder.CreateUserMessageAsync("Plan a three-day trip to Kyoto."),
    path: "/trips/kyoto");

// An empty conversation needs neither a client nor an initial message.
Guid emptyId = await conversations.CreateConversationAsync(null, null, path: "/trips/ideas");

IReadOnlyList<ChatResponse> responses = await conversations.CompleteAsync(
    id,
    client,
    await MessageBuilder.CreateUserMessageAsync("Make day two rainy-day friendly."));
```

Streaming uses the same store-backed flow and persists once the stream completes successfully. Consume the full stream to save the turn; failed, cancelled, or abandoned streams do not save partial messages:

```csharp
await foreach (ChatResponseUpdate update in conversations.CompleteStreamingAsync(
    id,
    client,
    await MessageBuilder.CreateUserMessageAsync("Now summarize the plan.")))
{
    Console.Write(update.Text);
}
```

With automatic journaling enabled, non-streaming `CompleteAsync` and initial-message
`CreateConversationAsync` commit ordinary history and journal completion atomically. Interrupted
journaled exchanges retain separate evidence and append no messages. Ordinary tool errors can
still be returned to the model for handling. Roundtrip exhaustion raises
`JournaledTurnIncompleteException`; post-commit usage failure raises
`JournaledConversationPostCommitException` while history/journal remain completed.
Commit reconciliation can raise `JournaledConversationCommitException`; check its
`CommitMayHaveSucceeded` flag and read the retained evidence before retrying application work.
`CompleteStreamingAsync` retains the existing single-request behavior, including when automatic
journaling is enabled; use `BeginTurnAsync` for a grouped journaled stream/tool/continuation exchange.

## Handling Streaming Tools

Use `StreamingFunctionCallAccumulator` to collect typed function calls while displaying
streaming output. It accepts updates from `IChatClient.GetStreamingResponseAsync` and
`ConversationService.CompleteStreamingAsync` (including `IConversationService`).

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

var functions = new StreamingFunctionCallAccumulator();

await foreach (var update in client.GetStreamingResponseAsync(
    messages, options, cancellationToken))
{
    functions.Add(update);
    Console.Write(update.Text);
}

// Execute selected calls after successful stream completion.
foreach (var call in functions.Calls)
{
    if (call.InformationalOnly || call.Exception is not null)
        continue;

    var arguments = new AIFunctionArguments(call.Arguments);
    var function = options.Tools?.OfType<AIFunction>().SingleOrDefault(f => f.Name == call.Name)
        ?? throw new InvalidOperationException($"Tool not found: {call.Name}");
    var result = await function.InvokeAsync(arguments, cancellationToken);
    // Submit new FunctionResultContent(call.CallId, result) in a ChatRole.Tool message.
}
```

`FunctionCallContent.Arguments` already contains parsed parameters; reconstructing partial
JSON is outside this helper's contract. Inspect `InformationalOnly` and `Exception` before
execution, resolve the selected function, and correlate each result with its `CallId`.

Use one accumulator per request. Its `Calls` property is a cached read-only live view of
the original call objects in arrival order, preserving metadata and repeated entries without
merging or deduplication. The accumulator is not thread-safe.

Invoke tools only after successfully enumerating the full stream. If the stream fails or
is cancelled, discard the accumulator without executing its collected calls. Execution and
continuation remain under application control.

Raw `IChatClient` callers also retain the assistant transcript for continuation: collect the
updates separately, aggregate them with `updates.ToChatResponseWithRawRepresentation()`, and
append the response's messages before the correlated tool results. The accumulator retains
only function calls. The conversation layer retains the assistant transcript after successful
stream completion. With these legacy request-level APIs, pass tool-result messages to
`CompleteAsync` to continue; that starts a separate persistence boundary.

## Grouped Journaled Manual Turns

Use `BeginTurnAsync` when call collection, invocation and model continuation should belong
to one logical journaled exchange. This requires the bundled SQLite atomic capability and
works even when automatic journaling is disabled. The client passed to begin serves every
request; `Options` supplies the defaults, including live registered functions.

```csharp
await using IConversationTurn turn = await conversations.BeginTurnAsync(
    new ConversationTurnRequest(id, new ChatMessage(ChatRole.User, "Use the available tools."), options),
    client, cancellationToken);

// Save turn.TurnId / turn.ConversationId if the application needs to locate evidence later.
while (true)
{
    await foreach (ChatResponseUpdate update in turn.GenerateStreamingResponseAsync(
        cancellationToken: cancellationToken))
    {
        Console.Write(update.Text);
    }

    // Calls become eligible only after the full stream, provider disposal and assembly succeed.
    if (turn.PendingToolCalls.Count == 0) break;
    foreach (var call in turn.PendingToolCalls)
    {
        await turn.InvokeToolAsync(call, cancellationToken: cancellationToken);
    }
    // Continue on this turn: its assistant calls and durable tool results are already buffered.
}

ConversationTurnCommitResult committed = await turn.CommitAsync(cancellationToken);
// committed.Diagnostics reports ancillary failures after confirmed history/journal completion.
```

`GenerateResponseAsync` can replace either streamed request in the same exchange. Invocation
uses the originating response's snapshotted registration unless explicit options override it.
Tools run serially through the shared executor; generation itself never invokes them. Repeated
provider call IDs remain separate occurrences, and deliberately submitting a reference again
executes a new attempt.

History is created/appended only on successful final commit. Null `ConversationId` in the
request allocates an ID and defers creation; `Path` applies only to a new conversation.
An existing-conversation request must use the default `/` path; move it through the store APIs instead.
An outstanding call or active stream rejects commit without invoking anything. An unsuccessful
stream, journal failure, abort or abandonment retains review evidence and contributes no grouped
messages to ordinary history. A failed stream's calls cannot execute; a failed continuation can
leave earlier tools' observed outcomes in the journal. Uncommitted disposal abandons the turn;
successful repeated commit/disposal does not duplicate messages or usage. Start a new turn for
any later exchange after interruption. Do not pass this turn's buffered calls/results to
`CompleteAsync` for continuation.

Serialize turn operations, including disposal. Disposal does not cancel an in-flight tool;
cancel through the request token and wait for the operation to unwind before disposing.
Manual workflows own their model-request limit and cancellation policy.

Evidence is persisted at boundaries, not at every token. A process crash can lose output since
the last durable boundary. Applications can read retained evidence through
`SqliteConversationStore.Journal.GetReviewAsync(turnId)`; review never executes tools or resumes
an interrupted turn. See the [execution-journal guide](tool-execution-journal.md) for raw scopes,
typed review, acknowledgement, explicit purge, and lifecycle details.

## Conversation Paths

`Path` is the containing folder; `Name` remains the conversation title. New conversations
default to `/`. Creating a conversation or moving it creates missing destination folders
and ancestors automatically. Empty folders persist even after their last conversation moves
or is deleted.

Paths are absolute, canonical, and case-sensitive. Use `/` for root and single forward
slashes between nonempty segments, as in `/Projects/東京`. Relative paths, repeated or
trailing separators, `.` or `..` segments, backslashes, and control characters throw
`ArgumentException`. Creation validates paths before calling the model or persisting anything.
Spaces, case, Unicode, and characters such as `%`, `_`, and `*` are preserved literally;
paths are never trimmed or Unicode-normalized. `/a`, `/A`, and `/ab` are distinct folders.

Loaded `Conversation`, `ConversationData`, and `ConversationMetadata` objects are snapshots.
Their paths remain as loaded when another operation moves the conversation or its folder.
Reload to observe the new location. Continuing through `IConversationService`, including
streaming, appends by conversation ID and preserves the current stored path, even when a
move occurs during model generation. Background naming changes the title at the current
location without restoring a snapshot path.

## Listing, Search, And Mutation

Listing and search run directly against `IConversationStore` with `ConversationQuery`.

```csharp
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

IConversationStore store = scope.ServiceProvider.GetRequiredService<IConversationStore>();

IReadOnlyList<ConversationMetadata> recent = await store.GetConversationsAsync(
    new ConversationQuery { Path = "/trips/kyoto", Limit = 20, Filter = ConversationFilter.Active });

ConversationQuery allTrips = new()
{
    Path = "/trips",
    IncludeDescendants = true,
    Filter = ConversationFilter.All,
    SortBy = ConversationSortField.UpdatedAt,
    Direction = SortDirection.Descending,
    Offset = 0,
    Limit = 20,
};

IReadOnlyList<ConversationMetadata> hits = await store.SearchAsync(
    "kyoto",
    allTrips);

IReadOnlyList<ConversationMetadata> advancedHits = await store.SearchRawAsync(
    "kyoto OR itinerary",
    allTrips);
```

`ConversationQuery.Path = null` (the default) queries all folders. A specified path selects
only its direct conversations unless `IncludeDescendants = true`; `Path = "/"` alone
selects only root conversations. Descendants are bounded by a slash, so `/a` includes
`/a/child` but excludes `/ab` and `/A`. Folder filtering applies to listing and both search
methods before sorting and paging, and combines with the existing flag filters. Missing
folders produce empty results. `IncludeDescendants` is ignored when `Path` is null.

Common mutations retry once on concurrent edits and return `MutationResult.Ok`, `NotFound`, or `Conflict`. Other errors and cancellation still propagate:

```csharp
MutationResult result = await store.TryRenameAsync(id, "Kyoto itinerary");
await store.TrySetFlagsAsync(id, isFavorite: true, isArchived: null);
await store.TryMoveAsync(id, "/travel/kyoto");
```

For conditional edits, call the token-based methods directly and use the current `UpdatedAt` value from `GetConversationMetadataAsync()` or `GetConversationAsync()`:

```csharp
ConversationMetadata metadata = (await store.GetConversationMetadataAsync(id))!;
await store.UpdatePathAsync(id, "/travel/kyoto", metadata.UpdatedAt);
```

Name, flag, path, and conditional deletion writes reject stale tokens with
`ConcurrencyConflictException`; missing conversations throw `KeyNotFoundException`.
Successful writes strictly advance `UpdatedAt`, including same-path conversation moves.
Appends instead check the next message order index, so a folder move can serialize with
an append without losing messages. Competing appends using the same index conflict.

## Folder Operations

Folders use paths without IDs or version tokens. Moves take the specified final destination
path and move the entire subtree atomically, including empty folders and conversations:

```csharp
await store.CreateFolderAsync("/travel/empty"); // idempotent; creates ancestors
IReadOnlyList<string> children = await store.GetFoldersAsync("/travel");
IReadOnlyList<string> descendants = await store.GetFoldersAsync("/travel", recursive: true);

await store.MoveFolderAsync("/travel", "/archive/travel"); // move and rename
await store.MoveFolderAsync("/archive/travel", "/archive/trips"); // rename in place
await store.DeleteFolderAsync("/archive/trips/empty"); // only an empty folder

// Explicitly deletes this subtree AND all of its conversations and message content.
// Usage history survives deletion.
await store.DeleteFolderAsync("/archive/trips", recursive: true);
```

`GetFoldersAsync` excludes the requested folder and returns ascending ordinal paths; missing
listing paths return an empty list. Root always exists, and creating it is a no-op. Moving
or deleting root throws `ArgumentException`. A same-path move of an existing non-root folder
is a no-op. Moves reject an existing destination or a destination inside the source subtree
with `InvalidOperationException`. Nonrecursive deletion rejects conversations or child folders
with `InvalidOperationException`; missing mutation sources throw `KeyNotFoundException`.
Empty source ancestors remain after subtree moves.

SQLite serializes writes across store instances sharing one database. Cancellation before a
transaction commits rolls back its folder and conversation changes, including message content
and search-index updates. See the [SQLite guide](storage-sqlite.md#migrations) for supported
additive upgrades and the reset/export requirements for older pre-hierarchy databases.

## Public API Changes

The hierarchy API changes public signatures without compatibility overloads. Update consumers
and custom stores together:

- `IConversation` and `Conversation` expose a read-only `Path`.
- New domain construction is `Conversation(IChatClient chatClient, TimeProvider? timeProvider = null, string path = "/")`.
- Rehydration takes `path` immediately after `name`: `Conversation(id, name, path, createdAt, updatedAt, isFavorite, isArchived, messages, chatClient, timeProvider)`.
- `ConversationMetadata` and `ConversationData` take `Path` immediately after `Name`; update positional construction and deconstruction.
- `CreateConversationAsync(IChatClient? client, ChatMessage? initialMessage, ChatOptions? options = null, string path = "/", CancellationToken cancellationToken = default)` inserts the optional path immediately before cancellation.
- `ConversationQuery` adds nullable `Path` and `IncludeDescendants = false`.
- `IConversationStore` implementations must add `UpdatePathAsync`, `GetFoldersAsync`, `CreateFolderAsync`, `MoveFolderAsync`, and `DeleteFolderAsync`. `TryMoveAsync` is the read-and-retry extension helper.

The added store methods all accept a final optional cancellation token:

```csharp
Task UpdatePathAsync(Guid id, string path, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default);
Task<IReadOnlyList<string>> GetFoldersAsync(string path = "/", bool recursive = false, CancellationToken cancellationToken = default);
Task CreateFolderAsync(string path, CancellationToken cancellationToken = default);
Task MoveFolderAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default);
Task DeleteFolderAsync(string path, bool recursive = false, CancellationToken cancellationToken = default);
```

For example, a positional creation call that previously ended in `options, cancellationToken`
must now end in `options, "/", cancellationToken`, or use named arguments:

```csharp
CancellationToken cancellationToken = default; // use your request's cancellation token
Guid createdId = await conversations.CreateConversationAsync(
    client, new ChatMessage(ChatRole.User, "Start planning."),
    options: null, path: "/trips/planning", cancellationToken: cancellationToken);
```

The execution-journal APIs are optional additions: `IConversationService.BeginTurnAsync`
has a default implementation that throws `NotSupportedException`, so external service
implementations need no new method to preserve their existing behavior. The original
`ConversationService` constructor remains available with automatic journaling disabled.
The bundled SQLite store supplies the internal atomic capability needed by service-backed
journaled turns; implementing `IConversationStore` alone does not opt a custom store into it.

## Usage Tracking And Auto Titling

Every completed model call can be recorded as a `UsageRecord`. `Provider` identifies
the hosting service and `Publisher` identifies the model developer, including for
background summarization. `UsageQuery.Publisher` can be combined with `Provider` and
`ModelId` filters. Missing publisher metadata is recorded as `"unknown"`.

```csharp
using Simulacrum.AI.Chat.Querying;

IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(
    new UsageQuery { ConversationId = id });
```

When an `ISummarizer` (`Simulacrum.AI.Services`) is registered, the first turn of an unnamed conversation can trigger background titling. The service raises `ConversationRenamed` from a background thread when that title lands.

## Context Shaping

The default builder registered by `AddConversations()` strips previous-turn reasoning from the context sent back to the model. The persisted transcript retains its typed content; the outbound prompt avoids re-sending stale reasoning artifacts. SQLite does not persist provider runtime state in `RawRepresentation`.

To change that behavior, register your own `IChatContextBuilder` (`Simulacrum.AI.Chat.Context`) before calling `AddConversations()`. A standalone `Conversation` uses its `ContextBuilder` property when one is supplied.
