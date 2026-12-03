# Packages And Setup

## Packages

| Package | Purpose |
| --- | --- |
| `Simulacrum.AI` | Unified `IChatClient` API, model catalogs, message helpers, tools, conversation services, and execution-journal scopes/review contracts; bundles the abstractions, core, clients, providers, and tools assemblies |
| `Simulacrum.AI.Storage.Sqlite` | Optional SQLite + EF Core persistence for conversations and execution-journal evidence |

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

For persisted conversations, register `services.AddSqliteConversations("chats.db")`.
Automatic execution journaling is opt-in via `services.AddToolExecutionJournaling()`;
explicit manual/raw scopes can use the same SQLite facade with automatic mode disabled.
Review and purge never replay tools. See [conversations](conversations.md),
[SQLite storage](storage-sqlite.md), and the [execution-journal guide](tool-execution-journal.md).

## Release Versions

The two packages version independently. `SimulacrumAiVersion` sets the NuGet version and DLL
metadata for all six assemblies bundled in `Simulacrum.AI`. `StoragePackageVersion` sets them
for the SQLite DLL. Its `SimulacrumAiVersion` also supplies the minimum AI package dependency.

For example, package `1.7.2-beta.1` has assembly and file versions `1.7.2.0`, and product
(`InformationalVersion`) version `1.7.2-beta.1+<commit>`. Assembly identity changes on every
release. The SDK appends the Git commit when source-control information is available;
builds without release properties retain the `1.0.0` default.

Pack an AI release locally:

```bash
dotnet pack src/AI/AI.csproj -c Release -o artifacts/pack /p:SimulacrumAiVersion=1.7.2
```

Pack an independently versioned SQLite release targeting that AI version:

```bash
dotnet pack src/Storage/Sqlite/Sqlite.csproj -c Release -o artifacts/pack /p:StoragePackageVersion=1.3.4 /p:SimulacrumAiVersion=1.7.2
```

These commands build before packing. When using separate restore/build/test/pack commands,
pass the same version properties throughout; `pack --no-build` cannot update DLLs compiled
with another version. Use `SimulacrumAiVersion` instead of a pack-only `PackageVersion` override.
The publish workflows derive versions from tags or manual inputs and validate packaged DLL
metadata against the release version and checkout commit before publishing.

## Platform Support

The packages target `net10.0` and are intended to run on Windows, Linux, and macOS.

