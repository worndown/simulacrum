# Phase 2 — Preserve local LLama execution

[Previous phase](01-model-contract.md) · [Plan](../model-discovery-plan.md) · [Next phase](03-cloud-requests.md)

**Input from phase 1.** A valid `ModelInfo` may have unknown limits and capabilities. Keep the stricter requirements for local execution in the [LLama provider](../../src/Providers/LLama) and [LLama clients](../../src/Clients/LLama) before phase 3 relaxes shared client validation.

## Local discovery and execution

Read GGUF metadata and `LLamaProviderOptions` without loading weights or native libraries. Retain the file path, architecture, projector configuration, capability evidence and operation-specific details. Preserve distinct files with identical IDs.

Accept a discovered record or a complete explicitly configured record. Validate the selected operation, required metadata and typed options before loading resources. Keep the existing local overloads.

| Operation | Local requirements |
|---|---|
| Chat | Preserve context-size and GPU-layer overloads, file checks, model-specific option validation and native verification of text, tool and image capabilities where applicable. |
| Embeddings | Require a positive known width, valid pooling and compatible execution settings. Preserve `LLamaEmbeddingOptions` and projector checks. |
| Reranking | Require the local file, context and supported scoring profile. Preserve `LLamaRerankingOptions`, request-level `RerankOptions` and the score kind reported by the runtime. |

After native verification, publish updated chat metadata through the existing refresh gate. Match the file path, preserve unrelated records and operation details, and leave prior snapshots intact. Creating a client from an explicit descriptor before discovery must leave the cache uninitialized.

Phase 4 should reject ID-only local factories with a clear explanation that the caller must supply a descriptor. A local file ID alone cannot establish an execution configuration.

## Acceptance criteria

Use [LLama offline tests](../../tests/LLama.Tests) with GGUF fixtures and fake backends.

- [x] Discovery classifies chat, embedding and reranking files and retains file metadata without initializing native resources.
- [x] Both discovered and complete hand-written records reach the correct backend with the requested context, GPU, pooling or scoring settings.
- [x] Missing required file metadata, unknown embedding width, invalid pooling or an incompatible reranking profile fails with zero native initialization calls.
- [x] Local option validation still rejects incompatible requests after cloud validation is separated. Runtime score kind and verified capabilities remain authoritative.
- [x] Verification updates only the matching chat file, including when two files share an ID. Old snapshots, embedding and reranking entries remain intact. Direct construction does not populate the cache.

Verified with the guarded LLama offline suite, Core tests, and the Release build of
`Simulacrum.Tests.slnx`. Local validation remains explicit in the LLama execution
paths so phase 3 can relax shared cloud validation independently.
