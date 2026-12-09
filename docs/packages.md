# Packages and setup

## Packages

| Package | Purpose |
| --- | --- |
| `Simulacrum.AI` | Providers, chat clients, embedding generators, rerankers, model registry, message helpers, tools, conversations, and execution-journal APIs; bundles six Simulacrum assemblies |
| `Simulacrum.AI.Storage.Sqlite` | Optional SQLite + EF Core persistence for conversations and execution evidence |

Both packages target `net10.0`. Install from NuGet:

```bash
dotnet add package Simulacrum.AI
# Optional persistence
dotnet add package Simulacrum.AI.Storage.Sqlite
```

Register `services.AddSqliteConversations("chats.db")` for persistence. Automatic non-streaming execution journaling is opt-in through `services.AddToolExecutionJournaling()`. See [conversations](conversations.md), [SQLite storage](storage-sqlite.md), and [journaling](tool-execution-journal.md).

## Providers and clients

Providers discover models and create clients configured for their hosting service. `IAIProvider.Type` identifies the host; `IModelInfo.Publisher` identifies the model developer. For example, an OpenAI model can be hosted by OpenAI, Azure, or OpenRouter.

Clients implement chat protocols behind `Microsoft.Extensions.AI.IChatClient`:

| Client | Protocol | Explicit base URI |
| --- | --- | --- |
| `OpenAIResponsesChatClient` | OpenAI Responses | Yes |
| `OpenAICompletionsChatClient` | OpenAI Chat Completions | Yes |
| `AnthropicMessagesChatClient` | Anthropic Messages | Yes |
| `GoogleInteractionsChatClient` | Gemini `generateContent` through the Google GenAI SDK | No |
| `LLamaChatClient` | Local GGUF inference through LLamaSharp | Local files |

Despite its class name, `GoogleInteractionsChatClient` uses `generateContent`, not Google's Interactions API.

Embedding generators use Microsoft's `IEmbeddingGenerator<string, Embedding<float>>`.
Local text rerankers use Simulacrum's `IReranker` and return candidate indices and
relevance scores. Both capabilities are bundled in `Simulacrum.AI`; see
[embeddings](embeddings.md) and [reranking](reranking.md).

### Direct client construction

A compatible host can reuse a protocol client without a provider. Supply its base URI, API key, and a model descriptor with the host's request ID, capabilities, and limits:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;

using IChatClient client = new OpenAICompletionsChatClient(
    endpoint: new Uri("https://api.deepseek.com/"),
    apiKey: "your-deepseek-api-key",
    modelInfo: ModelRegistry.DeepSeek.DeepSeek4Flash,
    provider: Provider.DeepSeek);
ChatResponse response = await client.GetResponseAsync(
    [new ChatMessage(ChatRole.User, "Explain why the sky appears blue.")]);
Console.WriteLine(response.Text);
```

Pass an API base URI with any required version path. The OpenAI SDK appends `responses` or `chat/completions`; the Anthropic SDK appends `v1/messages`. For OpenRouter Messages, use `https://openrouter.ai/api/`. Constructors without an explicit URI use the default OpenAI or Anthropic endpoint. The optional `Provider? provider` selects hosting metadata and service-specific request extensions; when omitted, metadata uses the endpoint hostname.

Direct construction does not discover models. Compatibility, including tools and reasoning, depends on the target host.

## Supported providers

