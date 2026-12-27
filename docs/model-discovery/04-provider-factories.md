# Phase 4 — Connect provider factories and protocol routing

[Previous phase](03-cloud-requests.md) · [Plan](../model-discovery-plan.md) · [Next phase](05-cloud-discovery.md)

**Inputs from phases 1–3.** Expose the local and cloud paths through [IModelProvider](../../src/Abstractions/IModelProvider.cs). Wire configuration through both [IModelProviderFactory](../../src/Abstractions/IModelProviderFactory.cs) and [ModelProviderFactory](../../src/AI/ModelProviderFactory.cs) so callers using `Default` see the new overload.

## Public entry points

```csharp
Task<IReadOnlyList<ModelInfo>> GetModelsAsync(
    bool refresh = false,
    CancellationToken cancellationToken = default);

IChatClient GetChatClient(ModelInfo model);
IChatClient GetChatClient(string modelId);

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(ModelInfo model);

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(string modelId);

IReranker GetReranker(ModelInfo model);
IReranker GetReranker(string modelId);
```

Keep the typed LLama overloads from phase 2. For an implemented cloud operation, send both overloads through the same ID-based adapter path. Only an explicit descriptor supplies extra diagnostics. Never discover, require catalog membership or look up the registry during construction or inference.

An unimplemented operation raises `NotSupportedException` on either overload. Keep optional operations unsupported by default for custom providers. LLama requires a descriptor and rejects the new string overloads.

## Connection and catalog configuration

Retain the existing convenience overloads and credential/environment behavior. Add `CreateProvider(Provider provider, CloudProviderOptions options)` with `ApiKey`, `Endpoint`, optional `ChatProtocol` and optional `Models`. Keep inference settings out of these options.

```csharp
using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(
    Provider.Azure,
    new CloudProviderOptions
    {
        ApiKey = apiKey,
        Endpoint = endpoint,
        Models =
        [
            new ModelInfo("production-chat")
            {
                Capabilities = new() { Chat = true }
            }
        ]
    });

using IChatClient client = provider.GetChatClient("another-deployment");
```

Snapshot a supplied `Models` collection. It replaces remote enumeration even when empty or when refreshing. If omitted, use phase 5 remote discovery where available. Azure has no remote discovery in scope, so an absent catalog makes only `GetModelsAsync` throw a descriptive `NotSupportedException`.

## Routing

| Host | Default chat protocol | Existing embedding adapter |
|---|---|---|
| OpenAI | Responses | OpenAI |
| Anthropic | Messages | None |
| Google | `generateContent` | Google |
| DeepSeek | Chat Completions | None |
| OpenRouter | Messages | None |
| Azure | Responses | OpenAI-compatible |

An explicit supported protocol takes precedence over the host default. Replace [Azure publisher routing](../../src/Providers/Azure/AzureModelProvider.cs) with explicit Messages or Chat Completions selection when needed. Preserve the correct host-specific endpoint paths. Reject unsupported host/protocol combinations clearly. Advertised protocols and publisher can inform the caller's choice only. Never probe alternatives or resubmit through another protocol.

## Acceptance criteria

- [x] [Factory tests](../../tests/Core.Tests) exercise every default route and both Azure overrides, checking adapter, host, request path and exact ID. A conflicting publisher or advertised protocol cannot redirect a request.
- [x] An unregistered ID works without a descriptor. With discovery set to fail, constructing and using either overload makes zero discovery calls and reads no registry. A failed request triggers no protocol switch.
- [x] For each implemented cloud operation, captured requests match for the same ID, options and inputs across both overloads, even with conflicting capability, limit, reasoning and dimension metadata.
- [x] A supplied catalog bypasses remote enumeration on initial load and refresh. Mutating the original list has no effect. Azure tests distinguish populated, explicitly empty and absent catalogs. Arbitrary deployment IDs work in all three cases.
- [x] Unsupported operations, including cloud reranking, raise `NotSupportedException`. LLama rejects ID-only calls before native initialization. The minimal custom provider still compiles with default unsupported operations.

Verified with 2,701 Core unit tests, 828 AI tests, 57 chat sample tests, 541 SQLite
storage tests, and 1,212 LLama unit tests (one existing test skipped). Factory
request captures cover streaming and non-streaming calls, default routes, explicit
Azure overrides, configured endpoints, metadata conflicts, and service rejection.
Configured catalogs retain immutable snapshots across refreshes and caller-list
mutations. The minimal custom provider still compiles with default unsupported
ID-only operations.
