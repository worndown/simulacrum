# Integration tests

Run these commands from the repository root with the .NET 10 SDK.

## Offline scripted tests

```powershell
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=Unit"
```

These tests feed scripted provider responses into the clients and verify metadata
and citation mapping. The Verify workflow runs them without credentials or models.

## Live cloud tests

Set the API keys for the providers selected by the filter. The full cloud run needs
`AZURE_OPENAI_API_KEY` and `AZURE_OPENAI_ENDPOINT`, `OPENAI_API_KEY`,
`ANTHROPIC_API_KEY`, `GEMINI_API_KEY`, `DEEPSEEK_API_KEY`, and
`OPENROUTER_API_KEY`, with access to the model IDs in the selected cases. Azure
chat cases use a deployment named `gpt-5.4-mini`. The tests send billable requests.
The test host loads the nearest `.env` or the existing file selected by
`SIMULACRUM_TEST_ENV_FILE`. File entries overwrite process values, including
empty entries.

```powershell
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=CloudIntegration"
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=CloudIntegration&FullyQualifiedName~DiscoveryTests"
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=CloudIntegration&TestCategory=ConversationIntegration&Name~gpt-6.1-terra"
```

Discovery tests refresh isolated catalogs and report inconclusive results when their
configuration is missing. For Azure discovery, set `FOUNDRY_PROJECT_ENDPOINT` to an HTTPS
project endpoint such as `https://resource.services.ai.azure.com/api/projects/project`,
install Azure CLI, run `az login` and select the correct account with
`az account set --subscription <subscription-id>`. The signed-in identity needs permission
to list project deployments; see [Foundry access control](https://learn.microsoft.com/azure/foundry/concepts/rbac-foundry).
Azure discovery needs no API key, uses a 60-second cancellation timeout, and requires
at least one model deployment. Missing project configuration is inconclusive; configured
authentication, authorization and empty-project failures are surfaced. Run it separately:

```powershell
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "FullyQualifiedName~AzureDiscoveryTests"
```

`AZURE_OPENAI_ENDPOINT` remains the resource base endpoint for API-key inference, independent
of the project URI. Cloud execution fixtures use exact IDs without discovery and need no
Azure CLI installation or login. See [Azure configuration and troubleshooting](../../docs/packages.md#azure-configuration).
Messages scenarios
choose a 4,096-token completion budget, and enabled title generation uses an explicit
1,024-token budget. Client model metadata is optional. The live hosted web search smoke tests
validate citations when the provider returns them.

## Native conversation tests

Native rows require `LLAMA_MODELS_PATH` containing `Llama-3.2-3B-Instruct-bf16.gguf`
and `Qwen3.5-4B-Q4_K_M.gguf`. Use a compatible CUDA 13 driver and enough
GPU memory for full offloading. Lengths and SHA-256 hashes are in the
[fixture manifest](../LLama.Tests/Fixtures/tool-profiles/models.json). See the
[LLama guide](../LLama.Tests/README.md#native-tests) for acquisition and setup.

```powershell
dotnet test tests/Integration.Tests/Integration.Tests.csproj -c Release --filter "TestCategory=NativeIntegration"
```

Model lookup here is case-insensitive. Each case runs serially with an 8,192-token
context, temperature 0, seed 42, and up to 1,024 output tokens. The cases require
function support with the `llama3-json` and `qwen-xml` tool profiles.

## Conversation coverage

Each case uses a temporary SQLite database and reopens it between exchanges. Deterministic in-process tools produce receipt codes that the model must recall alongside the original trip code. Coverage includes automatic completion with journaling off/on, request-level streaming with manual tools, and grouped journaled turns.

Manual exchanges allow at most ten model requests; cooperative deadlines are two minutes
per cloud exchange and ten minutes per native exchange. Cancellation, stream abandonment,
manual abort, and OpenAI auto-naming exercise rollback/evidence and separate summary usage.
Failures print request histories, finish reasons, partial updates, tool traces, usage, history, and journal status.

## Attachment fixtures

The JPEG, PDF, DOCX, and XLSX files in `TestData/` are synthetic test inputs
covered by the repository license. The JPEG contains a red square. The two
documents report a delivery to Seattle, and the spreadsheet lists fruit sales.
