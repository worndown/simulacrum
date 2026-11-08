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

var services = new ServiceCollection();
services.AddLogging();
services.AddSingleton<IConversationStore>(/* your store */);
services.AddConversations();

await using ServiceProvider app = services.BuildServiceProvider();
```

`AddConversations()` registers `IConversationService` (scoped), `TimeProvider`, and the default outbound-context builder. Supply logging via `AddLogging()` (or your application's host), an `IConversationStore`, and the client used for each turn; the registration does not choose a client or register an `ISummarizer`.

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
    await MessageBuilder.CreateUserMessageAsync("Plan a three-day trip to Kyoto."));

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

## Listing, Search, And Mutation

Listing and search run directly against `IConversationStore` with `ConversationQuery`.

```csharp
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

IConversationStore store = scope.ServiceProvider.GetRequiredService<IConversationStore>();

IReadOnlyList<ConversationMetadata> recent = await store.GetConversationsAsync(
    new ConversationQuery { Limit = 20, Filter = ConversationFilter.Active });

IReadOnlyList<ConversationMetadata> hits = await store.SearchAsync(
    "kyoto",
    new ConversationQuery());
```

Common mutations retry once on concurrent edits and return `MutationResult.Ok`, `NotFound`, or `Conflict`. Other errors and cancellation still propagate:

```csharp
MutationResult result = await store.TryRenameAsync(id, "Kyoto itinerary");
await store.TrySetFlagsAsync(id, isFavorite: true, isArchived: null);
```

For conditional edits, call the token-based methods directly and use the current `UpdatedAt` value from `GetConversationMetadataAsync()` or `GetConversationAsync()`.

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
