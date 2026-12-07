# Fix embedding generation correctness and acceptance checks

## Summary

Address all four findings by enforcing a token limit for local embedding inputs, rejecting unsupported OpenAI dimension requests, replacing stale cloud factory tests, and repairing the package consumer.

Success means the existing offline suites and package acceptance checks pass, the two behavior bugs have regression coverage, and a complete encoder GGUF passes the native regression.

## Implementation

### 1. Reject local inputs that exceed one batch

Update [LlamaEmbeddingGenerator.cs](../../src/Clients/LLama/LlamaEmbeddingGenerator.cs).

- Retain the current execution defaults: model context length, independently resolved 512-token batch and micro-batch sizes, and the requirement that both resolved batch sizes match.
- Store the configured context limit, resolved batch size, and a token-counting delegate when constructing the generator.
- Count tokens through the loaded weights using `weights.Tokenize(value, true, true, parameters.Encoding).Length`. This matches LLamaSharp’s embedding tokenization, including special tokens, without creating another context.
- Apply the input limit to **every local embedding request**, including explicitly causal decoder models using Last pooling:
  `maximum input tokens = min(configured ContextSize, resolved BatchSize)`.
- Perform token counting and validation inside the existing semaphore-protected operation, immediately before calling the embedding delegate for each input. Check cancellation before tokenization.
- Check context overflow first. Throw `ArgumentException` with parameter name `values`, the input index, actual token count, and configured context limit. Preserve the phrase “longer than the context window” used by the existing native test.
- Otherwise, reject batch overflow with `ArgumentException`, identifying the input index, token count, and batch limit. Explain that callers can increase `BatchSize` and `MicroBatchSize` together, subject to the configured context limit.
- Reject the offending input before invoking LLamaSharp embedding generation. Continue processing inputs in their existing order; if a later input fails, the request throws and returns no partial result.
- Keep permit release in `finally`, covering token validation failures as well as embedding failures.
- Extend the existing internal delegate-based test constructor to accept a token counter and explicit context/batch limits. Update existing injected-backend tests to supply these values, so native and managed tests exercise the same guard.

Document the effective token limit in the public options comments and embedding execution documentation. Include an example showing that a larger context alone does not increase the accepted input length.

### 2. Reject unsupported OpenAI dimension requests

Update option conversion in [OpenAIEmbeddingGenerator.cs](../../src/Clients/OpenAI/Embeddings/OpenAIEmbeddingGenerator.cs).

Use this conversion policy:

| Requested dimensions | Model supports reduction | Behavior |
|---|---|---|
| Unspecified | Either | Omit the SDK dimension parameter |
| Equal to default width | No | Accept and omit the SDK dimension parameter |
| Different from default width | No | Throw `ArgumentException` |
| Positive and at most default width | Yes | Send the requested SDK dimension parameter |
| Greater than default width | Yes | Throw `ArgumentException` |

- Perform conversion before the SDK request, so rejected dimensions produce no HTTP request.
- Use parameter name `options` for dimension validation exceptions. Include the requested width, model ID, and supported width in the message.
- Rely on `EmbeddingGenerationOptions.Dimensions` to enforce positive values; regression tests should exercise reachable adapter behavior.
- Add an internal constructor accepting an `EmbeddingClient`, following the existing OpenAI chat adapter testing pattern. Route both injected and normally constructed clients through the same generation and option-conversion code.
- Construct test SDK clients with `HttpClientPipelineTransport`, the existing `ScriptedHttpHandler`, and `ClientRetryPolicy(0)`.

This policy also fixes Azure embedding generation because Azure uses the same adapter.

### 3. Replace cloud stub expectations with implemented factory tests

Rename `EmbeddingProviderStubTests` to reflect the current provider behavior and split the tests into supported factories, unsupported factories, and argument validation.

- For OpenAI, Google, and Azure, construct generators using appropriate registered embedding metadata. Assert the returned adapter type and that `GetService(typeof(IEmbeddingModelInfo))` returns the supplied descriptor. Dispose each generator.
- Retain coverage showing that factory construction works with an empty embedding catalog. Also test an uncatalogued ID carried by otherwise valid metadata, using the appropriate publisher.
- Record discovery request counts before construction and verify construction adds no discovery requests. Retain the existing refresh/catalog assertions.
- Assert `ArgumentNullException` for null metadata on all three supported factories. Add the missing null guard to OpenAI’s provider factory so this is deliberate validation.
- Retain Google’s publisher-mismatch test with its existing `ArgumentException` behavior.
- For Anthropic, DeepSeek, and OpenRouter, retain immediate `NotSupportedException` assertions, including null metadata.
- For all cloud providers, retain `NotSupportedException` for the local-options overload, including invalid or null options. Do not expect local option validation from that overload.
- Remove the helper that maps supported providers to `NotImplementedException`.

Add direct cloud adapter tests alongside the factory tests:

- Use the new OpenAI SDK injection constructor.
- Add an internal Google constructor accepting a `Google.GenAI.Client`, matching the existing Google chat adapter pattern. Reuse `GoogleTestSupport.Factory` for scripted transport.
- The Google adapter owns and disposes its injected client, matching its current ownership behavior. OpenAI test transports remain owned by the test.
- Test request model IDs, input order, requested dimensions, returned vectors, usage mapping, HTTP failure propagation, and cancellation through scripted SDK transports.

