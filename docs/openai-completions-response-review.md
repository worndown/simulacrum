# Document the OpenAI Completions response review

## Deliverable

Create `docs/openai-completions-response-review.md` with the findings below, source references, reproduction evidence, and risk assessments. The review is complete.

Record the reviewed versions:

- Simulacrum: `34005f611313a455738e97a70d0c87318f101c60`.
- OpenAI SDK: **2.15.0**, commit `df2ac26b0f466aa022d5418833cdf70d86cfd40a`.
- SDK sources: `D:\Repos\openai-dotnet`.

This is a documentation change only, with no public API or implementation changes.

## Confirmed findings

### 1. Streaming refusal text disappears

**Conditions and evidence:** The model returns refusal fragments in `delta.refusal`, potentially with null ordinary content and `finish_reason: "stop"`. The SDK exposes these through `StreamingChatCompletionUpdate.RefusalUpdate`; the client never reads that property.

A local fixture streaming `"Cannot "` followed by `"assist."` returned an empty response marked `Stop`, with usage preserved. Non-streaming already converts message-level refusals into `ErrorContent` with error code `Refusal`.

**Impact:** Callers receive no explanation for an empty response. Streaming conversation history also loses the refusal.

**Closure plan:** Accumulate refusal fragments without modifying their text and emit one refusal `ErrorContent`, matching the existing non-streaming representation and replay handling. Preserve accompanying text and completion metadata.

**Worth the effort:** **Yes.** Refusals are an established response variant, demonstrated by the SDK’s recorded streaming-refusal test. The correction is small.

### 2. Content filtering throws instead of returning completion information

**Conditions and evidence:** A streaming choice ends with `finish_reason: "content_filter"`. The SDK recognizes this ordinary finish reason, but the client throws `NotImplementedException` at line 293.

A fixture delivered `"partial"` before throwing. No terminal finish reason or usage reached the caller. The non-streaming path already maps this outcome to `ChatFinishReason.ContentFilter`.

**Impact:** A supported generation outcome appears as an implementation failure. Callers lose completion metadata, and conversation streaming rolls back the turn.

**Closure plan:** Return `ContentFilter` through the existing finish-reason mapping, retain already-delivered content, and continue consuming the stream to receive final usage or subsequent transport failures.

**Worth the effort:** **Yes.** Small effort restores consistency between streaming and non-streaming behavior.

### 3. Forced tool calls disappear when generation ends with `stop`

**Conditions and evidence:** The caller requires a specific function through `RequiredChatToolMode`. Request conversion supports this mode.

The SDK’s `ChatFinishReason` documentation explicitly states that a forced tool call can end with `Stop`. However, the client builds and publishes streamed calls only inside its `ToolCalls` finish-reason branch.

A fixture containing a complete `lookup` call with `{}` arguments and a final `stop` returned no calls. The same fragments ending with `tool_calls` returned the call correctly.

**Impact:** The streaming caller cannot execute or replay the requested function. Non-streaming preserves calls independently of the finish reason.

**Closure plan:** Finalize accumulated calls for successful terminal outcomes that permit them, including `Stop`. Preserve the provider’s finish reason independently of the returned function-call content. Apply the argument handling described below.

**Worth the effort:** **Yes, high priority for forced-tool usage.** This is explicitly documented SDK behavior affecting an existing client capability.

### 4. Unusable function arguments can discard the response

**Conditions and evidence:** The model supplies malformed arguments. The SDK explicitly warns that generated function arguments may contain invalid JSON.

Two failures were reproduced:

- Non-streaming arguments ending with `{"query":"Pa` threw `JsonReaderException`, even when the response included text, usage, and `finish_reason: "length"`.
- Streaming with the same arguments and `finish_reason: "tool_calls"` threw during final call conversion. Empty-only argument fragments instead caused `KeyNotFoundException`: the builder creates argument state only for nonempty fragments, then indexes it unconditionally.

The streaming `length` branch does **not** parse buffered calls, so it does not produce the same JSON exception.

**Impact:** One unusable call can prevent callers from receiving the response’s other content and completion information.

