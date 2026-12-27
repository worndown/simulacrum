# Phase 1 — Unify model metadata

[Plan](../model-discovery-plan.md) · [Next phase](02-local-execution.md)

**Starting point.** The SDK currently splits model information across interfaces in [Abstractions](../../src/Abstractions) and implementations in [Core](../../src/Core). Change the shared types and their call sites together.

## Public contract

Define the record in the `Abstractions` assembly under `Simulacrum.AI`. This sketch shows the public data shape. Implement validation and immutable copies in the construction and initialization paths, including `with` expressions.

```csharp
public sealed record ModelInfo(string Id)
{
    public string Name { get; init; } = Id;
    public string? Publisher { get; init; }

    public int? ContextLength { get; init; }
    public int? MaxOutputTokens { get; init; }

    public ModelCapabilities Capabilities { get; init; } = new();

    public Modalities? InputModality { get; init; }
    public Modalities? OutputModality { get; init; }

    public ReasoningCapabilities Reasoning { get; init; } = new();

    public EmbeddingModelDetails? Embedding { get; init; }
    public RerankingModelDetails? Reranking { get; init; }

    public IReadOnlyList<ChatProtocol>? SupportedChatProtocols
        { get; init; }

    public IReadOnlyDictionary<string, object>? Properties { get; init; }
}

public sealed record ModelCapabilities
{
    public bool? Chat { get; init; }
    public bool? Embeddings { get; init; }
    public bool? Reranking { get; init; }
    public bool? Functions { get; init; }
}

public sealed record EmbeddingModelDetails
{
    public int? DefaultDimensions { get; init; }
    public bool? SupportsDimensionReduction { get; init; }
}

public sealed record RerankingModelDetails
{
    public RerankScoreKind? ScoreKind { get; init; }
}
```

Keep `Properties` for provider metadata, including local file paths and capability reports. Define `ChatProtocol` here so descriptors and phase 4 configuration use the same vocabulary. Advertised protocols describe a model independently of its operations.

| Field | Contract |
|---|---|
| `Id`, `Name`, `Publisher` | Reject blank IDs. Preserve every character of valid request IDs. Default the display name to the ID. Publisher may be unknown. Google normalizes its resource prefix during discovery only. |
| `ContextLength`, `MaxOutputTokens`, `Embedding.DefaultDimensions` | Require positive values when supplied. Replace `MaxTokens` with `MaxOutputTokens`. Use `null` for missing values and for output budgets on non-generating models. |
| `Capabilities` | For each operation and for functions, `true` confirms support, `false` confirms lack of support and `null` means unknown. No operation implies another. |
| `Embedding`, `Reranking` | Missing details leave capability flags independent. Runtime results determine actual vector lengths and score kinds. |
| `Reasoning` | Make support, disable, minimal and maximum flags nullable. Missing `SupportedEfforts` means unknown. An empty list advertises no enabled efforts. |
| Collections | Snapshot protocols, efforts, property bags and collection-valued metadata into immutable representations. A read-only view of a caller-owned mutable list is insufficient. |

Add `bool? Supports(ModelOperations operation)` for individual operation queries. Use ordinary record equality. Keep `ModelInfoEqualityComparer` for ordinal IDs and case-insensitive publishers, including safe hashing when the publisher is absent.

Callers can annotate a selected model for display or diagnostics without changing its catalog entry or cloud requests.

```csharp
ModelInfo configured = model with
{
    ContextLength = knownContextLength,
    Embedding = new EmbeddingModelDetails
    {
        DefaultDimensions = knownDimensions,
        SupportsDimensionReduction = true
    }
};

Console.WriteLine(configured.ContextLength);
Console.WriteLine(configured.Embedding?.DefaultDimensions);
```

## Migrate the shared types

- Replace `IModelInfo`, `IEmbeddingModelInfo`, `IRerankingModelInfo` and their three concrete implementations. Move function support from `Features.Functions` to `Capabilities.Functions`. Preserve the modality and operation enums.
- Change existing descriptor signatures, including `GetModelsAsync`, to use `ModelInfo`. Update providers, client bases, services, registry definitions, samples, test doubles and the minimal provider fixture in the same pass. Keep named registry entries available.
- Update [ModelCatalogSnapshot](../../src/Core/Utilities/ModelCatalogSnapshot.cs) to accept multi-operation and partial records without subtype checks. Preserve order and distinct entries even for duplicate IDs. Keep the [provider cache](../../src/Core/ModelProvider.cs) per instance.
- Use explicit null handling at each call site. Phases 2 and 3 separate local requirements from cloud behavior. Phase 4 adds the public ID overloads.

## Acceptance criteria

- [x] `dotnet build Simulacrum.Tests.slnx -c Release` succeeds with the new descriptor. The [source contract fixture](../../tests/EmbeddingCompatibilityFixture) implements the revised provider interface without a custom descriptor class.
- [x] [Core tests](../../tests/Core.Tests) cover unknown, supported and unsupported operations independently, including chat plus embeddings on one record and confirmed embeddings with no details.
- [x] Construction and `with` tests reject blank IDs and nonpositive limits or dimensions. Unknown values round-trip as `null`. Empty and absent effort lists remain distinguishable.
- [x] Changing input collections or making a record copy leaves an earlier catalog unchanged. Duplicate IDs and catalog order survive snapshot creation.
- [x] Changing a scalar annotation changes record equality while the identity comparer still matches the same publisher and ID. Null publishers are safe. Named registry definitions compile as `ModelInfo`.
