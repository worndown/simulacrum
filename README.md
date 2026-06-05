# Simulacrum.AI

[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI?logo=nuget&label=NuGet)](https://www.nuget.org/packages/Simulacrum.AI/)
[![License](https://img.shields.io/badge/license-GNU%20GPLv3-brightgreen)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-net10.0-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
[![Windows](https://img.shields.io/badge/Windows-supported-0078D6?logo=windows&logoColor=white)](#platform-support)
[![Linux](https://img.shields.io/badge/Linux-supported-FCC624?logo=linux&logoColor=black)](#platform-support)
[![macOS](https://img.shields.io/badge/macOS-supported-000000?logo=apple&logoColor=white)](#platform-support)
[![OpenAI](https://img.shields.io/badge/OpenAI-supported-412991?logo=openai&logoColor=white)](#supported-providers)
[![Azure OpenAI](https://img.shields.io/badge/Azure%20OpenAI-supported-0078D4?logo=microsoftazure&logoColor=white)](#supported-providers)
[![Anthropic](https://img.shields.io/badge/Anthropic-supported-191919?logo=anthropic&logoColor=white)](#supported-providers)
[![Gemini](https://img.shields.io/badge/Gemini-supported-4285F4?logo=google&logoColor=white)](#supported-providers)
[![DeepSeek](https://img.shields.io/badge/DeepSeek-supported-4D6BFE)](#supported-providers)

Simulacrum.AI is a `net10.0` library that presents a single chat-oriented surface across multiple AI providers while staying aligned with `Microsoft.Extensions.AI`.

The repository contains:

- Provider adapters for OpenAI, Azure OpenAI, Anthropic, Google Gemini, and DeepSeek
- A shared model registry with provider/model capability metadata
- Message-building helpers for prompts, local files, and web content
- Tooling helpers, including a Google Custom Search-backed web search tool and a local MCP server wrapper
- Core and provider-specific test suites

## What It Gives You

- One factory-driven way to create provider clients
- A shared `IModelInfo` abstraction for model selection and capability inspection
- `GetResponseAsync` and streaming support via `IChatClient`
- Tool/function calling across supported providers
- Reasoning-effort metadata and validation
- File and URL attachment helpers for multimodal prompts
- Stateful, persistence-backed conversations with streaming, per-call usage tracking, and optional automatic titling
- A single NuGet package that bundles the provider, core, abstractions, and tools assemblies

## Package

- Package ID: `Simulacrum.AI`
- Target framework: `net10.0`

If you are consuming it from NuGet:

```bash
dotnet add package Simulacrum.AI
```

If you are working from source:

```bash
dotnet restore Simulacrum.slnx
dotnet build Simulacrum.slnx -c Release
```

## Platform Support

Simulacrum.AI targets `net10.0` and is intended to run on Windows, Linux, and macOS.

Most features are cross-platform. The only current platform-specific path is image conversion for non-`JPEG`/`PNG`/`WebP` inputs, which uses `System.Drawing` and is Windows-only. On Linux and macOS, keep local and URL-fetched image inputs in `JPEG`, `PNG`, or `WebP` format.

## Supported Providers

| Provider | Environment variables | Notes |
| --- | --- | --- |
| OpenAI | `OPENAI_API_KEY`, optional `OPENAI_ENDPOINT` | OpenAI-compatible endpoint override is supported. |
| Azure OpenAI | `AZURE_OPENAI_API_KEY`, `AZURE_OPENAI_ENDPOINT` | Endpoint is required. |
| Anthropic | `ANTHROPIC_API_KEY` or `ANTHROPIC_AUTH_TOKEN`, optional `ANTHROPIC_BASE_URL` | Supports either API key or auth token. |
| Google Gemini | `GEMINI_API_KEY` | Uses the Google GenAI SDK. |
| DeepSeek | `DEEPSEEK_API_KEY`, optional `DEEPSEEK_BASE_URL` | Defaults to `https://api.deepseek.com`. |

Model definitions live in `ModelRegistry`. The repository currently includes named model entries for:

- OpenAI: `gpt-5.3-chat-latest`, `gpt-5.4`, `gpt-5.4-pro`, `gpt-5.4-mini`, `gpt-5.4-nano`
- Azure OpenAI: `gpt-5.4`, `gpt-5.4-pro`, `gpt-5.4-mini`, `gpt-5.4-nano`
- Anthropic: `claude-haiku-4-5`, `claude-sonnet-4-6`, `claude-opus-4-6`
- Google: `gemini-3-flash-preview`, `gemini-3.1-pro-preview`
- DeepSeek: `deepseek-v4-flash`, `deepseek-v4-pro`

Provider and model behavior is intentionally described in code instead of prose. For exact modality, reasoning, function-calling, and hosted-tool metadata, inspect `src/Core/ModelRegistry.cs`.

## Quick Start

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IChatClient client = provider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);

ChatMessage message = await MessageBuilder.CreateUserMessageAsync(
    "Summarize the attached document in three bullets.",
    [MessageBuilder.CreateFileUri("document.docx")]);

ChatResponse response = await client.GetResponseAsync(
    [message],
    new ChatOptions
    {
        Reasoning = new ReasoningOptions
        {
            Effort = ReasoningEffort.None
        }
    });

Console.WriteLine(response.Text);
```

If you want to pass credentials explicitly instead of reading from environment variables:

```csharp
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(
    Provider.Azure,
    apiKey: "<api-key>",
    endpoint: new Uri("https://your-resource.openai.azure.com/"));
```

## Building Messages

`MessageBuilder` helps construct user messages from plain text plus attached content.

- Local files are converted to the appropriate `DataContent`
- Remote URLs are fetched and attached as referenced content
- `.docx` files are converted to text before upload
- `.xlsx` files are converted to per-sheet CSV payloads
- Common image formats are supported, with Windows-only JPEG fallback for non-JPEG/PNG/WebP images

Examples:

```csharp
using Simulacrum.AI;

ChatMessage localFilePrompt = await MessageBuilder.CreateUserMessageAsync(
    "What does this spreadsheet show?",
    [MessageBuilder.CreateFileUri("report.xlsx")]);

ChatMessage webPrompt = await MessageBuilder.CreateUserMessageAsync(
    "Summarize this article.",
    [new Uri("https://example.com/article")]);
```

## Conversations

For multi-turn, persisted chat, the package layers a conversation API on top of `IChatClient`. `IConversationService` orchestrates each turn — load history, run the completion, persist the new messages, record per-call token usage, and (optionally) auto-title the conversation. The caller passes the `IChatClient` per request; the service never picks one for you.

Persistence is an abstraction. The package defines `IConversationStore` but intentionally does **not** ship an implementation — you supply one (for example a SQLite-backed store in your application, or a separate data package). All mutations use optimistic concurrency: a conversation's `UpdatedAt` is the version token, so a user rename racing the library's background auto-naming can't silently lose a write.

### Register the services

`AddConversations()` lives in the `Microsoft.Extensions.DependencyInjection` namespace, so it lights up wherever you build a service collection. It registers `IConversationService` (scoped), a `TimeProvider`, and a default outbound-context builder. You must register an `IConversationStore`; registering an `ISummarizer` is optional and enables automatic titling.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Services;

var services = new ServiceCollection();
services.AddLogging();

// Required: your persistence implementation of IConversationStore.
services.AddSingleton<IConversationStore>(/* your store */);

// Optional: enables automatic conversation titling. Provider chat clients
// expose an ISummarizer via IChatClient.GetService<ISummarizer>().
// services.AddSingleton<ISummarizer>(...);

services.AddConversations();

await using ServiceProvider app = services.BuildServiceProvider();
```

### Run a conversation

`IConversationService` is scoped, so resolve it inside a scope and supply the chat client on each call.

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI;
using Simulacrum.AI.Chat;

using IAIProvider aiProvider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IChatClient client = aiProvider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);

using IServiceScope scope = app.CreateScope();
IConversationService conversations = scope.ServiceProvider.GetRequiredService<IConversationService>();

// Create a conversation and run its first turn atomically (a failed first turn persists nothing).
Guid id = await conversations.CreateConversationAsync(
    client,
    await MessageBuilder.CreateUserMessageAsync("Plan a three-day trip to Kyoto."));

// Continue the conversation; prior turns are loaded and shaped for you.
IReadOnlyList<ChatResponse> responses = await conversations.CompleteAsync(
    id,
    client,
    await MessageBuilder.CreateUserMessageAsync("Make day two rainy-day friendly."));

Console.WriteLine(responses[^1].Text);
```

Streaming takes the same inputs and persists once the stream completes:

```csharp
await foreach (ChatResponseUpdate update in conversations.CompleteStreamingAsync(
    id, client, await MessageBuilder.CreateUserMessageAsync("Now summarize the plan.")))
{
    Console.Write(update.Text);
}
```

### List, search, and mutate

Listing and search run against `IConversationStore` directly, using `ConversationQuery` for paging, sorting, and flag filtering.

```csharp
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

IConversationStore store = scope.ServiceProvider.GetRequiredService<IConversationStore>();

IReadOnlyList<ConversationMetadata> recent = await store.GetConversationsAsync(
    new ConversationQuery { Limit = 20, Filter = ConversationFilter.Active });

IReadOnlyList<ConversationMetadata> hits = await store.SearchAsync("kyoto", new ConversationQuery());
```

Renames, favorite/archive flags, and deletes are guarded by the `UpdatedAt` token. The `TryRenameAsync` / `TrySetFlagsAsync` / `TryDeleteAsync` extension helpers perform the read-modify-write-retry for you and return a `MutationResult` instead of throwing:

```csharp
MutationResult result = await store.TryRenameAsync(id, "Kyoto itinerary");
if (result == MutationResult.Conflict)
{
    // Lost a race with a concurrent writer — re-read and retry if it still matters.
}

await store.TrySetFlagsAsync(id, isFavorite: true, isArchived: null);
```

For a *conditional* mutation (e.g. "rename only while still untitled"), call the token-based store methods (`UpdateNameAsync`, `UpdateFlagsAsync`, `DeleteAsync`) directly: read `GetConversationMetadataAsync`, pass its `UpdatedAt` back, and handle `ConcurrencyConflictException` by re-reading.

### Usage tracking and automatic titling

Every model call records a `UsageRecord` (input/output/cached/reasoning tokens, provider, model, and turn id). Query it with `GetUsageAsync`:

```csharp
using Simulacrum.AI.Chat.Querying;

IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(new UsageQuery { ConversationId = id });
int inputTokens = usage.Sum(u => u.InputTokens ?? 0);
```

When an `ISummarizer` is registered, the first turn of an unnamed conversation triggers background titling. It never blocks the turn and resolves the title race-safely (it will not clobber a manual rename). Subscribe to be notified:

```csharp
conversations.ConversationRenamed += (_, e) =>
    Console.WriteLine($"Conversation {e.ConversationId} titled: {e.Name}");
```

By default, prior-turn reasoning is stripped from the context sent to the model — it has no cross-turn value, and resending stale reasoning can trigger provider errors. The persisted transcript stays full-fidelity. To change how outbound history is shaped, register your own `IChatContextBuilder` (for example a `ContextBuilder` composed of custom `IContextProcessor` steps, from `Simulacrum.AI.Chat.Context`) before calling `AddConversations()`.

## Tools And MCP

The repository includes a small tools layer on top of `Microsoft.Extensions.AI`:

- `GoogleSearchTool` exposes a `web_search` function backed by Google Custom Search and readable-page extraction
- `LocalMcpServer` can start, stop, and connect to a local HTTP-based MCP server process

This is useful when you want a provider-neutral chat client but still need external tools or a local MCP workflow.

## Testing

Core tests do not require live model access:

```bash
dotnet test tests/Core.Tests/Core.Tests.csproj
```

Provider-specific suites under `tests/OpenAI.Tests`, `tests/Azure.Tests`, `tests/Anthropic.Tests`, `tests/Google.Tests`, and `tests/DeepSeek.Tests` are integration tests. They call live APIs and require the matching credentials to be present in environment variables.

## Repository Layout

```text
src/
  Abstractions/   Shared interfaces and capability types
  AI/             Packaged entry point, conversation services, and DI registration (`Simulacrum.AI`)
  Core/           Model registry, message helpers, converters, utilities
  Providers/      Provider-specific chat clients and adapters
  Tools/          Optional tools and web-search helpers
tests/
  Core.Tests/     Offline/unit-style coverage
  *.Tests/        Provider integration coverage
```

## Packaging

The publish workflow packs `src/AI/AI.csproj` and bundles these assemblies into the final `Simulacrum.AI` package:

- `Simulacrum.AI`
- `Simulacrum.AI.Abstractions`
- `Simulacrum.AI.Core`
- `Simulacrum.AI.Tools`
- `Simulacrum.AI.Providers.Anthropic`
- `Simulacrum.AI.Providers.Azure`
- `Simulacrum.AI.Providers.DeepSeek`
- `Simulacrum.AI.Providers.Google`
- `Simulacrum.AI.Providers.OpenAI`

## License

See `LICENSE`.
