# Simulacrum.AI

[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI?logo=nuget&label=Simulacrum.AI)](https://www.nuget.org/packages/Simulacrum.AI/)
[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI.Storage.Sqlite?logo=nuget&label=Simulacrum.AI.Storage.Sqlite)](https://www.nuget.org/packages/Simulacrum.AI.Storage.Sqlite/)
[![License](https://img.shields.io/badge/license-GNU%20GPLv3-brightgreen)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-net10.0-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

Simulacrum.AI gives .NET applications one `Microsoft.Extensions.AI.IChatClient` API for OpenAI, Azure-hosted models, Anthropic, Google Gemini, DeepSeek, OpenRouter, and local GGUF models through LLamaSharp.

- Reuse messages, options, responses, streaming, and function-calling contracts across providers.
- Switch providers or compare cloud and local models while keeping your application’s chat flow.
- Discover models and their capabilities, build prompts with attachments, and manage conversations with optional SQLite persistence.

Capabilities vary by model and provider; the unified API keeps those choices in configuration and model selection.

## Quick Start

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and an OpenAI API key with access to `gpt-5.4-mini`.

```bash
dotnet new console -n SimulacrumQuickStart -f net10.0
cd SimulacrumQuickStart
dotnet add package Simulacrum.AI
```

Set `OPENAI_API_KEY` in your shell: `$env:OPENAI_API_KEY = "your-api-key"` in PowerShell, or `export OPENAI_API_KEY="your-api-key"` in bash. Replace `Program.cs` with:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IChatClient client = provider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);

ChatMessage[] messages = [new(ChatRole.User, "Explain why the sky appears blue in two short sentences.")];
ChatResponse response = await client.GetResponseAsync(messages);
Console.WriteLine(response.Text);
```

Run with `dotnet run`. For streaming, replace the response call and output with:

```csharp
await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages))
{
    Console.Write(update.Text);
}
```

Choose models from `provider.SupportedModels`, use a known `ModelRegistry` definition, or supply a hand-written `ModelInfo`. Models are identified by publisher and request ID, independently of the hosting `Provider`. OpenAI and Azure share `ModelRegistry.OpenAI` definitions. Provider creation initializes the catalog from a disk cache or discovery; the first cloud initialization can make network calls. Call `await provider.RefreshModelsAsync()` to update it. Azure uses the bundled registry because API-key credentials cannot discover models or deployments through a `/models` endpoint. See [provider setup, discovery, and caching](docs/packages.md#supported-providers).

## Providers And Clients

Providers discover supported models using the provider SDK or the internal `RestClient` at the provider's default base URI. Azure uses the bundled registry and a configured resource endpoint; local LLama discovers GGUF files. A client created through `IAIProvider.GetChatClient` is configured to use a model hosted by that provider.

Clients implement chat protocols behind `IChatClient`: OpenAI Responses, OpenAI Chat Completions, Anthropic Messages, and Google Gemini. Protocols can be shared across hosts: DeepSeek uses `OpenAICompletionsChatClient`, while OpenRouter uses `AnthropicMessagesChatClient`. The first three clients accept an explicit base URI, so applications can call another compatible host directly. Google currently uses `generateContent` through the GenAI SDK and has no custom-URI constructor; local LLama uses a separate inference client.

See [providers and clients](docs/packages.md#providers-and-clients) for protocol details and direct client construction.

## Packages

| Package | What it gives you |
| --- | --- |
| `Simulacrum.AI` | Provider adapters, model registry, message-building helpers, tools, conversation APIs, and execution-journal scopes and review contracts |
| `Simulacrum.AI.Storage.Sqlite` | Optional SQLite + EF Core persistence for conversations and execution evidence, plus `AddSqliteConversations(...)` |

For persistence, install `Simulacrum.AI.Storage.Sqlite` and register `services.AddSqliteConversations("chats.db")`. See the [conversation guide](docs/conversations.md) for setup and usage.

## Documentation

- [Packages, providers and clients, credentials, model discovery, caching, and Azure](docs/packages.md)
- [Conversation APIs and usage patterns](docs/conversations.md)
- [SQLite storage package reference](docs/storage-sqlite.md)
- [Opt-in tool-execution journaling, manual/raw scopes, review, and explicit cleanup](docs/tool-execution-journal.md)
- [Local LLama configuration, images, PDFs, and function calling](docs/llama.md)
- [LLama tests, fixtures, and package acceptance](tests/LLama.Tests/README.md)
- [Live cloud and native conversation integration tests](tests/Integration.Tests/README.md)

## Build From Source

```bash
dotnet restore Simulacrum.slnx
dotnet build Simulacrum.slnx -c Release
```

## License

See `LICENSE`.
