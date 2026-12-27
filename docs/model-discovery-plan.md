# A unified, registry-independent model API

This plan describes one breaking SDK release. The phases are implementation checkpoints. Ship the contracts, providers, clients, samples, guides and consumer updates together.

## Target experience

A cloud caller with credentials can use a new ID on an implemented protocol without waiting for a registry update or calling discovery.

```csharp
using IModelProvider provider =
    ModelProviderFactory.Default.CreateProvider(Provider.OpenAI);

using IChatClient client = provider.GetChatClient("new-model-id");

ChatOptions options = new()
{
    Temperature = 0.4f,
    MaxOutputTokens = 2048
};

ChatResponse response = await client.GetResponseAsync(
    [new ChatMessage(ChatRole.User, "Hello")], options);
```

The provider sends the ID and the two requested inference settings. It leaves other optional settings unset. For a protocol that requires a budget, the caller must supply `ChatOptions.MaxOutputTokens`.

Discovery is optional for cloud execution. One immutable `ModelInfo` describes each catalog entry across chat, embeddings and reranking. LLama still needs a complete descriptor to execute locally.

## Implementation order

| Phase | Depends on | Result needed by later phases |
|---|---|---|
| [1. Unify model metadata](model-discovery/01-model-contract.md) | Existing SDK | One descriptor, nullable capabilities and immutable catalog snapshots |
| [2. Preserve local LLama execution](model-discovery/02-local-execution.md) | 1 | Local validation and native verification isolated from cloud behavior |
| [3. Build cloud requests from caller options](model-discovery/03-cloud-requests.md) | 1, 2 | Adapters that work with an ID alone and preserve omitted options |
| [4. Connect provider factories and protocol routing](model-discovery/04-provider-factories.md) | 1–3 | Public ID and descriptor paths, explicit transport selection and configured catalogs |
| [5. Discover cloud models without the registry](model-discovery/05-cloud-discovery.md) | 1, 4 | Provider-specific mappings and tested refresh behavior |
| [6. Migrate the chat sample and SDK consumers](model-discovery/06-consumer-migration.md) | 1–5 | Working pickers, manual IDs, examples and migration guidance |
| [7. Verify the coordinated release](model-discovery/07-release-verification.md) | 1–6 | Passing offline suites and fresh package consumers |

Each phase owns its acceptance checklist. Update affected callers and tests when a signature changes so later phases can build on the result. Phase 7 verifies the integrated SDK.

## Decisions that connect the phases

- **Discovery and selection.** Use only provider evidence, local analysis or an explicitly configured catalog. Unknown support stays visible. Callers may still select named `ModelRegistry` definitions explicitly.
- **Cloud execution.** The requested operation selects the factory. Connection settings select the transport. The ID identifies the target. Caller options supply inference settings. A descriptor can add diagnostics without changing the request.
- **Failure handling.** Missing adapters raise `NotSupportedException`. Invalid or unrepresentable options fail before sending. The service decides model-specific support. Local validation runs before native initialization.
- **Scope.** Remote Azure enumeration, external metadata services, automatic protocol fallback and new execution adapters are outside this release. A new protocol or operation without an adapter still needs SDK work.
