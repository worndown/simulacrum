# Simulacrum.AI

[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI?logo=nuget&label=Simulacrum.AI)](https://www.nuget.org/packages/Simulacrum.AI/)
[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI.Storage.Sqlite?logo=nuget&label=Simulacrum.AI.Storage.Sqlite)](https://www.nuget.org/packages/Simulacrum.AI.Storage.Sqlite/)
[![License](https://img.shields.io/badge/license-GNU%20GPLv3-brightgreen)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-net10.0-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

Simulacrum.AI gives .NET applications one `Microsoft.Extensions.AI.IChatClient` API for OpenAI, Azure-hosted models, Anthropic, Google Gemini, DeepSeek, OpenRouter, and local GGUF models through LLamaSharp. It also provides model discovery, attachment helpers, tools, and conversations with optional SQLite persistence.

Messages, streaming, and function-calling contracts are shared; supported capabilities vary by model and provider.

OpenAI, Google, and local LLaMA providers expose embedding model catalogs and generators through `SupportedEmbeddingModels` and `GetEmbeddingGenerator`. Local Qwen3 rank-head GGUFs also support text reranking through `SupportedRerankingModels` and `IReranker`, returning ordered candidate indices and relevance scores. See the [embeddings guide](docs/embeddings.md) and [reranking guide](docs/reranking.md) for usage and validated exports.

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

Choose models from `provider.SupportedModels`, use a `ModelRegistry` definition, or supply a `ModelInfo`. Provider creation loads a cached catalog or waits for discovery, which can make network calls. Call `await provider.RefreshModelsAsync()` to refresh it. See [provider setup, discovery, and caching](docs/packages.md#supported-providers), including Azure deployment configuration.

Browse embedding metadata separately:

```csharp
foreach (IEmbeddingModelInfo model in provider.SupportedEmbeddingModels)
{
    Console.WriteLine($"{model.Id}: {model.DefaultDimensions} dimensions, {model.ContextLength} input tokens");
}
```

## Providers And Clients

Providers discover models and create configured clients. `Provider` identifies the host; `IModelInfo.Publisher` identifies the model developer. Clients implement OpenAI Responses, Chat Completions, Anthropic Messages, Gemini `generateContent`, or local LLama inference. Compatible hosts can reuse the cloud protocol clients; see [providers and clients](docs/packages.md#providers-and-clients) for endpoints and direct construction.

## Packages

| Package | What it gives you |
| --- | --- |
| `Simulacrum.AI` | Providers, chat clients, embedding generators, rerankers, model registry, message helpers, tools, conversations, and execution-journal APIs |
| `Simulacrum.AI.Storage.Sqlite` | Optional SQLite + EF Core persistence for conversations and execution evidence, plus `AddSqliteConversations(...)` |

For persistence, install `Simulacrum.AI.Storage.Sqlite` and register `services.AddSqliteConversations("chats.db")`. See the [conversation guide](docs/conversations.md) for setup and usage.

SQLite supports directory and single-conversation Markdown [backup and restore](docs/storage-sqlite.md#markdown-backup-and-restore), preserving conversation identities, ordered messages, attachments, and folder paths. Usage history and execution journals require separate backups.

## Documentation

- [Packages, provider setup, model discovery, and Azure](docs/packages.md)
- [Embedding catalogs, metadata, and generators](docs/embeddings.md)
- [Text reranking, Qwen3 exports, scores, and execution limits](docs/reranking.md)
- [Conversations, tools, paths, and queries](docs/conversations.md)
- [SQLite storage and migrations](docs/storage-sqlite.md)
- [Tool-execution journaling and review](docs/tool-execution-journal.md)
- [Local LLama configuration and capabilities](docs/llama.md)
- [LLama tests and fixtures](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md)
- [Live integration tests](https://github.com/worndown/simulacrum/blob/master/tests/Integration.Tests/README.md)

## Build From Source

```bash
dotnet restore Simulacrum.slnx
dotnet build Simulacrum.slnx -c Release
```

## License

See [LICENSE](LICENSE).
