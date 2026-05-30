# Simulacrum.AI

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
  AI/             Packaged entry point (`Simulacrum.AI`)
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
