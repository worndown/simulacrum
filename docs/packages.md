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

Providers discover models and create clients configured for their hosting service. `IModelProvider.Type` identifies the host; `ModelInfo.Publisher` identifies the model developer. For example, an OpenAI model can be hosted by OpenAI, Azure, or OpenRouter.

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

A compatible host can reuse a protocol client with its base URI, credentials, and an exact request ID. An optional descriptor supplies diagnostics. Set `DEEPSEEK_API_KEY` for this example.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core;

using IChatClient client = new OpenAICompletionsChatClient(
    endpoint: new Uri("https://api.deepseek.com/"),
    apiKey: Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")
        ?? throw new InvalidOperationException("Set DEEPSEEK_API_KEY."),
    modelId: "deepseek-flash",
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
| `Provider.Azure` | `AZURE_OPENAI_API_KEY`, `AZURE_OPENAI_ENDPOINT`; optional `FOUNDRY_PROJECT_ENDPOINT` for discovery | Responses by default; explicit Messages or Chat Completions |
| `Provider.Anthropic` | `ANTHROPIC_API_KEY` | Messages at `https://api.anthropic.com/` |
| `Provider.Google` | `GEMINI_API_KEY` | Gemini `generateContent` |
| `Provider.DeepSeek` | `DEEPSEEK_API_KEY` | Chat Completions at `https://api.deepseek.com/` |
| `Provider.OpenRouter` | `OPENROUTER_API_KEY` | Messages at `https://openrouter.ai/api/v1/messages` |
| `Provider.LLama` | `LLAMA_MODELS_PATH`, or `LLamaProviderOptions` | Local GGUF inference; see [LLama setup](llama.md#setup) |

`ModelProviderFactory.Default.CreateProvider(provider)` reads these variables. For explicit credentials, use `CreateProvider(provider, apiKey, endpoint: ...)`. The factory's endpoint is required for Azure; other providers use default endpoints. Use [direct construction](#direct-client-construction) for another compatible host. Applications must load any `.env` files themselves.

### Cloud provider configuration

Use `CreateProvider(provider, new CloudProviderOptions { ... })` to configure an API key,
base endpoint, optional `ChatProtocol`, and optional `Models` catalog. Omitted credentials
and endpoints use the provider's environment variables and host defaults. Supply an API
base URI with its version path for OpenAI-compatible hosts, a service base URI for
Messages and Google, or a resource base URI for Azure. Keep
inference settings in `ChatOptions` and `EmbeddingGenerationOptions`.

| Host | Default chat protocol | Supported explicit protocols | Embeddings |
| --- | --- | --- | --- |
| OpenAI | Responses | Responses, Chat Completions | OpenAI |
| Anthropic | Messages | Messages | Unsupported |
| Google | `generateContent` | `GenerateContent` | Google |
| DeepSeek | Chat Completions | Chat Completions | Unsupported |
| OpenRouter | Messages | Messages, Responses, Chat Completions | Unsupported |
| Azure | Responses | Responses, Messages, Chat Completions | OpenAI-compatible |

An explicit supported protocol takes precedence. Publisher and advertised protocols are
informational and cannot redirect a request. Unsupported host/protocol combinations throw
`NotSupportedException`; failed requests never switch protocols or probe alternatives.

Cloud callers can use `GetChatClient("model-or-deployment-id")` and, where implemented,
`GetEmbeddingGenerator("model-or-deployment-id")` without discovery or registry membership.
Azure deployments formerly routed by publisher may need an explicit `Messages` or `ChatCompletions` setting.

The descriptor overloads use the same ID-based request path and retain the descriptor for
diagnostics. Capability, limit, reasoning, and dimension metadata cannot change the request.
Cloud reranking is unsupported on both overloads. Local LLaMA requires complete descriptors
and rejects ID-only calls before native initialization.

A supplied `Models` collection is copied when the provider is created. It replaces remote
enumeration on initial load and refresh, including an explicitly empty collection. Changes
to the original list have no effect. Omit `Models` to use the provider's remote discovery;
Azure additionally requires a Foundry project endpoint to list remote deployments.

### Model discovery

`GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)` returns one immutable collection containing chat, embedding, and reranking descriptors. The first call discovers models; later calls return the same cached snapshot, including successful empty results. **Breaking API change:** replace `RefreshModelsAsync` and the three `Supported*Models` properties with this method and recompile custom providers and consumers. Creating a provider or a client from an ID or descriptor does not trigger discovery. A configured cloud catalog replaces discovery, including on refresh.

OpenAI, Google, and local LLaMA populate embedding catalogs and create generators. Local LLaMA discovers rerankers and creates clients for supported Qwen3 rank-head exports; cloud providers discover no reranking descriptors and inherit throwing factory defaults. See the [embeddings guide](embeddings.md) and [reranking guide](reranking.md) for metadata, configuration, and factory behavior.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.OpenAI);
IReadOnlyList<ModelInfo> models = await provider.GetModelsAsync();
ModelInfo[] chatModels = models.Where(model => model.Supports(ModelOperations.Chat) != false).ToArray();
foreach (ModelInfo model in chatModels)
    Console.WriteLine($"{model.Id}: {model.Name}, chat={model.Supports(ModelOperations.Chat)?.ToString() ?? "unknown"}");

int selectedIndex = 0; // Choose by position to preserve distinct records with duplicate IDs.
ModelInfo selected = chatModels[selectedIndex];
using IChatClient client = provider.GetChatClient(selected);
```

`ModelInfo` describes nullable operation capabilities, token limits, modalities, function support, reasoning, and additional properties. `ModelRegistry` supplies optional definitions grouped by publisher, independently of the discovered catalog. `AllModels` collections remain chat-only; OpenAI and Google also have separate `AllEmbeddingModels` collections.

| Provider | Catalog rules |
| --- | --- |
| OpenAI | Calls `/v1/models`; preserves every valid ID in response order, including unknown operation support. Names, ownership, and creation metadata come from the API; no registry enrichment |
| Anthropic | Lists all pages of active models; maps Messages endpoint behavior and supplied capabilities and limits. Missing optional metadata remains unknown; no registry enrichment |
| Google | Lists all pages and removes `models/`; maps `generateContent` and `embedContent` independently, preserving dual-operation records and previews. Missing actions or limits stay unknown; dimensions are not inferred from the registry |
| DeepSeek | Calls `/models`; uses API metadata with no registry fallback. Missing IDs or invalid supplied token limits fail discovery; absent limits remain unknown |
| OpenRouter | Calls `/api/v1/models` with pagination; maps API metadata and excludes `:batch`, `:free`, and IDs starting with `~` |
| Azure | Uses the supplied `CloudProviderOptions.Models` snapshot, otherwise lists all Foundry deployment pages when a project endpoint is configured; without either, only `GetModelsAsync` throws `NotSupportedException` |
| Local LLama | Recursively reads GGUF metadata without loading weights or native libraries; see [local discovery](llama.md#model-discovery) |

`GetChatClient` accepts exact IDs or discovered, registry, or hand-written definitions regardless of cloud catalog membership. Connection settings select the transport, and the ID identifies the target. LLama requires file metadata. Catalog entries describe capabilities, not guaranteed model access or deployment availability.

`ModelInfoEqualityComparer.Instance` compares publisher case-insensitively and request ID ordinally; record equality includes metadata. `ModelInfo` preserves supplied publisher names and exact IDs; `ModelPublishers` supplies common constants and `Unknown`. For OpenRouter, keep the full namespaced request ID, such as `openai/gpt-5.4-mini`.

### Migrating model consumers

Recompile custom providers and consumers for this coordinated breaking release. Replace
`IModelInfo`, `IChatModelInfo`, `IEmbeddingModelInfo`, `IRerankingModelInfo`, and their
concrete subtype implementations with the sealed immutable `ModelInfo` record. Implement
`Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false,
CancellationToken cancellationToken = default)` and `GetChatClient(ModelInfo)` on custom
providers. Optional operation and ID factories retain throwing interface defaults; override
those your provider supports. Replace old `Supported*Models` and `RefreshModelsAsync`
lookups with the unified discovery method.

Replace subtype filters with `model.Supports(ModelOperations.Embeddings) == true` or
`model.Supports(ModelOperations.Reranking) == true`. For chat, `== true` means confirmed;
`!= false` includes unknown candidates. Label unknown support and select the actual record
by position when IDs repeat. One record can advertise several operations; pass it unchanged
to each implemented factory without casts. Local built-in models still require one operation.

Replace descriptor `MaxTokens` with nullable `ModelInfo.MaxOutputTokens`, and set request
budgets explicitly through `ChatOptions.MaxOutputTokens`. Unknown limits, modalities,
reasoning flags, embedding dimensions, and reduction support remain null. Use
`model.Embedding?.DefaultDimensions` and `model.Capabilities.Functions`; neither metadata
nor named registry definitions fill omitted cloud request settings.

Replace legacy model service lookups with optional `client.GetService(typeof(ModelInfo))
as ModelInfo`. ID-only clients may return null; use `ChatClientMetadata.DefaultModelId` or
the response's `ModelId` for request identity. Use `client.CreateSummarizer(options)` from
`Simulacrum.AI.Core.Extensions` instead of requiring an `ISummarizer` service. Supply any
required budget to both ordinary requests and enabled title generation. Cloud defaults leave
reasoning and response format unset. Missing required Messages budgets fail before sending.

LLama rejects ID-only execution. Supply a complete local descriptor with confirmed operation
support, positive context capacity, an existing `Properties["path"]`, and embedding details
where required. Keep local context and profile validation; manual cloud entry cannot bypass it.

### Migrating exception handlers

`SimulacrumException` has been removed. Recompile applications and dependent libraries,
and replace `catch (SimulacrumException)` with handlers for the failures the application
can handle. Custom exceptions derived from the removed type must also choose a new base.
`SimulacrumChatException` now derives directly from `Exception` and retains its constructors,
`Provider`, `ProviderUri`, `ModelId`, and optional `Model`. Catch it for provider-reported
chat failures, premature stream termination, and invalid model-generated tool calls.

Unsupported reasoning settings in model-aware validation and unsupported Chat Completions
response formats now throw `NotSupportedException`. Cloud request validation continues
to validate syntax independently of model capability metadata.

Local projector setup uses the same standard exceptions for chat, embedding, and reranking
factories. A required but absent path or a blank configured path throws `ArgumentException`.
A missing projector file throws `FileNotFoundException`. A loaded projector without vision
support throws `NotSupportedException`. Other native loading failures throw
`InvalidOperationException` with the original error in `InnerException`. The loader's
`FileNotFoundException`, `NotSupportedException`, and `OperationCanceledException` propagate
unchanged. Chat projector setup failures therefore also require updated handlers if the
application previously caught `SimulacrumChatException`. See [projector configuration](llama.md#model-configuration-and-capabilities).

### Chat console sample

Configure a manual cloud ID without discovery:

```powershell
dotnet run --project src/Samples/Chat -- config --provider azure --api-key '<key>' --endpoint 'https://resource.openai.azure.com/' --model 'production-deployment' --chat-protocol messages --max-output-tokens 2048
dotnet run --project src/Samples/Chat -- run --stream --generate-title
```

`--generate-title` enables an auxiliary request after the first successful turn of each
conversation, using the saved budget. Omit it to skip titles. Ordinary cloud turns send only
requested settings. `--chat-protocol` accepts `responses`, `chat-completions`, `messages`,
`generate-content`, or `-` to restore the provider default. Azure defaults to Responses;
deployments formerly routed by publisher may need explicit Messages or Chat Completions.

Omit `--model` for interactive selection after credentials, endpoint, and protocol setup.
The picker shows confirmed and unknown chat candidates and excludes confirmed non-chat
entries. Enter a numbered position or a manual ID even when discovery fails or returns no
candidates; use `manual:<id>` for a numeric ID. Saved IDs, explicit protocols, and selected
metadata reopen without discovery. Enter `list` at the saved model prompt to refresh the
selection. Local selection and validation are described in the [LLama guide](llama.md).

For interactive Azure listing, set `FOUNDRY_PROJECT_ENDPOINT` and run `az login` first.
The sample reads that variable only when listing, while still prompting for the API key,
resource endpoint and protocol for inference. CLI authentication or project access errors
leave manual selection available. Saved settings keep the existing format, and running
an already configured chat never requires discovery or Azure CLI authentication.

### Refreshing catalogs

Call `await provider.GetModelsAsync(refresh: true, cancellationToken: cancellationToken)` to query the provider again or rescan local files. Configured cloud catalogs return their original immutable snapshot on refresh. Each provider instance serializes discovery: concurrent initial calls share the first successful discovery, while every explicit refresh performs its own discovery. Ordinary calls return an existing snapshot immediately, even while a refresh runs. Cancellation is checked before returning cached results.

A successful refresh returns and caches a copied, read-only snapshot, even when discovery returns no models. It preserves discovery order and distinct descriptors with duplicate IDs; each descriptor supporting multiple operations appears once. Previously returned snapshots remain unchanged. Failure or cancellation throws and preserves the current snapshot; a failed first discovery leaves the cache uninitialized so a later call retries. Select embeddings with `model.Supports(ModelOperations.Embeddings) == true` and rerankers with `model.Supports(ModelOperations.Reranking) == true`.

Applications manage persistence, expiration, and offline availability. The SDK ignores existing catalog cache files and leaves them on disk.

### Azure configuration

Azure has independent endpoints and credentials for discovery and inference:

| Configuration | Discovery | Inference |
| --- | --- | --- |
| API key and resource endpoint | `NotSupportedException` | API key, no Azure CLI required |
| Foundry project endpoint only | Azure CLI, no API key required | `InvalidOperationException` when creating a client |
| Both configurations | Azure CLI | API key |
| Explicit `Models`, including empty | Configured snapshot, including refresh | Available with inference credentials |

`Endpoint` is the resource base URI, such as `https://your-resource.openai.azure.com/`.
`FoundryProjectEndpoint` is an absolute HTTPS project URI, such as
`https://your-resource.services.ai.azure.com/api/projects/your-project`. It rejects
resource-only URLs, embedded credentials, query strings and fragments. Never put a
project URI in the inference `Endpoint`.

