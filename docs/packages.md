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

The local LLama provider decodes `DataContent` images with SkiaSharp and processes PDFs
with PdfPig and PDFtoImage/PDFium. These media dependencies include native assets for
Windows, Linux, and macOS. The bundled CUDA13 LLama backend targets Windows/Linux x64
and needs compatible drivers; other hardware needs a matching LLamaSharp **0.30.0**
backend (such as `LLamaSharp.Backend.Cpu`) and suitable offloading settings. GGUF model
and vision-projector files are supplied separately.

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

Local LLama models are discovered from your directory. See [the provider reference](../src/Providers/LLama/README.md)
for per-model sidecars and overrides, inferred versus verified capability evidence,
`Auto`/`TextOnly`/`TextAndImages` PDF modes, attachment/page/rendering limits, supported
Qwen/Llama/Harmony profiles, explicit `generic-json` opt-in, and complete tool examples.
Both response modes accept text/image/PDF bytes and return validated calls; `Conversation`
owns invocation, with manual execution for streamed turns.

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
  Core.Tests/           Offline/unit-style coverage
  Storage.Sqlite.Tests/ Offline storage coverage
  *.Tests/              Provider integration coverage
```

## Testing

Offline test suites:

```bash
dotnet test tests/Core.Tests/Core.Tests.csproj
dotnet test tests/AI.Tests/AI.Tests.csproj
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --filter "TestCategory=Unit" --settings tests/LLama.Tests/offline.runsettings
```

Provider-specific suites under `tests/OpenAI.Tests`, `tests/Azure.Tests`, `tests/Anthropic.Tests`, `tests/Google.Tests`, and `tests/DeepSeek.Tests` are integration tests. They call live APIs and require matching credentials in environment variables.

LLama's `NativeIntegration` category uses local pinned models and projectors; it never
downloads fixtures. See [LLama test setup](../tests/LLama.Tests/README.md). Cloud checks
remain separate. To validate packaging without models on Windows x64:

```powershell
./scripts/Test-LLamaPackage.ps1 -SkipNative
```

For the full packaged image/scanned-PDF/function/follow-up gate, supply the directory
containing `Qwen3.5-4B-Q4_K_M.gguf` and its matching `mmproj-F16.gguf`:

```powershell
./scripts/Test-LLamaPackage.ps1 -ModelsDirectory 'E:\Models\qwen3.5-4b'
```

The script packs a unique local version, restores a fresh consumer with no project
references, verifies dependency/native assets, publishes it, and executes both response
modes. It prints the temporary artifact directory for inspection. The release workflow
runs the package and fresh-consumer asset checks with `-SkipNative`; native model
acceptance is run separately on a machine with the pinned fixtures and sufficient memory.
