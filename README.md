# Simulacrum.AI

[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI?logo=nuget&label=Simulacrum.AI)](https://www.nuget.org/packages/Simulacrum.AI/)
[![NuGet](https://img.shields.io/nuget/v/Simulacrum.AI.Storage.Sqlite?logo=nuget&label=Simulacrum.AI.Storage.Sqlite)](https://www.nuget.org/packages/Simulacrum.AI.Storage.Sqlite/)
[![License](https://img.shields.io/badge/license-GNU%20GPLv3-brightgreen)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-net10.0-512BD4)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

Simulacrum.AI gives .NET applications one `Microsoft.Extensions.AI.IChatClient` API for OpenAI, Azure-hosted models, Anthropic, Google Gemini, DeepSeek, OpenRouter, and local GGUF models through LLamaSharp. It also provides model discovery, attachment helpers, tools, and conversations with optional SQLite persistence.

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

using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.OpenAI);
using IChatClient client = provider.GetChatClient("gpt-5.4-mini");

ChatMessage[] messages = [new(ChatRole.User, "Explain why the sky appears blue in two short sentences.")];
ChatResponse response = await client.GetResponseAsync(messages);
Console.WriteLine(response.Text);
```

Run with `dotnet run`.

This example sends an exact ID without discovery or registry membership. A named definition such as `ModelRegistry.OpenAI.Gpt54Mini` can also supply optional diagnostics. Cloud turns send only caller-selected inference settings; Messages requires an explicit `ChatOptions.MaxOutputTokens` budget. To [discover available models](docs/packages.md#model-discovery), call `await provider.GetModelsAsync()`. The first call discovers models; later calls reuse the immutable snapshot for that provider instance. Pass `refresh: true` to repeat discovery.

The [breaking API migration guide](docs/packages.md#migrating-model-consumers) covers `ModelInfo`, nullable capabilities, custom providers, and explicit Azure protocols.

Azure can [discover Foundry deployments](docs/packages.md#azure-configuration) using a separate `CloudProviderOptions.FoundryProjectEndpoint` and Azure CLI (`az login`), without an API key. API-key inference continues to use a resource endpoint and needs no Azure CLI. Existing applications require no migration for this additive discovery feature.

For SQLite persistence, install `Simulacrum.AI.Storage.Sqlite`.

## Documentation

- [Packages, providers, build, and verification](docs/packages.md)
- [Embedding catalogs, metadata, and generators](docs/embeddings.md)
- [Text reranking, Qwen3 exports, scores, and execution limits](docs/reranking.md)
- [Conversations, tools, paths, and queries](docs/conversations.md)
- [SQLite storage and migrations](docs/storage-sqlite.md)
- [Tool-execution journaling and review](docs/tool-execution-journal.md)
- [Local LLama configuration and capabilities](docs/llama.md)
- [LLama tests and fixtures](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md)
- [Live integration tests](https://github.com/worndown/simulacrum/blob/master/tests/Integration.Tests/README.md)

See [LICENSE](LICENSE).
