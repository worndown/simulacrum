Extend the `Simulacrum.AI` package and in addition to chat clients add support for cloud and local LLaMA ebmedding generation. Allow for future support of reranker models.

Use `IEmbeddingGenerator<string, Embedding<float>>` from Microsoft.Extensions.AI as interface for embedding generator. The installed LLamaSharp version already implements that interface. Its configuration includes pooling, attention, and batch settings, so a typed LLaMA options object looks appropriate. GGUF discovery currently discards embedding-width and pooling metadata; it also treats any architecture with a context length as a text model. Those discovery rules will need attention.

Keep `IAIProvider` as the entry point and add a specialized embedding model interface.

Preserve compatibility with additive API changes and stubs for **OpenAI**, **Google**, and **LLaMA** embedding generators. `SupportedModels` remains chat-only.

The proposed provider additions are:

```csharp
IReadOnlyList<IEmbeddingModelInfo> SupportedEmbeddingModels { get; }

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(string modelId);

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(IEmbeddingModelInfo modelInfo);

IEmbeddingGenerator<string, Embedding<float>>
    GetEmbeddingGenerator(
        IEmbeddingModelInfo modelInfo,
        LLamaEmbeddingOptions options);
```

The string overload uses the cloud model’s request identifier, rather than its display name. The metadata overload works across providers. LLaMA uses the discovered model’s existing file-path metadata; its options overload handles execution configuration.

Every new interface member should have a default implementation: an empty embedding catalog or `NotSupportedException`. This preserves third-party provider implementations. OpenAI, Google, and LLaMA would explicitly override the relevant methods with `NotImplementedException` stubs.

For model information, I propose:

```csharp
[Flags]
public enum ModelOperations
{
    None = 0,
    Chat = 1,
    Embeddings = 2,
    Reranking = 4
}

// Addition to IModelInfo:
ModelOperations Operations => ModelOperations.Chat;

public interface IEmbeddingModelInfo : IModelInfo
{
    int DefaultDimensions { get; }
    bool SupportsDimensionReduction { get; }
}
```

`ModelOperations` describes what a model does; `Features` continues describing capabilities such as function calling. Flags accommodate models supporting several operations. A future `IRerankingModelInfo` can expose ranking-specific metadata through the same shared contract.

Add an `EmbeddingModelInfo` implementation alongside the existing sealed `ModelInfo`. That preserves the current constructor and its validation. For embedding models, `MaxTokens` would be documented as `0`, reasoning would be `None`, and their output modality should represent vectors through an additive enum value.

Many models produce a fixed size, but OpenAI’s `text-embedding-3` models and newer Google models support reduced output dimensions. `DefaultDimensions` describes their normal output; Microsoft’s existing `EmbeddingGenerationOptions.Dimensions` expresses a requested size. Given your metadata requirement, I recommend requiring a positive known dimension for catalog entries. Cloud creation by identifier can remain independent of catalog completeness.

`LLamaEmbeddingOptions` should expose a small set of typed controls: context size, GPU layer count, batch size, pooling, and normalization. Keep LLamaSharp types inside the implementation. The generator should produce **one vector per input string**; per-token embeddings would require a different contract.

The high-level implementation plan is:

1. **Add contracts and metadata types.** Preserve existing interfaces through default members and leave the current `ModelInfo` constructor unchanged.
2. **Add provider stubs.** Supporting providers throw `NotImplementedException`; other providers throw `NotSupportedException`. Embedding catalogs remain empty in this phase.
3. **Make discovery changes.** OpenAI needs registry metadata; Google should recognize embedding actions; LLaMA must retain embedding and pooling metadata, support explicit overrides, and revise cache validation. Hidden embedding width alone cannot establish whether a GGUF is a retrieval embedding model.
4. **Verify compatibility and document usage.** Build the package and check legacy interface implementations, exception behavior, and embedding metadata invariants.
