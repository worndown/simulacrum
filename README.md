# Simulacrum.AI

[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI?logo=nuget&label=Simulacrum.AI)](https://www.nuget.org/packages/Simulacrum.AI/)
[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI.Storage.Sqlite?logo=nuget&label=Storage.Sqlite)](https://www.nuget.org/packages/Simulacrum.AI.Storage.Sqlite/)
[![License](https://img.shields.io/badge/license-GNU%20GPLv3-brightgreen)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-net10.0-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

Simulacrum.AI is a `net10.0` library aligned with `Microsoft.Extensions.AI`. It gives you one chat-oriented surface across OpenAI, Azure OpenAI, Anthropic, Google Gemini, DeepSeek, and local GGUF models through LLamaSharp, plus an optional SQLite-backed conversation store package.

## Packages

| Package | What it gives you |
| --- | --- |
| `Simulacrum.AI` | Provider adapters, model registry, message-building helpers, tools, and conversation APIs |
| `Simulacrum.AI.Storage.Sqlite` | Optional SQLite + EF Core implementation of `IConversationStore`, plus `AddSqliteConversations(...)` |

```bash
dotnet add package Simulacrum.AI
# Optional: persisted conversations over SQLite
dotnet add package Simulacrum.AI.Storage.Sqlite
```

## Quick Start

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IChatClient client = provider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);

ChatResponse response = await client.GetResponseAsync(
[
    await MessageBuilder.CreateUserMessageAsync("Explain why the sky appears blue in two short sentences.")
]);

Console.WriteLine(response.Text);
```

Provider creation initializes `SupportedModels` automatically. Model catalogs are cached under `LocalApplicationData/Simulacrum.AI/Models`, with separate files for each provider, endpoint, and credential scope. First creation waits for model enumeration when no usable cache exists; later instances can load the catalog offline. Call `RefreshModelsAsync` when you want an updated cloud catalog. Local LLaMA caches are automatically invalidated when model files, sidecars, or configuration change. Cache writes are best effort: storage failures do not prevent use of a successfully enumerated catalog.

For persisted conversations, register the optional storage package:

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddSqliteConversations("chats.db");
```

## Documentation

- [Packages, setup, providers, and testing](docs/packages.md)
- [Conversation APIs and usage patterns](docs/conversations.md)
- [SQLite storage package reference](docs/storage-sqlite.md)
- [Local LLama configuration, images, PDFs, and function calling](docs/llama.md)
- [LLama tests, fixtures, and package acceptance](tests/LLama.Tests/README.md)

## Build From Source

```bash
dotnet restore Simulacrum.slnx
dotnet build Simulacrum.slnx -c Release
```

## License

See `LICENSE`.