These examples use explicit options; inference credentials also fall back independently
to `AZURE_OPENAI_API_KEY` and `AZURE_OPENAI_ENDPOINT`.

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI;

Uri projectEndpoint = new("https://your-resource.services.ai.azure.com/api/projects/your-project");
Uri resourceEndpoint = new("https://your-resource.openai.azure.com/");

// Discovery only: install Azure CLI and run az login; no API key is required.
using IModelProvider discovery = ModelProviderFactory.Default.CreateProvider(
    Provider.Azure, new CloudProviderOptions { FoundryProjectEndpoint = projectEndpoint });
IReadOnlyList<ModelInfo> deployments = await discovery.GetModelsAsync();

// Inference only: this never invokes Azure CLI.
using IModelProvider inference = ModelProviderFactory.Default.CreateProvider(
    Provider.Azure, new CloudProviderOptions { ApiKey = "your-azure-api-key", Endpoint = resourceEndpoint });
using IChatClient client = inference.GetChatClient("production-chat");

// Combined: each endpoint retains its own authentication and request routes.
using IModelProvider combined = ModelProviderFactory.Default.CreateProvider(
    Provider.Azure, new CloudProviderOptions
    {
        FoundryProjectEndpoint = projectEndpoint,
        ApiKey = "your-azure-api-key", Endpoint = resourceEndpoint,
        ChatProtocol = ChatProtocol.ChatCompletions
    });

