# Conversations

`Conversation` retains in-memory history on top of `IChatClient`. `IConversationService` adds persistence through `IConversationStore`, plus usage tracking and optional automatic titling. Supply a configured client for each service turn; see [provider setup](packages.md#supported-providers).

## In-memory conversations

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

Conversation conversation = new(client); // client created as in the README quick start
await conversation.CompleteAsync(new(ChatRole.User, "Plan a three-day trip to Kyoto."));
IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(
    new(ChatRole.User, "Make day two rainy-day friendly."));
Console.WriteLine(responses.Last().Text);
```

Serialize calls on one instance. `CompleteAsync` invokes supplied `AIFunction` tools by default, up to `MaxToolRoundtrips` (default 10). Set `AutoInvokeTools = false` for manual invocation. Streaming always leaves invocation to the caller. Failed or abandoned requests roll back their in-memory messages; already executed tool effects cannot be rolled back.

## Registering services

Install `Simulacrum.AI.Storage.Sqlite` for the following setup:

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddSqliteConversations("chats.db");
await using ServiceProvider app = services.BuildServiceProvider();
```

For a custom backend, register an `IConversationStore` instance and call `services.AddConversations()`. That registers a scoped service and default context builder, while preserving existing `TimeProvider` and context-builder registrations. Supply logging separately and pass the client to each turn. An `ISummarizer` registration is optional. Create one explicitly with `client.CreateSummarizer(new ChatOptions { MaxOutputTokens = 1024 })` from `Simulacrum.AI.Core.Extensions` when enabling titles. This example chooses a title budget; choose an appropriate value for your application. Messages requires a caller-selected budget on both completion options and title options. The client does not supply implicit reasoning, format, or output settings. ID-only clients may return null from `GetService(typeof(ModelInfo))`; persisted usage falls back to request identity and unknown publisher metadata. See [consumer migration](packages.md#migrating-model-consumers).

`IConversationStore` requires directory and single-file Markdown export/import methods as well as `CompactAsync`; custom backends must implement them. SQLite provides readable backups with authoritative encoded metadata and atomic restore, preserving IDs, messages, attachments, original paths, and empty folders. See [backup and restore](storage-sqlite.md#markdown-backup-and-restore) for examples, overwrite behavior, and the usage/journal backup boundaries.

Automatic journaling is disabled by default. With SQLite, add `services.AddToolExecutionJournaling()` before or after storage registration to enable it for non-streaming completion. See [journal configuration](tool-execution-journal.md#configure-automatic-journaling) for options and backend requirements.

## Creating and continuing conversations

Using `app` from the registration example:

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI;
using Simulacrum.AI.Chat;

using IModelProvider aiProvider = ModelProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IChatClient client = aiProvider.GetChatClient("gpt-5.4-mini");
using IServiceScope scope = app.CreateScope();
IConversationService conversations = scope.ServiceProvider.GetRequiredService<IConversationService>();

Guid id = await conversations.CreateConversationAsync(
    client, new ChatMessage(ChatRole.User, "Plan a three-day trip to Kyoto."), path: "/trips/kyoto");
Guid emptyId = await conversations.CreateConversationAsync(null, null, path: "/trips/ideas");

IReadOnlyList<ChatResponse> responses = await conversations.CompleteAsync(
    id, client, new ChatMessage(ChatRole.User, "Make day two rainy-day friendly."));
```

Streaming persists the turn only after successful full enumeration and disposal. Failed, cancelled, or abandoned streams save no partial messages:

```csharp
await foreach (ChatResponseUpdate update in conversations.CompleteStreamingAsync(
    id, client, new ChatMessage(ChatRole.User, "Now summarize the plan.")))
{
    Console.Write(update.Text);
}
```

Each `CompleteStreamingAsync` call is one request, including when automatic journaling is enabled. Use [grouped turns](#grouped-journaled-manual-turns) for a journaled stream/tool/continuation exchange.

## Handling streaming tools

`StreamingFunctionCallAccumulator` collects typed function calls in arrival order. Use one per request and inspect `InformationalOnly` and `Exception` before invoking anything. Execute calls only after the full stream succeeds; discard collected calls on failure or cancellation.

For raw `IChatClient` usage, also retain the assistant response before appending correlated tool results:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

static async Task<ChatResponse> StreamWithToolsAsync(
    IChatClient client, List<ChatMessage> messages, ChatOptions options,
    CancellationToken cancellationToken)
{
    var calls = new StreamingFunctionCallAccumulator();
    var updates = new List<ChatResponseUpdate>();
    await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
        messages, options, cancellationToken))
    {
        updates.Add(update);
        calls.Add(update);
        Console.Write(update.Text);
    }

    ChatResponse response = updates.ToChatResponseWithRawRepresentation();
    messages.AddRange(response.Messages);
    var results = new List<AIContent>();
    foreach (FunctionCallContent call in calls.Calls)
    {
        if (call.InformationalOnly || call.Exception is not null) continue;
        AIFunction function = options.Tools?.OfType<AIFunction>().SingleOrDefault(f => f.Name == call.Name)
            ?? throw new InvalidOperationException($"Tool not found: {call.Name}");
        object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments), cancellationToken);
        results.Add(new FunctionResultContent(call.CallId, result));
    }
    if (results.Count == 0) return response;
    messages.Add(new ChatMessage(ChatRole.Tool, results));
    ChatResponse continuation = await client.GetResponseAsync(messages, options, cancellationToken);
    messages.AddRange(continuation.Messages);
    return continuation;
}
```

This performs one tool round; callers own further continuation, tool-mode changes, and request limits. Arguments are already parsed. The accumulator preserves original call objects, metadata, duplicates, and order; it does not aggregate the transcript or provide thread safety.

`Conversation` and `IConversationService` retain the assistant transcript after successful streaming. Pass a correlated tool-result message to `CompleteAsync` to continue; each service request has a separate persistence boundary.

## Grouped journaled manual turns

`IConversationService.BeginTurnAsync` groups model requests, explicit tool invocations, and continuation into one journaled exchange. It requires the bundled SQLite backend and works with automatic journaling disabled:

```csharp
await using IConversationTurn turn = await conversations.BeginTurnAsync(
    new ConversationTurnRequest(id, new ChatMessage(ChatRole.User, "Use the available tools."), options),
    client, cancellationToken);

while (true)
{
    await foreach (ChatResponseUpdate update in turn.GenerateStreamingResponseAsync(
        cancellationToken: cancellationToken))
        Console.Write(update.Text);

    if (turn.PendingToolCalls.Count == 0) break;
    foreach (var call in turn.PendingToolCalls)
        await turn.InvokeToolAsync(call, cancellationToken: cancellationToken);
}
ConversationTurnCommitResult committed = await turn.CommitAsync(cancellationToken);
```

Generation never invokes tools. Full successful stream completion makes calls eligible; invocation buffers durable results for the next request. `GenerateResponseAsync` also works within the same turn. History and journal completion commit atomically only after a final response with no outstanding calls or open stream.

A null conversation ID defers creation until commit; `Path` applies only to new conversations. Existing IDs require the default `/` request path and preserve the stored location. Save `turn.TurnId` to inspect failed exchanges later. Abort, failed requests, or uncommitted disposal retain evidence without appending grouped messages. Interrupted turns cannot resume.

Serialize operations, including disposal; cancel and await an active operation before disposing. Callers own request limits. `committed.Diagnostics` reports ancillary failures after confirmed completion. See the [journal guide](tool-execution-journal.md) for raw scopes, review, cleanup, and automatic-commit exceptions.

## Paths, queries, and mutations

`Path` is the containing folder; `Name` is the title. Paths are absolute, case-sensitive, and canonical: `/` for root, or single forward slashes between nonempty segments. Relative paths, trailing/repeated separators, `.`/`..`, backslashes, and control characters throw `ArgumentException`. Spaces, Unicode, and wildcard characters are literal and are not trimmed or normalized.

Creation and conversation moves create missing ancestors. Loaded objects retain snapshot paths; reload after a move. Service continuation and background naming preserve the current stored path, including moves during generation.

```csharp
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

IConversationStore store = scope.ServiceProvider.GetRequiredService<IConversationStore>();
ConversationQuery query = new()
{
    Path = "/trips", IncludeDescendants = true,
    Filter = ConversationFilter.All, Limit = 20
};
IReadOnlyList<ConversationMetadata> recent = await store.GetConversationsAsync(query);
IReadOnlyList<ConversationMetadata> hits = await store.SearchAsync("kyoto", query);
IReadOnlyList<ConversationMetadata> advanced = await store.SearchRawAsync("kyoto OR itinerary", query);

MutationResult renamed = await store.TryRenameAsync(id, "Kyoto itinerary");
await store.TrySetFlagsAsync(id, isFavorite: true, isArchived: null);
await store.TryMoveAsync(id, "/travel/kyoto");
```

A null query path selects all folders. A specified path selects direct conversations unless `IncludeDescendants` is true; `/a` includes `/a/child` but excludes `/ab` and `/A`. Folder/flag filters apply before sorting and paging. Defaults are active conversations, descending `UpdatedAt`, offset 0, limit 50. Missing folders return empty results. SQLite `SearchAsync` uses a literal phrase; `SearchRawAsync` accepts FTS5 syntax.

The `Try*` mutation helpers retry once after concurrent edits and return `Ok`, `NotFound`, or `Conflict`; other errors propagate. For conditional edits, read current metadata and pass its token:

```csharp
ConversationMetadata metadata = (await store.GetConversationMetadataAsync(id))!;
await store.UpdatePathAsync(id, "/travel/kyoto", metadata.UpdatedAt);
```

Name, flag, path, and conditional deletion writes reject stale `UpdatedAt` tokens with `ConcurrencyConflictException`; missing conversations throw `KeyNotFoundException`. Successful writes strictly advance the token, even for same-path moves. Appends check the next message order index, allowing a move and append to coexist while conflicting appends are rejected.

## Folder operations

```csharp
await store.CreateFolderAsync("/travel/empty"); // idempotent; creates ancestors
IReadOnlyList<string> children = await store.GetFoldersAsync("/travel");
IReadOnlyList<string> descendants = await store.GetFoldersAsync("/travel", recursive: true);
await store.MoveFolderAsync("/travel", "/archive/travel"); // final destination; moves subtree
await store.DeleteFolderAsync("/archive/travel/empty"); // empty folders only by default
await store.DeleteFolderAsync("/archive/travel", recursive: true); // deletes its conversations too
```

Folders persist when emptied. Listing excludes the requested folder and sorts paths ordinally. Root always exists and cannot be moved or deleted. Same-path moves are no-ops. Moves reject existing destinations or destinations inside the source subtree. Missing mutation sources throw `KeyNotFoundException`; invalid moves and nonrecursive deletion of nonempty folders throw `InvalidOperationException`.

SQLite subtree operations are atomic across store instances. Conversation deletion removes messages/content/search rows but preserves usage and journal evidence. See [SQLite migrations](storage-sqlite.md#migrations) before opening an older database.

## Usage, titling, and context

Completed calls produce `UsageRecord` entries. `Provider` identifies the host and `Publisher` the developer, including background summarization; missing publisher metadata becomes `"unknown"`. `UsageQuery` combines optional provider, publisher, model, conversation, turn, and time filters:

```csharp
IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(new UsageQuery { ConversationId = id });
```

Register `ISummarizer` (`Simulacrum.AI.Services`) to enable background titling of unnamed conversations. `ConversationRenamed` is raised on a background thread.

`AddConversations()` strips prior-turn reasoning from outbound context while retaining typed reasoning in history. Pre-register an `IChatContextBuilder` (`Simulacrum.AI.Chat.Context`) to change this; standalone conversations use their `ContextBuilder` property. SQLite does not persist SDK runtime objects in `RawRepresentation`.

## Telemetry

Subscribe to the shared activity source and meter by name using `Simulacrum.AI.Telemetry.Name` (`Simulacrum.AI`). Name-based subscriptions also receive instruments and activities when registered before the library initializes.

- `Conversation.Turn` covers service turns, including the initial message and streamed turns. `Conversation.Turn.Commit` measures the commit phase of an explicit journaled turn. The `turn.outcome` tag is `completed`, `failed`, `cancelled`, `abandoned` (a stream disposed before exhaustion), or `post_commit_error`.
- `turns.completed` increments once per confirmed history write, including when usage recording subsequently fails. `model.calls` counts the model responses returned on those turns, measuring model round trips per turn.
- `Conversation.ToolCall` records `tool.outcome` for dispatch and rejection, including `returned`, `threw`, `cancelled`, `missing_tool`, `cancelled_before_dispatch`, and `preflight_failed`. A failed journal write adds `journal.outcome=failed` and identifies the write in `journal.stage`. If a checkpoint fails before dispatch, `tool.outcome` is `not_dispatched`.
- `tool.calls` increments at function dispatch and uses the registered name in `tool.name`. IDs are span tags only. Tool spans omit arguments, results, and exception text.
- `Summarizer.GenerateName` traces the separate background auto-naming operation. `FtsSyncDuration` and `StoreWriteDuration` are unused legacy instruments retained for package compatibility.

Hosts that need model latency, failure rates, or token usage across conversations and direct client calls can opt into OpenTelemetry middleware on `IChatClient` with content capture disabled. For SQLite latency, use EF Core diagnostics in the host. SQLite triggers maintain FTS during writes.

## Updating custom stores and older callers

The hierarchy API requires `Path` after `Name` in `ConversationMetadata`, `ConversationData`, and conversation rehydration. `CreateConversationAsync` accepts optional `path` before the cancellation token; prefer named arguments when upgrading positional calls. Custom stores must implement `UpdatePathAsync` and the four folder methods.

`BeginTurnAsync` has a default implementation that throws `NotSupportedException`, so existing custom services retain their behavior. Custom `IConversationStore` implementations alone do not supply the atomic capability required for journaled service turns.
