# Conversations

Simulacrum.AI exposes a conversation layer on top of `IChatClient`.

- `IConversationService` orchestrates each turn.
- `IConversationStore` persists conversations, messages, flags, and usage records.
- `ISummarizer` is optional and enables automatic conversation titling.

If you want a ready-made store, use `Simulacrum.AI.Storage.Sqlite`. If you already have your own persistence layer, register your own `IConversationStore` and call `AddConversations()`.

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

`AddConversations()` registers `IConversationService` (scoped), `TimeProvider`, and the default outbound-context builder. It does not register an `IConversationStore`.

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

Streaming uses the same store-backed flow and persists once the stream completes:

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

Common mutations have retry helpers that return `MutationResult` instead of throwing:

```csharp
MutationResult result = await store.TryRenameAsync(id, "Kyoto itinerary");
await store.TrySetFlagsAsync(id, isFavorite: true, isArchived: null);
```

For conditional edits, call the token-based methods directly and use the current `UpdatedAt` value from `GetConversationMetadataAsync()` or `GetConversationAsync()`.

## Usage Tracking And Auto Titling

Every completed model call can be recorded as a `UsageRecord`.

```csharp
using Simulacrum.AI.Chat.Querying;

IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(
    new UsageQuery { ConversationId = id });
```

When an `ISummarizer` is registered, the first turn of an unnamed conversation can trigger background titling. The service raises `ConversationRenamed` when that title lands.

## Context Shaping

By default, previous-turn reasoning is stripped from the context sent back to the model. The persisted transcript stays full-fidelity, but the outbound prompt avoids re-sending stale reasoning artifacts.

To change that behavior, register your own `IChatContextBuilder` before calling `AddConversations()`.