Most features are cross-platform. When acquiring images with `MessageBuilder`, conversion of non-`JPEG`/`PNG`/`WebP` inputs uses `System.Drawing` and is Windows-only. On Linux and macOS, use those three formats with that helper. The local LLama client processes supplied `DataContent` images separately through SkiaSharp; see its [attachment support](llama.md#attachments-and-pdfs).

For local LLama backend and media requirements, see the [LLama reference](llama.md#setup).

## Providers And Clients

### Providers

A provider's main responsibility is discovering its supported models and exposing them through `IAIProvider.SupportedModels`. Cloud providers use their provider SDK or the internal `RestClient` to retrieve the catalog from the default, provider-specific base URI. Discovery does not use a caller-supplied chat client URI.

Azure and local LLama are exceptions: Azure exposes the bundled registry and requires a resource endpoint for chat, while LLama discovers GGUF metadata in a configured local directory. Neither performs remote model discovery.

`IAIProvider.GetChatClient(model)` also selects the chat protocol and configures credentials and the endpoint for a model hosted by that provider. For example, DeepSeek creates `OpenAICompletionsChatClient`, and OpenRouter creates `AnthropicMessagesChatClient`. `IAIProvider.Type` identifies the host, `IModelInfo.Publisher` identifies the model developer, and the client class identifies the protocol. Models have no `Provider` property; client hosting metadata is available through `ChatClientMetadata`.

### Clients

Chat clients implement request/response and streaming protocols behind `Microsoft.Extensions.AI.IChatClient`. The library implements four cloud chat API families:

| Client | API and SDK | Explicit base URI |
| --- | --- | --- |
| `OpenAIResponsesChatClient` | OpenAI Responses API through the OpenAI SDK | Yes |
| `OpenAICompletionsChatClient` | OpenAI Chat Completions API through the OpenAI SDK | Yes |
| `AnthropicMessagesChatClient` | Anthropic Messages API through the Anthropic SDK | Yes |
| `GoogleInteractionsChatClient` | Gemini `generateContent` and streaming through the Google GenAI SDK | No |

The first three are widely implemented API compatibility protocols. A compatible host can be used by passing its base URI, credentials, and model information directly to the corresponding client, without creating a provider. Compatibility depends on the host supporting that protocol and the requested features, including reasoning, tools, and streaming.

For example, construct a Chat Completions client for DeepSeek directly:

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

Pass an API base URI rather than the full operation URL, with any required provider-specific path. OpenAI's SDK appends `responses` or `chat/completions`; Anthropic's SDK appends `v1/messages`. For OpenRouter Messages, pass `https://openrouter.ai/api/` to reach `https://openrouter.ai/api/v1/messages`. Constructors without an explicit URI use the default OpenAI or Anthropic endpoint. Endpoint-taking constructors accept an optional `Provider? provider` for hosting metadata and service-specific request extensions. When omitted, metadata identifies the service by the endpoint hostname; the model publisher does not select a service protocol.

Despite its name, `GoogleInteractionsChatClient` currently calls Gemini `generateContent`, not Google's Interactions API, and only exposes the default Google endpoint. Local inference is implemented separately by `LLamaChatClient` using LLamaSharp.

New hosts that support an existing protocol can reuse its client immediately. Adding provider support separately supplies model discovery, metadata conversion, and the convenience of provider-configured client creation. Direct construction does not discover models; supply an `IModelInfo` whose ID, capabilities, and limits describe the target host's model.

#### Anthropic streaming content

`AnthropicMessagesChatClient` emits nonempty text and thinking from block-start
events immediately, including whitespace-only content, and then emits subsequent
deltas. Thinking display updates have no protected data or native representation.
At block completion, signed thinking emits a separate reasoning update with empty
display text and the complete original thinking and signature retained for replay.

Collect updates and use `updates.ToChatResponseWithRawRepresentation()` when
retaining streamed responses for follow-up requests. This preserves each
completed signed thinking block once in its original order; `Conversation`
already uses this helper. Both the helper and standard SDK aggregation preserve
visible reasoning. Client-tool input supplied at block start is retained when
fragments are absent or empty, replaced by usable JSON-object fragments, and
reported as a diagnostic error when fragments cannot form a complete JSON object.

#### OpenAI Responses tool results

Both request methods rebuild each `FunctionResultContent` as exactly one
`function_call_output` using its current `CallId` and `Result`. Cached SDK outputs in
`RawRepresentation` are ignored, including outputs restored from older histories.
Conversion does not modify the result, its contents, annotations, exception, metadata,
or raw representation. Function-call and signed/encrypted reasoning SDK replay remains
unchanged.

The string-valued output uses this rendering contract:

| Result | Output string |
| --- | --- |
| `string`, or a single `TextContent` | Original string or `Text`, without extra JSON quoting |
| String-valued `JsonElement` | Decoded string |
| Other defined `JsonElement`, or `JsonDocument` | JSON value text |
| Successful null | Literal JSON text `null`, retaining the call ID |
| Null with an exception | Exception message |
| Nonempty `IEnumerable<AIContent>` containing only text | Texts joined by a newline, preserving order and duplicates |
| Empty `IEnumerable<AIContent>` | Literal JSON text `[]` |
| Other single `AIContent`, or mixed content | Polymorphic JSON using the declared `AIContent` type and `AIJsonUtilities.DefaultOptions` |
| Other supported objects, primitives, dictionaries, or collections | JSON using `AIJsonUtilities.DefaultOptions` |

Content enumerables are materialized once per conversion. Undefined JSON, enumeration
errors, and serialization failures raise a descriptive preparation error before the
request is dispatched. A supplied non-null error result keeps its value; an exception
message supplies the output only when the result is null. The converter preserves
tool-supplied order and duplicates and does not interpret application-specific metadata
such as `chatterbox.structuredResult`.

OpenAI SDK 2.15.0 accepts a string-valued function output. Mixed text/media results
therefore preserve their supported text, media data/URIs, and other content properties
as **JSON text**. This fallback does not provide native image or file input to the
model. Native multimodal function output requires separate SDK/client work.

#### Other cloud tool results

`AnthropicMessagesChatClient` and `OpenAICompletionsChatClient` use the same string
rendering contract above. Anthropic regenerates tool-result blocks before consulting
cached SDK content and retains `is_error`. Chat Completions regenerates canonical tool
messages even when the containing message supplies a cached SDK message. Null errors
keep the exception message, and unsupported values stop dispatch with a preparation
error. Mixed content is polymorphic JSON text in these clients.

`GoogleInteractionsChatClient` regenerates `functionResponse` from the canonical
result. Text-only lists become newline-joined text; successful null and empty results
are explicit JSON `null` and `[]` under `response.result`. Failed results use
`response.error`, retaining a supplied non-null value or the exception message for a
null result. Objects and JSON values remain structured JSON. Supported image, PDF,
and plain-text media still use native `functionResponse.parts`; accompanying non-media
content uses the shared renderer, with text and media each retaining their own order.
Other content uses polymorphic JSON. Content enumerables are consumed once, and
preparation failures stop dispatch before HTTP requests are sent.

## Supported Providers

| Provider enum | Environment variables | Chat API |
| --- | --- | --- |
| `Provider.OpenAI` | `OPENAI_API_KEY` | OpenAI Responses at `https://api.openai.com/v1/`. |
| `Provider.Azure` | `AZURE_OPENAI_API_KEY`, `AZURE_OPENAI_ENDPOINT` | GPT Responses, Claude Messages, or DeepSeek Chat Completions; requires a resource endpoint. |
| `Provider.Anthropic` | `ANTHROPIC_API_KEY` | Anthropic Messages at `https://api.anthropic.com/`. |
| `Provider.Google` | `GEMINI_API_KEY` | Gemini `generateContent` through the Google GenAI SDK. |
| `Provider.DeepSeek` | `DEEPSEEK_API_KEY` | Chat Completions at `https://api.deepseek.com/`. |
| `Provider.OpenRouter` | `OPENROUTER_API_KEY` | Anthropic-compatible Messages at `https://openrouter.ai/api/v1/messages`. |
| `Provider.LLama` | `LLAMA_MODELS_PATH`, or typed `LLamaProviderOptions` | Local GGUF inference through LLamaSharp; see the [LLama reference](llama.md). |

`AIProviderFactory.Default.CreateProvider(provider)` reads the variables above. To supply credentials directly, use `CreateProvider(provider, apiKey)`, adding `endpoint: ...` for Azure. The factory's `endpoint` argument is required for Azure and ignored by other providers, which use their default base URIs. To call a different compatible cloud host, construct a [client directly](#clients). The factory does not support `OPENAI_ENDPOINT`, `DEEPSEEK_BASE_URL`, or auth-token-only Anthropic configuration.

### Model discovery

`SupportedModels` is ready when provider creation returns. Without a usable cache, creation synchronously waits for discovery and propagates initialization failures. This can involve network calls for cloud providers; initialize them outside latency-sensitive request paths.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.OpenAI);
foreach (IModelInfo model in provider.SupportedModels)
{
    Console.WriteLine($"{model.Id}: {model.Name}, context={model.ContextLength}, input={model.InputModality}");
}

IModelInfo selected = provider.SupportedModels.Single(m => m.Id == "gpt-5.4-mini");
using IChatClient client = provider.GetChatClient(selected);
```

`Provider` identifies a hosting service or local execution runtime. `IModelInfo.Publisher` identifies the model developer and is independent of the host. `ModelPublishers` supplies well-known string constants, while custom publisher names are supported. `ModelInfo` trims and lowercases publisher names; unknown developers use `ModelPublishers.Unknown`. Model equality uses case-insensitive publisher and ordinal request ID, independent of capabilities.

`IModelInfo` exposes token limits, modalities, function support (`Features.Functions`), reasoning capabilities, and provider-specific properties. Catalogs apply the following filtering and metadata rules:

| Provider | Discovery and catalog rules |
| --- | --- |
| OpenAI | Calls `/v1/models` and keeps exact IDs present in `ModelRegistry.OpenAI`; the registry supplies capabilities missing from the API. Unknown IDs are omitted. |
| Anthropic | Lists all pages of active models through the SDK. When capabilities are supplied, requires thinking with adaptive support. Exact registry matches fill missing capabilities or token limits; models without enough metadata are omitted. |
| Google | Lists all pages through the SDK, removes the `models/` ID prefix, and excludes preview, embedding, and models without `generateContent` support. Uses API token limits and thinking metadata, with exact registry matches supplying missing information. Models without usable token limits are omitted. |
| DeepSeek | Calls `/models` and uses API IDs, names, positive context/output token limits, modalities, and effort metadata. Missing IDs or token limits fail discovery; no registry fallback is used. |
| OpenRouter | Calls `/api/v1/models`, follows pagination, and maps API limits, modalities, tools, and reasoning metadata. Excludes `:batch`, `:free`, and `~` aliases. |
| Azure | Uses `ModelRegistry.OpenAI.AllModels`; no remote discovery. See [Azure configuration](#azure-configuration). |
| Local LLama | Recursively reads GGUF metadata without loading native libraries or weights, excluding projectors and malformed/unsupported files. See [local discovery and caching](llama.md#model-discovery-and-caching). |

`ModelRegistry` is an optional bundled set of popular model definitions grouped by publisher, separate from a provider's discovered catalog. Discovery retains its existing filtering and registry fallbacks for missing metadata. Services can advertise different limits or supported API features for the same model, so discovered definitions remain capability snapshots for that service. OpenAI and Azure share the same OpenAI registry objects. `GetChatClient` accepts discovered, hand-written, or registry definitions independently of catalog membership. Direct publisher services require their expected publisher; Azure selects a protocol by publisher, OpenRouter accepts arbitrary publishers, and local LLama requires file metadata. A registry entry or cached listing does not guarantee current access or deployment availability. Chat requests still need valid credentials, network access, and support for the chosen model.

### Catalog caching

Catalogs are stored under `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simulacrum.AI", "Models")` (`%LOCALAPPDATA%\Simulacrum.AI\Models` on Windows). Files use `<provider>-<scope-hash>.models.json`; cloud scopes include the endpoint and credentials, so changing either selects a separate cache. Credentials are hashed into the scope, not written as credential fields in the cache.

- A valid cache, including an empty catalog, skips discovery at creation. Cloud caches have no time-based expiry or automatic background refresh, so later instances can restore the catalog offline with the same configuration.
- `await provider.RefreshModelsAsync(cancellationToken)` explicitly enumerates again and replaces the catalog on success. A failed or cancelled refresh leaves the previous catalog and cache intact and propagates the error. Re-read `SupportedModels` after refreshing; previously returned lists are snapshots.
- Missing, unreadable, corrupt, or incompatible cache files trigger discovery. Writes use a temporary file and replacement; storage failures are best effort and do not prevent publishing a successfully enumerated catalog. Cache storage configuration is currently internal, with no public factory option for a custom path or TTL.
- OpenAI, DeepSeek, and OpenRouter retain original response JSON; Anthropic and Google retain SDK model metadata. Cache loading reapplies the current conversion rules. Azure caches registry IDs and resolves them against the current bundled definitions; a changed ID list invalidates that cache.
- Local LLama caches are scoped to the model directory and typed configuration. File/sidecar/projector changes invalidate snapshots when a new provider is created; refreshing an existing provider rescans. See the [LLama guide](llama.md#model-discovery-and-caching).

### Azure configuration

With the API-key credentials used by Simulacrum's Azure provider, there is no `/models` endpoint it can call to discover the resource's models or deployments. Azure management-plane discovery requires separate Microsoft Entra authentication and permissions and is not implemented here. Consequently, `SupportedModels` is the bundled `ModelRegistry.OpenAI.AllModels`, and `RefreshModelsAsync()` reloads that registry locally without contacting Azure.

Set `AZURE_OPENAI_API_KEY` and `AZURE_OPENAI_ENDPOINT`, or pass them explicitly:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IAIProvider provider = AIProviderFactory.Default.CreateProvider(
    Provider.Azure,
    apiKey: "your-azure-api-key",
    endpoint: new Uri("https://your-resource.openai.azure.com/"));
using IChatClient client = provider.GetChatClient(ModelRegistry.OpenAI.Gpt54Mini);
```

Supply the resource's base endpoint, without `/openai/v1/`, `/anthropic/v1/`, or a deployment path. The adapter appends the API path and chooses the client from the model publisher:

| Publisher (case-insensitive) | Client and appended path |
| --- | --- |
| `openai` | OpenAI Responses, `openai/v1/` |
| `anthropic` | Anthropic Messages, `anthropic/v1/` |
| `deepseek` | OpenAI-compatible Chat Completions, `openai/v1/` |

The descriptor's `Id` is sent unchanged as the request's model/deployment name. Deploy the model under the registry ID to use its definition directly. For a different deployment name, create a `ModelInfo` with the underlying developer as its publisher, that deployment name as its ID, and the model's capabilities and limits. Deployment names can be arbitrary; Azure routing uses publisher rather than an ID prefix. Anthropic and DeepSeek registry entries can also be supplied even though Azure's bundled catalog contains OpenAI definitions. The registry does not validate your endpoint, deployments, region, quota, or access.

OpenRouter discovery preserves namespaced request IDs such as `openai/gpt-5.4-mini` and derives publisher from the namespace. To supply a hand-written OpenRouter definition, use its complete request ID. IDs and aliases that differ across services remain distinct model identities.

## Message Building

`MessageBuilder` helps construct `ChatMessage` instances from plain text and attached content.

- Local files are encoded as named `DataContent` parts.
- Remote URLs are fetched and attached as `DataContent` with citation URLs.
- Local `.docx` files are converted to text.
- Local `.xlsx` files are converted into per-sheet CSV payloads (embedded images are not extracted).
- Common image formats are supported, with the Windows-only fallback noted above.

Example:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

ChatMessage localFilePrompt = await MessageBuilder.CreateUserMessageAsync(
    "What does this spreadsheet show?",
    [MessageBuilder.CreateFileUri("report.xlsx")]);
```

Choose a model that accepts the attachment's modality; message construction does not make unsupported inputs available to a provider.

## Tools And MCP

The main package also includes:

- `GoogleSearchTool` for Google Custom Search-backed web search and readable-page extraction
- `LocalMcpServer` for launching and connecting to a local HTTP-based MCP server process

## Repository Layout

```text
src/
  Abstractions/   Shared interfaces and capability types
  AI/             Packaged entry point, conversation services, and DI registration
  Core/           Model registry, message helpers, converters, execution scopes, utilities
  Clients/        Chat protocol implementations and local LLama inference
  Providers/      Provider creation, discovery, and catalog adapters
  Samples/        Interactive Chat console and LLama package acceptance
  Storage/        Optional persistence packages
  Tools/          Optional tools and web-search helpers
tests/
  AI.Tests/             Conversation-service coverage
  Chat.Tests/           Chat console configuration and session coverage
  Core.Tests/           Offline core, client, and cloud-provider coverage
  Integration.Tests/    Live cloud-provider and cloud/native conversation coverage
  JournalCrashHarness/  Child-process journal durability checks
  JournalPackageConsumer/ Fresh packed-package public API checks (outside the solution)
  LLama.Tests/          Offline and native local-provider coverage
  Storage.Sqlite.Tests/ Offline storage coverage
```

## Testing

Offline test suites:

```bash
dotnet test tests/Core.Tests/Core.Tests.csproj
dotnet test tests/AI.Tests/AI.Tests.csproj
dotnet test tests/Chat.Tests/Chat.Tests.csproj
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj
```

Cloud-provider unit tests live under `tests/Core.Tests/Providers/<Provider>/`. They use scripted transports and temporary caches. Shared cache mechanics and Azure registry caching are covered by `ModelCatalogCacheTests`.

Cloud tool-result tests assert the serialized HTTP request in both request
modes without live credentials. Run `./scripts/Test-OpenAIResponsesPackage.ps1
-PackagePath path/to/Simulacrum.AI.VERSION.nupkg` to qualify a produced package in a
fresh consumer and private package cache. It runs the Responses, Anthropic, Google,
and Chat Completions payload regressions against
the NuGet binary, verifies the loaded client assembly's SHA-256, and checks package,
symbols, dependency, and restored native-asset layouts through `Test-Package.ps1`.
The release workflow runs this check against the package it will publish.

`tests/Integration.Tests` includes live cloud chat/discovery tests and cloud/native conversation scenarios over SQLite. Cloud cases need matching credentials; native cases need the pinned GGUF fixtures. Discovery tests for OpenAI, Anthropic, Google, DeepSeek, and OpenRouter explicitly refresh an isolated catalog, check cloud metadata and filtering, and restore the cache offline. Azure uses registry models and has no cloud discovery test. See the [conversation integration guide](../tests/Integration.Tests/README.md) for selecting cloud or native rows and their prerequisites.

The shared test initializer loads the nearest `.env` above the test output directory, or an existing file selected by `SIMULACRUM_TEST_ENV_FILE`. Its entries overwrite process environment values, including empty values. Omit or comment out entries that should retain their existing environment values. Application provider construction does not load `.env` files itself.

Run only live discovery tests with:

```bash
dotnet test tests/Integration.Tests/Integration.Tests.csproj --filter "FullyQualifiedName~DiscoveryTests"
```

Discovery tests report an inconclusive result when their provider's API key is missing.

The [LLama test guide](../tests/LLama.Tests/README.md) contains offline/native test
commands, fixture setup and provenance, and fresh-package acceptance instructions.

Run `./scripts/Test-ToolExecutionJournal.ps1` for the offline journal failure matrix,
forced process exit/restart checks, and packed-package consumer verification. The script
builds the solution, runs the Core, AI, SQLite, and Chat suites, checks all 51 mapped
verification cases, and validates both package layouts and dependency boundaries.
NuGet restore may fetch dependencies; test execution needs no cloud credentials or GGUF models.