| Provider enum | Environment variables | Chat API |
| --- | --- | --- |
| `Provider.OpenAI` | `OPENAI_API_KEY` | Responses at `https://api.openai.com/v1/` |
| `Provider.Azure` | `AZURE_OPENAI_API_KEY`, `AZURE_OPENAI_ENDPOINT` | Responses, Messages, or Chat Completions, selected by publisher |
| `Provider.Anthropic` | `ANTHROPIC_API_KEY` | Messages at `https://api.anthropic.com/` |
| `Provider.Google` | `GEMINI_API_KEY` | Gemini `generateContent` |
| `Provider.DeepSeek` | `DEEPSEEK_API_KEY` | Chat Completions at `https://api.deepseek.com/` |
| `Provider.OpenRouter` | `OPENROUTER_API_KEY` | Messages at `https://openrouter.ai/api/v1/messages` |
| `Provider.LLama` | `LLAMA_MODELS_PATH`, or `LLamaProviderOptions` | Local GGUF inference; see [LLama setup](llama.md#setup) |

`AIProviderFactory.Default.CreateProvider(provider)` reads these variables. For explicit credentials, use `CreateProvider(provider, apiKey, endpoint: ...)`. The factory's endpoint is required for Azure; other providers use default endpoints. Use [direct construction](#direct-client-construction) for another compatible host. Applications must load any `.env` files themselves.

### Model discovery

`SupportedModels` (chat), `SupportedEmbeddingModels`, and `SupportedRerankingModels` are ready when provider creation returns. Creation loads a valid disk cache or synchronously waits for discovery; initialization failures propagate. Initialize cloud providers outside latency-sensitive request paths. OpenAI, Google, and local LLaMA populate embedding catalogs and create generators. Local LLaMA discovers rerankers and creates clients for supported Qwen3 rank-head exports; cloud providers inherit an empty reranking catalog and throwing factory defaults. See the [embeddings guide](embeddings.md) and [reranking guide](reranking.md) for metadata, configuration, and factory behavior.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
foreach (IModelInfo model in provider.SupportedModels)
    Console.WriteLine($"{model.Id}: {model.Name}, context={model.ContextLength}, input={model.InputModality}");

IModelInfo selected = provider.SupportedModels.Single(m => m.Id == "gpt-5.4-mini");
using IChatClient client = provider.GetChatClient(selected);
```

`IModelInfo` describes operations, token limits, modalities, function support (`Features.Functions`), reasoning, and additional properties. `ModelRegistry` supplies optional definitions grouped by publisher, independently of the discovered catalog. `AllModels` collections remain chat-only; OpenAI and Google also have separate `AllEmbeddingModels` collections.

| Provider | Catalog rules |
| --- | --- |
| OpenAI | Calls `/v1/models`; matches exact IDs against the chat and embedding registries, which supply capabilities and dimensions, and publishes separate catalogs |
| Anthropic | Lists all pages of active models; supplied capabilities must support adaptive thinking. Exact registry matches fill missing capabilities and limits; insufficient metadata is omitted |
| Google | Lists all pages; removes `models/` and classifies `embedContent` as embeddings before chat actions, requiring exact registry dimensions. Other entries use chat conversion, excluding previews and models without `generateContent`. API limits/thinking metadata take precedence over registry fallbacks; missing required metadata causes omission |
| DeepSeek | Calls `/models`; uses API metadata with no registry fallback. Missing IDs or positive token limits fail discovery |
| OpenRouter | Calls `/api/v1/models` with pagination; maps API metadata and excludes `:batch`, `:free`, and IDs starting with `~` |
| Azure | Uses `ModelRegistry.OpenAI.AllModels`; no remote discovery |
| Local LLama | Recursively reads GGUF metadata without loading weights or native libraries; see [local discovery](llama.md#model-discovery-and-caching) |

`GetChatClient` accepts discovered, registry, or hand-written definitions regardless of catalog membership. Direct publisher services require their expected publisher; Azure routes by publisher, OpenRouter accepts arbitrary publishers, and LLama requires file metadata. Catalog entries describe capabilities, not guaranteed model access or deployment availability.

Model identity compares publisher case-insensitively and request ID ordinally. `ModelInfo` trims publisher names and preserves their casing; `ModelPublishers` supplies common constants and `Unknown`. For OpenRouter, keep the full namespaced request ID, such as `openai/gpt-5.4-mini`.

### Catalog caching

Caches live under `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simulacrum.AI", "Models")`, or `%LOCALAPPDATA%\Simulacrum.AI\Models` on Windows. Files use `<provider>-<scope-hash>.models.json`; cloud scopes hash endpoint and credentials without storing credential fields.

- A valid cache, including an empty catalog, skips discovery. Cloud caches have no automatic expiry or refresh.
- `await provider.RefreshModelsAsync(cancellationToken)` replaces all three catalogs on success. Failed or cancelled refreshes preserve the previous catalogs and cache. Re-read `SupportedModels`, `SupportedEmbeddingModels`, and `SupportedRerankingModels`; returned lists are snapshots.
- Missing, unreadable, corrupt, or incompatible caches trigger discovery. Cache-write failures propagate before publication, preserving the previous catalogs and cache. Cache path and TTL are not publicly configurable.
- Cache loading reapplies current metadata conversion rules. Azure resolves cached registry IDs against current definitions. Local file/configuration changes invalidate LLama caches; see the [LLama guide](llama.md#model-discovery-and-caching).

### Azure configuration

Azure uses the bundled OpenAI registry because the provider's API-key credentials cannot discover deployments through `/models`. `RefreshModelsAsync()` reloads the registry locally.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(
    Provider.Azure,
    apiKey: "your-azure-api-key",
    endpoint: new Uri("https://your-resource.openai.azure.com/"));
using IChatClient client = provider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);
```

Supply the resource base endpoint, without an API or deployment path. Routing is case-insensitive by publisher:

| Publisher | Client and appended path |
| --- | --- |
| `openai` | Responses, `openai/v1/` |
| `anthropic` | Messages, `anthropic/v1/` |
| `deepseek` | Chat Completions, `openai/v1/` |

The descriptor's `Id` is sent unchanged as the deployment name. Use a registry definition when your deployment has that ID. Otherwise create a `ModelInfo` with the deployment name and the underlying model's publisher, capabilities, and limits. Anthropic/DeepSeek definitions can be supplied even though the Azure catalog lists only OpenAI definitions.

## Streaming and tool results

Collect streaming updates and aggregate with `updates.ToChatResponseWithRawRepresentation()` when retaining responses for continuation. This preserves replay data, including signed Anthropic thinking; `Conversation` already uses it. Use [streaming tool handling](conversations.md#handling-streaming-tools) to invoke returned functions.

Cloud clients rebuild tool results from the current `FunctionResultContent.CallId`, `Result`, and `Exception`, rather than replaying stale cached SDK outputs. Responses, Chat Completions, and Anthropic use string-valued results:

| Result | Output |
| --- | --- |
| String, `TextContent`, or string-valued `JsonElement` | Unquoted text |
| Nonempty sequence containing only `TextContent` | Text joined by newlines, in order |
| Successful null / null with an exception | `null` / exception message |
| Empty content sequence | `[]` |
| Other JSON values, serializable objects, or mixed `AIContent` | JSON text using `AIJsonUtilities.DefaultOptions` |

Mixed media in these three clients is JSON text, without native image/file function output. Google retains structured JSON under `response.result` (or `response.error` for failures) and supports native image, PDF, and plain-text media in `functionResponse.parts`. Unsupported or undefined values fail preparation before dispatch. Content sequences are consumed once and retain order and duplicates.

## Message building and tools

`MessageBuilder` creates messages with local files or fetched URLs as named `DataContent`. URLs retain citation annotations; local `.docx` files become text, and `.xlsx` sheets become CSV without embedded images.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

ChatMessage prompt = await MessageBuilder.CreateUserMessageAsync(
    "What does this spreadsheet show?", [MessageBuilder.CreateFileUri("report.xlsx")]);
```