// A configured catalog takes precedence over discovery, even on refresh.
using IModelProvider configured = ModelProviderFactory.Default.CreateProvider(
    Provider.Azure,
    new CloudProviderOptions
    {
        ApiKey = "your-azure-api-key",
        Endpoint = resourceEndpoint,
        Models =
        [
            new ModelInfo("production-chat")
            {
                Capabilities = new() { Chat = true }
            }
        ]
    });
IReadOnlyList<ModelInfo> configuredModels = await configured.GetModelsAsync();
```

Only `CreateProvider(Provider.Azure)` automatically reads `FOUNDRY_PROJECT_ENDPOINT`.
Explicit options must supply `FoundryProjectEndpoint`; the API-key factory overload also
keeps its inference-only behavior. Non-Azure providers reject a project endpoint.
Constructing a discovery-only provider is supported. Creating chat or embedding clients
requires both inference credentials; a project endpoint does not supply them. Azure
configurations without a project endpoint retain construction-time credential validation.

Install [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli), run `az login`
(use `az login --tenant <tenant-id>` when needed), then select the account with
`az account set --subscription <subscription-id>`. See the
[local authentication guidance](https://learn.microsoft.com/en-us/dotnet/azure/sdk/authentication-local-development-dev-accounts).
Your signed-in identity must have permission to read deployments in the project; ask
an administrator to check a suitable Foundry User (formerly Azure AI User) role at the
appropriate scope. See [Foundry access control](https://learn.microsoft.com/azure/foundry/concepts/rbac-foundry).
Only Azure CLI credentials are used for discovery in this release. Authentication starts
with the first remote listing; configured catalogs bypass it entirely.

All deployment pages are returned in service order. `Id` preserves the exact deployment
identifier used in requests; `Name` is the underlying model name, falling back to the ID.
`Publisher` is informational. `Properties` retains `modelVersion`, `connectionName` and
the immutable raw string dictionary `capabilities` when supplied. Typed operation support,
protocols, token limits and reasoning remain unknown. See the
[Foundry SDK guide](https://learn.microsoft.com/en-us/dotnet/api/overview/azure/ai.projects-readme)
and [deployment listing reference](https://learn.microsoft.com/en-us/azure/foundry/reference/rest/deployments-list).

Supply the resource base endpoint, without an API or deployment path. Responses is the
default. Set `CloudProviderOptions.ChatProtocol` explicitly for another supported route:

| Chat protocol | Request path appended to the resource endpoint |
| --- | --- |
| `Responses` | `openai/v1/responses` |
| `Messages` | `anthropic/v1/messages` |
| `ChatCompletions` | `openai/v1/chat/completions` |

The requested ID is sent unchanged as the deployment name. Arbitrary deployment IDs work
with populated, empty, or absent catalogs. Without both a catalog and a project endpoint,
only `GetModelsAsync` throws a descriptive `NotSupportedException`; configured inference
remains available. Discovered metadata never selects the protocol or changes the route.
Embedding requests use `openai/v1/embeddings` regardless of the selected chat protocol.

If discovery cannot find Azure CLI, install it and ensure `az` is on `PATH`. For missing
or expired sign-in, run `az login` again and verify the tenant and selected account.
A 401 indicates rejected authentication; a 403 indicates insufficient project access.
Check the project URI and role assignments with an administrator for a 403. Discovery
errors preserve the underlying SDK exception in `InnerException`, and cancellation
propagates unchanged. Existing API-key inference works without Azure CLI or a login;
this additive feature requires no migration.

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
using Simulacrum.AI.Core;

ChatMessage prompt = await MessageBuilder.CreateUserMessageAsync(
    "What does this spreadsheet show?", [MessageBuilder.CreateFileUri("report.xlsx")]);
```