### 4. Repair the package acceptance consumer

Update [Program.cs](../../tests/EmbeddingPackageConsumer/Program.cs).

- Replace the string-based legacy delegate with a metadata-based delegate. Retain checks for both default metadata factory overloads throwing `NotSupportedException` on the legacy provider.
- Remove the local string factory call.
- Replace all implemented-provider `NotImplementedException` assertions with checks of current validation behavior.
- Make the normal execution-options example valid by setting both batch sizes to 512. Exercise unequal batch sizes separately as an explicit invalid-options case.
- Bind both local factory overloads through metadata-based delegates to verify their public signatures.
- Exercise the default local overload with a valid descriptor that intentionally omits path metadata, expecting `InvalidOperationException`.
- Exercise the options overload using discovered metadata and invalid settings that fail before native initialization: zero context size produces `ArgumentOutOfRangeException`; unequal batch sizes and `Normalize = false` produce `NotSupportedException`.
- Do not construct a generator with valid execution settings against the metadata-only GGUF fixtures. Those files lack native-loadable weights.
- Preserve registry checks, discovery classification, sidecar precedence, and cold/warm cache equivalence.
- Update the success message and compatibility documentation to describe two metadata factory overloads and execution validation.

Preserve the frozen compatibility DLL and its recorded hash.

## Regression tests

### Local generation

Add managed tests using injected token counts and an embedding-call recorder:

- Counts below and exactly at the batch limit succeed; one token above it fails without invoking the embedding operation.
- Counts below and exactly at the context limit succeed when the batch is larger; one token above it reports context overflow.
- Default batch sizes still resolve to 512 when context is larger.
- A larger equal batch/micro-batch configuration accepts the previously rejected input.
- Explicit Causal attention and effective Last pooling still obey the chosen universal limit.
- A rejected request releases the semaphore, allowing a subsequent valid request.
- In a multi-input request, the offending input is never embedded.
- Matching requested dimensions succeed; mismatched local dimensions fail before embedding.
- Existing ordering, vector validation, serialization, and queued-cancellation tests remain passing.

Add a native regression using `LLAMA_EMBEDDING_MODEL_PATH` pointing to a complete encoder-only embedding GGUF:

- Use CPU execution, Mean pooling, NonCausal attention, context 256, and equal batch sizes of 64.
- Build an input whose actual tokenizer count is greater than 64 and at most 256.
- Verify generation rejects it for batch overflow, then successfully embeds a short input.
- Repeat with equal batch sizes of 256. Verify the full input succeeds, produces a finite normalized vector of the advertised width, and matches a direct LLamaSharp full-batch reference within `1e-5` per component.
- Retain context-overflow and recovery coverage.
- Use the model tokenizer to establish lengths; do not infer token counts from characters.

### Cloud generation and factories

- Cover every row of the OpenAI dimension policy, including the original Ada/512 failure case.
- Assert invalid dimensions produce zero HTTP requests.
- Verify fixed-width matching requests omit `dimensions`; reduction-capable requests include it.
- Return two distinguishable vectors and verify input/result ordering and usage mapping.
- Verify Google forwards requested dimensions and inputs through its SDK adapter.
- Use scripted HTTP failures and blocked requests to verify exception and cancellation propagation.
- Verify supported construction, unsupported overloads, null metadata, catalog independence, and refresh behavior without cloud credentials.

### Package compatibility

- Compile and execute the freshly copied consumer against a freshly packed package.
- Verify the consumer runs without downloading models or loading its metadata-only fixtures natively.
- Retain legacy source and frozen-binary compatibility checks.

## Validation and acceptance

Implement the guards and dimension conversion first, then repair factory tests and the consumer. Run targeted embedding tests before the broader acceptance checks.

1. Restore and build `Simulacrum.Tests.slnx` and the separate LLaMA test project in Release.
2. Run embedding-related Core tests and LLaMA tests with `offline.runsettings`.
3. Run the full offline solution and full offline LLaMA suite.
4. Run both package acceptance entry points:

   ```powershell
   ./scripts/Test-EmbeddingPackageConsumer.ps1
   ./scripts/Test-JournalPackageConsumer.ps1
   ```

5. Run the native regression with a complete encoder GGUF:

   ```powershell
   dotnet test tests/LLama.Tests/LLama.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~EmbeddingGeneratorNativeTests"
   ```

Acceptance requires zero offline failures, successful fresh-package consumers, and preserved compatibility fixture integrity. Full native verification requires the encoder regression to pass. If the model is unavailable, report that verification as outstanding; a skipped test does not establish native correctness.

The existing Verify workflow already runs the relevant offline suites and package consumer.

## Decisions and compatibility

- Keep the two metadata-based factory overloads; the string overload remains removed.
- Keep the current 512-token SDK batch defaults.
- Apply the single-batch input limit to all local embedding models.
- Add only internal test injection interfaces; public factory signatures remain metadata-based.
- Keep the pinned SDK versions and existing cache formats.
- Native tests use externally supplied weights and do not download models.
- The optional `EmbeddingGeneratorMetadata` improvement is a separate follow-up; this plan addresses the four numbered findings.
