# Packages And Setup

## Packages

| Package | Purpose |
| --- | --- |
| `Simulacrum.AI` | Unified package that bundles the abstractions, core helpers, provider adapters, and tools assemblies |
| `Simulacrum.AI.Storage.Sqlite` | Optional SQLite + EF Core persistence for `IConversationStore` and `IConversationService` |

Install from NuGet:

```bash
dotnet add package Simulacrum.AI
# Optional: persisted conversations over SQLite
dotnet add package Simulacrum.AI.Storage.Sqlite
```

Build from source:

```bash
dotnet restore Simulacrum.slnx
dotnet build Simulacrum.slnx -c Release
```

## Platform Support

The packages target `net10.0` and are intended to run on Windows, Linux, and macOS.

Most features are cross-platform. The notable exception is image conversion for non-`JPEG`/`PNG`/`WebP` inputs, which uses `System.Drawing` and is Windows-only. On Linux and macOS, keep local and URL-fetched image inputs in `JPEG`, `PNG`, or `WebP` format.

For local LLama backend and media requirements, see the [LLama reference](llama.md#setup).

## Supported Providers

| Provider | Environment variables | Notes |
| --- | --- | --- |
| OpenAI | `OPENAI_API_KEY`, optional `OPENAI_ENDPOINT` | Supports an OpenAI-compatible endpoint override. |
| Azure OpenAI | `AZURE_OPENAI_API_KEY`, `AZURE_OPENAI_ENDPOINT` | Endpoint is required. |
| Anthropic | `ANTHROPIC_API_KEY` or `ANTHROPIC_AUTH_TOKEN`, optional `ANTHROPIC_BASE_URL` | Supports either API key or auth token. |
| Google Gemini | `GEMINI_API_KEY` | Uses the Google GenAI SDK. |
| DeepSeek | `DEEPSEEK_API_KEY`, optional `DEEPSEEK_BASE_URL` | Defaults to `https://api.deepseek.com`. |
| Local LLama | `LLAMA_MODELS_PATH`, or typed `LLamaProviderOptions` | Metadata-only GGUF discovery; configurable vision projector, PDF preprocessing, and supported tool protocols. |

Model definitions live in `ModelRegistry`. For the exact provider and model catalog shipped by the current codebase, inspect `src/Core/ModelRegistry.cs`.

Local LLama models are discovered from your directory. The [LLama reference](llama.md)
covers configuration, capabilities, attachments, function calling, and examples.

## Message Building

`MessageBuilder` helps construct `ChatMessage` instances from plain text and attached content.

- Local files are converted into the right `DataContent` shape.
- Remote URLs are fetched and attached as referenced content.
- `.docx` files are converted to text before upload.
- `.xlsx` files are converted into per-sheet CSV payloads.
- Common image formats are supported, with the Windows-only fallback noted above.

Example:

```csharp
ChatMessage localFilePrompt = await MessageBuilder.CreateUserMessageAsync(
    "What does this spreadsheet show?",
    [MessageBuilder.CreateFileUri("report.xlsx")]);
```

## Tools And MCP

The main package also includes:

- `GoogleSearchTool` for Google Custom Search-backed web search and readable-page extraction
- `LocalMcpServer` for launching and connecting to a local HTTP-based MCP server process

## Repository Layout

```text
src/
  Abstractions/   Shared interfaces and capability types
  AI/             Packaged entry point, conversation services, and DI registration
  Core/           Model registry, message helpers, converters, utilities
  Providers/      Provider-specific chat clients and adapters
  Storage/        Optional persistence packages
  Tools/          Optional tools and web-search helpers
tests/
  AI.Tests/             Conversation-service coverage
  Core.Tests/           Offline core, client, and cloud-provider coverage
  Integration.Tests/    Live cloud-provider coverage
  LLama.Tests/          Offline and native local-provider coverage
  Storage.Sqlite.Tests/ Offline storage coverage
```

## Testing

Offline test suites:

```bash
dotnet test tests/Core.Tests/Core.Tests.csproj
dotnet test tests/AI.Tests/AI.Tests.csproj
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj
```

Cloud-provider unit tests live under `tests/Core.Tests/Providers/<Provider>/`. They use scripted transports and temporary caches, including OpenRouter's model metadata fixtures. Shared cache mechanics remain in `ModelCatalogCacheTests`.

`tests/Integration.Tests` calls live APIs and requires matching credentials in environment variables. It includes shared chat tests and discovery tests for OpenAI, Anthropic, Google, DeepSeek, and OpenRouter. Discovery tests explicitly refresh an isolated catalog, check provider-specific cloud metadata and filtering, and restore the cache offline. Azure currently uses registry models and has no cloud discovery test.

Run only live discovery tests with:

```bash
dotnet test tests/Integration.Tests/Integration.Tests.csproj --filter "FullyQualifiedName~DiscoveryTests"
```

Discovery tests report an inconclusive result when their provider's API key is missing.

The [LLama test guide](../tests/LLama.Tests/README.md) contains offline/native test
commands, fixture setup and provenance, and fresh-package acceptance instructions.