Choose a model supporting the resulting modality. Local JPEG/PNG/WebP files work across platforms; other image formats use a Windows-only `System.Drawing` conversion. LLama processes supplied images separately through SkiaSharp; see [attachments](llama.md#attachments-and-pdfs).

The package also includes `GoogleSearchTool` for Google Custom Search and page extraction, and `LocalMcpServer` for local HTTP MCP processes. A managed server must accept `--port` and expose `POST /shutdown`.

## Release versions

The packages version independently. `SimulacrumAiVersion` sets the main package and all six bundled DLL versions. `StoragePackageVersion` sets the SQLite version; `SimulacrumAiVersion` also controls its minimum AI dependency.

```bash
dotnet pack src/AI/AI.csproj -c Release -o artifacts/pack /p:SimulacrumAiVersion=1.7.2
dotnet pack src/Storage/Sqlite/Sqlite.csproj -c Release -o artifacts/pack /p:StoragePackageVersion=1.3.4 /p:SimulacrumAiVersion=1.7.2
```

Pass the same properties to separate restore/build/test/pack commands, especially with `pack --no-build`. A pack-only `PackageVersion` override cannot update compiled DLL metadata. Package `1.7.2-beta.1` has assembly/file versions `1.7.2.0` and informational version `1.7.2-beta.1+<commit>` when source-control information is available. Without release properties, versions default to `1.0.0`.

Publish workflows validate packaged DLL versions and the checkout commit. Both packages include the seven user guides in `docs/`, including embeddings and reranking; the main package uses the root README, and SQLite uses `docs/storage-sqlite.md` as its NuGet README. The local reranker implementation plan and validation record are repository-only documents.

The Markdown backup release requires both packages built from the same source: AI **1.6.0** contains the four required `IConversationStore` members and codec, and SQLite **1.4.0** targets that AI release as its minimum dependency. Publish AI first, then SQLite with `/p:SimulacrumAiVersion=1.6.0` (the SQLite project default). Custom stores must implement `ExportStoreAsync`, `ImportStoreAsync`, `ExportConversationAsync`, and `ImportConversationAsync`; forwarding wrappers must delegate them. No database migration is required. Chatterbox adoption follows publication. See [backup APIs and boundaries](storage-sqlite.md#markdown-backup-and-restore).

## Building and testing

From the repository root:

```bash
dotnet restore Simulacrum.Tests.slnx
dotnet build Simulacrum.Tests.slnx -c Release --no-restore
dotnet test Simulacrum.Tests.slnx -c Release --no-build --no-restore
```

The **Verify** pull-request workflow runs the Core, AI, Chat, and SQLite suites with NuGet caching. These suites run offline after restore, including journal crash/restart checks. `Simulacrum.Tests.slnx` builds only these suites and their dependencies; `Simulacrum.slnx` also includes LLama and integration tests. [LLama tests](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md) document model-free tests, native fixtures, and package acceptance. [Live integration tests](https://github.com/worndown/simulacrum/blob/master/tests/Integration.Tests/README.md) document cloud/native prerequisites and filters.

Tests load the nearest `.env` above their output directory, or an existing file selected by `SIMULACRUM_TEST_ENV_FILE`. File entries overwrite process environment values, including empty values; omit entries that should retain existing values.

Run package verification scripts from the repository root using PowerShell 7 (`pwsh`). The OpenAI Responses check requires PowerShell 7.3 or later for its hashing APIs:

```powershell
pwsh -NoProfile -File ./scripts/Test-OpenAIResponsesPackage.ps1 -PackagePath "artifacts/pack/Simulacrum.AI.1.7.2.nupkg"
```

- [Test-Package.ps1](https://github.com/worndown/simulacrum/blob/master/scripts/Test-Package.ps1): main package assemblies, symbols, documentation, and dependencies
- [Test-StorageSqlitePackage.ps1](https://github.com/worndown/simulacrum/blob/master/scripts/Test-StorageSqlitePackage.ps1): SQLite layout, documentation, and dependency boundary
- [Test-OpenAIResponsesPackage.ps1](https://github.com/worndown/simulacrum/blob/master/scripts/Test-OpenAIResponsesPackage.ps1): cloud tool-result payload regressions in a fresh NuGet consumer
- [Test-EmbeddingPackageConsumer.ps1](https://github.com/worndown/simulacrum/blob/master/scripts/Test-EmbeddingPackageConsumer.ps1): embedding and reranking public APIs, legacy defaults, cold/warm metadata-only discovery, execution-option validation, and compilation of the reranking usage example from a fresh unified package
- [Test-JournalPackageConsumer.ps1](https://github.com/worndown/simulacrum/blob/master/scripts/Test-JournalPackageConsumer.ps1): journal APIs and Markdown directory/single-file export/import/reopen round trips, plus the embedding/reranking consumer, run in pull-request verification, both publish workflows, and the manual **Verify journal packages** workflow; creates unique local `acceptance` versions without publishing