Choose a model supporting the resulting modality. Local JPEG/PNG/WebP files work across platforms; other image formats use a Windows-only `System.Drawing` conversion. LLama processes supplied images separately through SkiaSharp; see [attachments](llama.md#attachments-and-pdfs).

The package also includes `GoogleSearchTool` for Google Custom Search and page extraction, and `LocalMcpServer` for local HTTP MCP processes. A managed server must accept `--port` and expose `POST /shutdown`.

## Release versions

The packages version independently. `SimulacrumAiVersion` sets the main package and all six bundled DLL versions. `StoragePackageVersion` sets the SQLite version; `SimulacrumAiVersion` also controls its minimum AI dependency.

```bash
dotnet pack src/AI/AI.csproj -c Release -o artifacts/pack /p:SimulacrumAiVersion=1.7.2 /p:ContinuousIntegrationBuild=true
dotnet pack src/Storage/Sqlite/Sqlite.csproj -c Release -o artifacts/pack /p:StoragePackageVersion=1.4.1 /p:SimulacrumAiVersion=1.7.2 /p:ContinuousIntegrationBuild=true
```

Pass the same properties to separate restore/build/test/pack commands, especially with `pack --no-build`. A pack-only `PackageVersion` override cannot update compiled DLL metadata. Package `1.7.2-beta.1` has assembly/file versions `1.7.2.0` and informational version `1.7.2-beta.1+<commit>` when source-control information is available. Without release properties, versions default to `1.0.0`.

Both packages include the guides in `docs/`. The main package uses `README.md` as its NuGet README. SQLite uses [its storage guide](storage-sqlite.md). The SQLite project defaults to **1.7.0** as its minimum AI dependency. That exact AI version must be available on NuGet before a SQLite-only release can pass consumer verification.

## Building and testing

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and run the full source build from the repository root.

```powershell
dotnet restore Simulacrum.slnx
dotnet build Simulacrum.slnx -c Release --no-restore
```

The **Verify** workflow runs these offline test commands on Windows. Restore accesses NuGet. Test execution requires no credentials, model files, or GPU.

```powershell
dotnet restore Simulacrum.Tests.slnx
dotnet build Simulacrum.Tests.slnx -c Release --no-restore
dotnet test Simulacrum.Tests.slnx -c Release --no-build --no-restore
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=Unit"
dotnet restore tests/LLama.Tests/LLama.Tests.csproj
dotnet build tests/LLama.Tests/LLama.Tests.csproj -c Release --no-restore
dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --settings tests/LLama.Tests/offline.runsettings
```

For explicit cloud and native filters, see the [integration tests](https://github.com/worndown/simulacrum/blob/master/tests/Integration.Tests/README.md) and [LLama tests](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md). The integration test host loads credentials from the nearest `.env` above its output directory or the existing file selected with `SIMULACRUM_TEST_ENV_FILE`. Entries in that file overwrite process values, including empty entries.

## Verifying packages

Use Windows x64, the .NET 10 SDK, PowerShell 7.3 or later, and access to NuGet. The runner builds and tests a uniquely versioned local AI/SQLite pair from a clean checkout.

```powershell
./scripts/Test-PackageConsumers.ps1
```

The runner validates the package and symbol layouts, checks Windows x64 publishing and transitive native assets, compiles the shipped primary examples, and tests embedding, reranking, source provider defaults, journal, and Markdown backup APIs. A minimal provider is recompiled against the fresh package to check the source contract. Mocked OpenAI Responses, Chat Completions, Anthropic, and Google tool-result tests verify the loaded client DLL against the SHA-256 of the packed DLL. Each run uses fresh consumer projects and a private restore cache.

Supply the exact packages and their adjacent `.snupkg` files to qualify release artifacts. An AI-only path qualifies AI consumers. A SQLite-only path qualifies the journal and backup consumer with the exact AI minimum from the SQLite package, restored from NuGet. A supplied pair must use that same AI version.

```powershell
$ai = './artifacts/pack/Simulacrum.AI.1.7.2.nupkg'
$sqlite = './artifacts/pack/Simulacrum.AI.Storage.Sqlite.1.4.1.nupkg'
./scripts/Test-PackageConsumers.ps1 -AiPackagePath $ai -StoragePackagePath $sqlite -ExpectedCommit (git rev-parse HEAD)
# SQLite-only release built with the default AI minimum
./scripts/Test-PackageConsumers.ps1 -StoragePackagePath ./artifacts/pack/Simulacrum.AI.Storage.Sqlite.1.4.1.nupkg -ExpectedCommit (git rev-parse HEAD)
```

Use Python 3 for the publication scan. It checks the selected Git tree, including binary fixtures, and the contents of the packages and symbols for absolute machine paths, recognizable credentials, and local settings files.

```powershell
python scripts/Test-PublicationPrivacy.py --commit HEAD $ai $sqlite
```

The publish workflows run the offline suite, check the exact release artifact, and scan it and the publication commit before logging in to NuGet. The AI workflow builds a companion SQLite package for the journal check and keeps it out of the upload and publish directory.

Only native inference needs a model directory. To opt in, provide the pinned Qwen3.5-4B GGUF and projector together on a Windows x64 machine with a compatible CUDA 13 driver and GPU. The [native fixture guide](https://github.com/worndown/simulacrum/blob/master/tests/LLama.Tests/README.md#native-tests) lists revisions and download commands.

```powershell
./scripts/Test-PackageConsumers.ps1 -ModelsDirectory './models/qwen3.5-4b'
```