**Closure plan:** Finalize calls individually and handle unusable argument data without discarding the response. Preserve exact arguments and call metadata as non-executable diagnostics. Handle empty fragment state explicitly; avoid replacing malformed or truncated arguments with fabricated executable arguments. Retain ordinary `{}` calls.

**Worth the effort:** **Yes.** Moderate effort addresses a documented model-output limitation. Diagnostic handling must also prevent accidental execution of unusable calls.

### 5. Non-streaming text normalization changes output and invalidates citation spans

**Conditions and evidence:** Response text contains meaningful leading or trailing whitespace. `ToAIContent` calls `Trim()` at line 947, while citation conversion retains the original indices.

A fixture containing `"  answer  "` and citation span `[2,8)` returned `"answer"` with the unchanged span. Its end index now exceeds the returned text’s length.

**Impact:** Formatting-sensitive output changes, and citations can highlight incorrect locations. Streaming preserves the original text, producing inconsistent results between the two paths. Non-streaming native content retains the original text, so displayed content and native replay can also differ.

**Closure plan:** Preserve response text exactly and keep citation indices associated with that unchanged text. Leave presentation formatting to callers.

**Worth the effort:** **Yes.** A small correction preserves output fidelity and prevents citation-coordinate errors.

### 6. Premature stream termination is accepted as successful enumeration

**Conditions and evidence:** The HTTP response body ends normally before any choice supplies a finish reason. The SDK’s SSE enumerator returns normally on source exhaustion; it does not require a finish-bearing chunk.

The client then emits its final update unconditionally. A fixture ending after `"partial"` returned normally with null finish reason and usage.

`Conversation.CompleteStreamingAsync` treats normal enumeration as success and appends the partial response to history.

**Impact:** Interrupted generation can silently enter completed conversation history.

**Closure plan:** Track receipt of a finish-bearing choice. On normal source exhaustion without one, throw the existing `SimulacrumChatException` before emitting the synthetic final update. Preserve updates already delivered. Keep cancellation and intentional early disposal distinct, and continue consuming valid streams for final usage.

The typed SDK consumes `[DONE]` internally, so a finish-bearing choice is the available adapter-level completion signal.

**Worth the effort:** **Yes.** A small lifecycle guard prevents incomplete output from being persisted as successful. Production frequency is unknown.

## Coverage and boundaries

Document behavior that already works, including ordinary text streaming, interleaved argument accumulation by tool index, message-level non-streaming refusals, and usage-only terminal chunks with empty `choices`. No missing `include_usage` request setting exists: the SDK supplies it automatically.

Separate these limits from the six current findings:

- **Deprecated function calls:** The SDK exposes `FunctionCall` and `FunctionCallUpdate`. Non-streaming ignores the former; streaming throws on the legacy finish reason. Current request conversion uses modern tools. Recommend deferring legacy request, response, and replay support unless a supported host requires it.
- **Refusal content arrays:** SDK deserialization accepts refusal parts, which current conversion drops. A fixture confirms the omission, but the review establishes no current host returning this shape. Recommend handling it alongside refusal conversion if compatibility requirements establish its use.
- **Generated audio, multiple choices, and requested log probabilities:** Current options do not enable these capabilities. Treat them as capability boundaries rather than current response defects.
- **Streaming citations and arbitrary error envelopes:** Do not assert unsupported production behavior from synthetic shapes alone. This SDK checkout does not establish a typed streaming-citation contract or a recorded Chat Completions error-envelope example. Ordinary HTTP, parsing, and transport exceptions already propagate.

## Verification and report acceptance

Record the completed verification:

- **42 focused existing tests passed**, with no failures or skips.
- **15 in-memory fixtures** exercised the actual SDK and client, including normal usage delivery and the reported edge cases.
- Fixtures made no live API calls and added no repository files.
- The working tree remained unchanged during the review.

For every finding, include affected client locations and the relevant SDK model, documentation, or transport source. Distinguish reproduced behavior from unknown production frequency. Save the report without implementing fixes or creating speculative findings.
