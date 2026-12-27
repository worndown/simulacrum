# Phase 3 — Build cloud requests from caller options

[Previous phase](02-local-execution.md) · [Plan](../model-discovery-plan.md) · [Next phase](04-provider-factories.md)

**Inputs from phases 1 and 2.** Use the shared descriptor for optional diagnostics. Local execution retains its own validation. Build and test the cloud adapters directly so phase 4 can expose both factory paths without changing how requests are serialized.

## Decouple identity from metadata

Carry the exact model or deployment ID, hosting provider and endpoint independently through [Core](../../src/Core), [clients](../../src/Clients) and exceptions. Remove cloud dependencies on `ReasoningValidation.ValidateModel`, model-specific `ResolveOptions` checks, publisher checks and registry defaults.

An explicitly supplied descriptor can be returned by `GetService(typeof(ModelInfo))`. An ID-only client can return `null`. Keep hosting metadata and the ID available in either case. Make [Summarizer](../../src/Core/Services/Summarizer.cs), [SummaryResponse](../../src/Abstractions/Services/SummaryResponse.cs) and [ConversationService](../../src/AI/Chat/ConversationService.cs) tolerate missing metadata. Use the ID as a display fallback and the existing unknown publisher value when recording usage.

## Serialize only caller settings

Validate option syntax and whether the selected adapter can encode the request. Leave model-specific limits and support checks to the service. Apply the same rules to streaming and non-streaming calls, including SDK-generated defaults.

| Input | Required behavior |
|---|---|
| `ChatOptions.MaxOutputTokens` | Send the supplied budget. Omit the field where allowed. If the selected route requires `max_tokens`, including Anthropic Messages, fail with a clear argument error before sending when absent. Remove the fallback in [AnthropicConverter](../../src/Clients/Anthropic/Messages/AnthropicConverter.cs). |
| Temperature, `TopP` and other optional settings | Omit unspecified fields entirely. Preserve explicit values, including zero when valid. Never substitute JSON `null`, an automatic mode or an injected number for omission. |
| Reasoning, tools and tool choice | Encode explicit settings without capability checks. Include structural fields required by those settings. Audit default tool choice even when tools are supplied. |
| `EmbeddingGenerationOptions.Dimensions` | Send a width only when requested. Accept default-width requests with no dimension metadata. Leave model bounds and reduction support to the service. Returned lengths apply to that response alone. |
| `RerankOptions` | Keep request settings independent of descriptor hints. The current reranker is local. This release adds no cloud reranking adapter. |

For SDK-generated title requests, allow the application to supply the required options through the summarizer. Remove the hard-coded reasoning effort. Phase 6 connects the sample to this path.

Check the budget requirement for each Messages host separately. Where a shared client library forces a field that the selected route allows callers to omit, preserve omission on the wire. Never invent a budget.

Anthropic and Azure Messages require an explicit budget. OpenRouter Messages allows
omission, including when the endpoint identifies the host without a `Provider` value.
Unidentified Messages hosts retain the protocol's required-budget behavior. Raw SDK
parameters preserve omission, and a fixed transport timeout prevents the Anthropic
SDK from deriving a timeout from a missing budget.

Applications can configure title requests through `CreateSummarizer`:

```csharp
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Services;

ISummarizer summarizer = client.CreateSummarizer(new ChatOptions
{
    MaxOutputTokens = 256
});
```

The summarizer snapshots those options and adds its instructions. It supplies no
reasoning effort. ID-only responses retain client metadata and the request ID;
descriptors remain optional diagnostics.

## Acceptance criteria

Use [Core adapter tests](../../tests/Core.Tests) with captured outgoing requests and [conversation tests](../../tests/AI.Tests) with ID-only clients.

- [x] Responses, Chat Completions, Messages and Google `generateContent` tests inspect serialized payloads for both streaming modes. Unset temperature, `TopP`, reasoning, tool choice and optional budgets are absent. Explicit values appear with their required structure.
- [x] A required budget omitted on Anthropic Messages produces an argument error and zero network calls, even with a registry descriptor containing a limit. Supplying the budget sends that exact value.
- [x] For each adapter, changing metadata from unknown to supported to unsupported leaves the same request and validation outcome. Invalid syntax or unrepresentable options fail locally. A simulated service rejection remains observable.
- [x] OpenAI-compatible and Google embedding tests omit unspecified dimensions, send explicit dimensions despite conflicting hints, and return actual vector lengths without changing a catalog.
- [x] An ID-only client succeeds without a descriptor service. A title request with an explicit budget forwards it and leaves unspecified reasoning unset. Error reporting, title generation and usage recording retain the host and ID. A supplied descriptor remains available for diagnostics.

Verified with the Core and AI suites, the guarded LLama offline suite, and the
Release build of `Simulacrum.Tests.slnx`. Request tests capture both streaming modes
and compare ID-only, unknown, supported, and conflicting descriptors. Embedding
tests return different widths on successive calls without updating descriptors.
Local execution retains its explicit validation.
