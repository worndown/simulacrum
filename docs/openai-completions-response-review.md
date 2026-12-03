# Document the OpenAI Completions response review

## Deliverable

Create `docs/openai-completions-response-review.md` with the findings below, source references, reproduction evidence, and risk assessments. The review is complete.

Record the reviewed versions:

- Simulacrum: `34005f611313a455738e97a70d0c87318f101c60`.
- OpenAI SDK: **2.15.0**, commit `df2ac26b0f466aa022d5418833cdf70d86cfd40a`.
- SDK sources: `D:\Repos\openai-dotnet`.

The initial review was documentation only, with no public API or implementation changes.
Subsequent changes are recorded in the implementation and verification sections below;
the original findings and reproduction evidence are retained as historical context.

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

**Status:** Closed by the [issue #2 implementation](#issue-2-implementation-and-verification--2026-12-02).

### 3. Forced tool calls disappear when generation ends with `stop`

**Conditions and evidence:** The caller requires a specific function through `RequiredChatToolMode`. Request conversion supports this mode.

The SDK’s `ChatFinishReason` documentation explicitly states that a forced tool call can end with `Stop`. However, the client builds and publishes streamed calls only inside its `ToolCalls` finish-reason branch.

A fixture containing a complete `lookup` call with `{}` arguments and a final `stop` returned no calls. The same fragments ending with `tool_calls` returned the call correctly.

**Impact:** The streaming caller cannot execute or replay the requested function. Non-streaming preserves calls independently of the finish reason.

**Closure plan:** Finalize accumulated calls for successful terminal outcomes that permit them, including `Stop`. Preserve the provider’s finish reason independently of the returned function-call content. Apply the argument handling described below.

**Worth the effort:** **Yes, high priority for forced-tool usage.** This is explicitly documented SDK behavior affecting an existing client capability.

**Status:** Closed by the [issue #3 implementation](#issue-3-implementation-and-verification--2026-12-02).

### 4. Unusable function arguments can discard the response

**Conditions and evidence:** The model supplies malformed arguments. The SDK explicitly warns that generated function arguments may contain invalid JSON.

Two failures were reproduced:

- Non-streaming arguments ending with `{"query":"Pa` threw `JsonReaderException`, even when the response included text, usage, and `finish_reason: "length"`.
- Streaming with the same arguments and `finish_reason: "tool_calls"` threw during final call conversion. Empty-only argument fragments instead caused `KeyNotFoundException`: the builder creates argument state only for nonempty fragments, then indexes it unconditionally.

The streaming `length` branch does **not** parse buffered calls, so it does not produce the same JSON exception.

**Impact:** One unusable call can prevent callers from receiving the response’s other content and completion information.

**Closure plan:** Finalize calls individually and handle unusable argument data without discarding the response. Preserve exact arguments and call metadata as non-executable diagnostics. Handle empty fragment state explicitly; avoid replacing malformed or truncated arguments with fabricated executable arguments. Retain ordinary `{}` calls.

**Worth the effort:** **Yes.** Moderate effort addresses a documented model-output limitation. Diagnostic handling must also prevent accidental execution of unusable calls.

**Status:** Fully closed by the [issue #4 implementation](#issue-4-implementation-and-verification--2026-12-02),
which completes the non-streaming correction alongside the existing
[issue #3 streaming implementation](#issue-3-implementation-and-verification--2026-12-02).

### 5. Non-streaming text normalization changes output and invalidates citation spans

**Conditions and evidence:** Response text contains meaningful leading or trailing whitespace. `ToAIContent` calls `Trim()` at line 947, while citation conversion retains the original indices.

A fixture containing `"  answer  "` and citation span `[2,8)` returned `"answer"` with the unchanged span. Its end index now exceeds the returned text’s length.

**Impact:** Formatting-sensitive output changes, and citations can highlight incorrect locations. Streaming preserves the original text, producing inconsistent results between the two paths. Non-streaming native content retains the original text, so displayed content and native replay can also differ.

**Closure plan:** Preserve response text exactly and keep citation indices associated with that unchanged text. Leave presentation formatting to callers.

**Worth the effort:** **Yes.** A small correction preserves output fidelity and prevents citation-coordinate errors.

**Status:** Closed by the [issue #5 implementation](#issue-5-implementation-and-verification--2026-12-02).

### 6. Premature stream termination is accepted as successful enumeration

**Conditions and evidence:** The HTTP response body ends normally before any choice supplies a finish reason. The SDK’s SSE enumerator returns normally on source exhaustion; it does not require a finish-bearing chunk.

The client then emits its final update unconditionally. A fixture ending after `"partial"` returned normally with null finish reason and usage.

`Conversation.CompleteStreamingAsync` treats normal enumeration as success and appends the partial response to history.

**Impact:** Interrupted generation can silently enter completed conversation history.

**Closure plan:** Track receipt of a finish-bearing choice. On normal source exhaustion without one, throw the existing `SimulacrumChatException` before emitting the synthetic final update. Preserve updates already delivered. Keep cancellation and intentional early disposal distinct, and continue consuming valid streams for final usage.

The typed SDK consumes `[DONE]` internally, so a finish-bearing choice is the available adapter-level completion signal.

**Worth the effort:** **Yes.** A small lifecycle guard prevents incomplete output from being persisted as successful. Production frequency is unknown.

**Status:** Closed by the [issue #6 implementation](#issue-6-implementation-and-verification--2026-12-02).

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

## Issue #2 implementation and verification — 2026-12-02

Streaming `finish_reason: "content_filter"` now returns a supported completion
outcome. In [OpenAICompletionsChatClient.cs](../src/Clients/OpenAI/Completions/OpenAICompletionsChatClient.cs),
the `ContentFilter` branch assigns the result of
`FromOpenAIFinishReason(completionUpdate.FinishReason)` and breaks from the switch.
SDK stream enumeration continues, and the existing final update remains after
successful enumeration. Usage-only chunks with empty `choices` are consumed;
later transport, parsing, and cancellation failures still propagate.

Delivered text, reasoning, genuine refusal content, response ID, model ID,
creation time, and available usage are retained. Filtering adds no synthetic
`ErrorContent`. Buffered tools are not published as executable calls when the
finish reason is `ContentFilter`. Missing usage retains the existing empty
`UsageContent` behavior, with all five token counts unset.

[OpenAICompletionsContentFilterTests.cs](../tests/Core.Tests/Converters/OpenAICompletionsContentFilterTests.cs)
adds **17 cases** covering:

- The reported `"partial"` / filter choice / trailing usage-only reproduction,
  exactly one final update, all five populated token counts, and provider-stream
  disposal. The captured request also verifies `include_usage`.
- No text, text on the finish-bearing chunk, exact whitespace, and missing usage.
  Both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()` retain
  content, finish reason, metadata, and available usage. Equivalent non-streaming
  fixtures verify the existing finish-reason mapping.
- Mixed text, reasoning, and genuine refusal fragments, with complete, truncated,
  or empty buffered tool arguments. No executable calls or filtering errors are
  fabricated.
- A controlled body held open after the filter choice. The final update waits
  for successful exhaustion, then includes trailing usage.
- Transport failure, malformed SSE JSON, cancellation, and early disposal after
  the filter choice. A later text update proves the filter choice was consumed
  before interruption. Already-delivered text survives, applicable exceptions
  propagate, the provider stream is disposed, and no successful final update is
  emitted. Transport failure preserves the original exception instance.

[ConversationCompletionsContentFilterTests.cs](../tests/AI.Tests/Chat/ConversationCompletionsContentFilterTests.cs)
adds **14 cases** covering successful commits with and without text or usage,
streaming and non-streaming follow-up replay, mixed reasoning/refusal/tool content,
delayed commit, and the same four interruption modes. Successful turns retain the
assistant message, `LastTurnResponses`, usage, and timestamp. Interrupted turns
restore prior messages, response and usage references, and timestamp; a recovery
request replays only the prior completed history.

The shared [OpenAICompletionsTestSupport.cs](../tests/Core.Tests/Utilities/OpenAICompletionsTestSupport.cs)
non-streaming `Completion` fixture now accepts an optional finish reason defaulting
to `"stop"`. The existing
[OpenAICompletionsRefusalTests.cs](../tests/Core.Tests/Converters/OpenAICompletionsRefusalTests.cs)
terminal-reason matrix adds one `"content_filter"` case.

All fixtures use the injected SDK client, scripted HTTP handler, in-memory SSE,
and existing controlled stream. No live API calls were made. The OpenAI SDK
remains **2.15.0**. There are no public API changes, dependency upgrades, or
production conversation changes. Other review findings, including premature
stream termination and tool-call finalization, remain separate work.

### Before the production change

The approved-plan baseline reported **45 Core tests and 47 AI tests passed**, with
no failures or skips and an unchanged working tree. After adding the regression
fixtures, the following commands ran against the existing throwing branch:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsContentFilterTests.ReportedReproduction' --verbosity quiet
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsContentFilterTests.ReportedReproduction' --verbosity quiet --logger 'console;verbosity=normal'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletionsContentFilterTests.CompletedFilteredStream' --verbosity quiet --logger 'console;verbosity=normal'
```

The Core reproduction failed on both runs: **0 passed, 1 failed, 0 skipped**.
Detailed output confirmed `System.NotImplementedException: Omitted content due
to a content filter flag.` at the existing branch (line 300). The AI selection,
after compiling the new fixtures, produced **0 passed, 8 failed, 0 skipped** with
the same exception. These failures establish the regression before the fix.

### After the production change

The approved selections ran sequentially:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletions|FullyQualifiedName~ChatClientResponseMappingTests.StreamingCompletions|FullyQualifiedName~StreamingResponseExtensionsTests' --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletions|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --verbosity quiet
git -c core.whitespace=cr-at-eol diff --check
```

Results: **63 Core tests and 61 AI tests passed**, with **0 failures and 0 skips**.
The whitespace check passed with no output. The increases over the approved
baseline are the 17 Core cases, one refusal-matrix case, and 14 AI cases above.
This implementation closes issue #2 and retains the original review evidence.

## Issue #3 implementation and verification — 2026-12-02

Successfully exhausted Chat Completions streams now finalize accumulated function
calls once for both `Stop` and `ToolCalls`, independently of request tool mode.
The provider's finish reason is retained: a forced call ending with `stop`
returns a collectable `FunctionCallContent` and `ChatFinishReason.Stop`.
Call construction was removed from the `ToolCalls` switch branch in
[OpenAICompletionsChatClient.cs](../src/Clients/OpenAI/Completions/OpenAICompletionsChatClient.cs).
Finalization occurs after the SDK enumeration completes, before refusal and usage
content in the existing terminal update. Delivered text and reasoning, response
ID, model ID, creation time, and trailing usage remain intact.

[StreamingToolCallsBuilder.cs](../src/Clients/OpenAI/Completions/StreamingToolCallsBuilder.cs)
now tracks every observed index, including updates without IDs, names, or
arguments. Internal snapshots retain nullable metadata and the exact accumulated
argument bytes in first-observed index order. Missing arguments yield an empty
byte sequence; later non-null ID/name updates retain the prior replacement
behavior. Argument fragments remain bytes until the complete snapshot is built.

The local `FromStreamingToolCall` converter handles each snapshot independently.
Nonblank IDs and names with JSON object arguments produce executable calls with
reconstructed native `ChatToolCall` data in `RawRepresentation`. Explicit `{}`
remains executable. Literal JSON `null` retains null arguments. Existing
`JsonUtil.ExtractArguments` conversion remains unchanged, including `double`
numbers, unboxed strings/booleans/null, and cloned nested objects and arrays.

Empty, absent, whitespace-only, malformed, truncated, and unsupported top-level
arguments become `ErrorContent`. Missing or blank IDs/names also produce
diagnostics. These items use message `Function call could not be finalized.` and
error code `openai_completions_function_call_unusable`. Their additional
properties retain `openai.completions.tool_call_index`,
`openai.completions.call_id`, `openai.completions.function_name`, and
`openai.completions.function_arguments`, including exact argument text and null
metadata. Raw data is a native `ChatToolCall` when its SDK factory permits
construction; otherwise it is the internal snapshot. The SDK factory permits
empty IDs but requires a nonempty function name; diagnostic eligibility still
requires both fields to be nonblank.

One unusable call no longer discards valid siblings or completion information.
Diagnostics survive both aggregation helpers and committed conversation history,
remain outside `StreamingFunctionCallAccumulator`, and are omitted from replay
by the existing assistant content conversion. There are no public signature,
dependency, shared JSON utility, or production conversation changes.

The SDK evidence remains OpenAI **2.15.0**, commit
`df2ac26b0f466aa022d5418833cdf70d86cfd40a`: the forced-call `Stop` contract is
documented in `D:\Repos\openai-dotnet\OpenAI\src\Custom\Chat\ChatFinishReason.cs`
(lines 68–73); argument limitations and factory validation appear in
`D:\Repos\openai-dotnet\OpenAI\src\Custom\Chat\ChatToolCall.cs`
(lines 31–56).

[OpenAICompletionsToolCallTests.cs](../tests/Core.Tests/Converters/OpenAICompletionsToolCallTests.cs)
adds **63 Core cases** covering:

- The forced `lookup` / `{}` / `stop` reproduction and identical `tool_calls`
  control, exactly one call and terminal update, native data, response metadata,
  all five usage counts, stream disposal, and captured forced `tool_choice` and
  `include_usage` settings.
- Fragmented arguments, separate and replacement metadata updates, interleaved
  indexes with late IDs, first-observed ordering, finish-bearing argument
  fragments, repeated terminal choices, missing usage, and no calls. Default,
  auto, and disabled tool modes all retain eligible returned calls.
- Exact Unicode/whitespace and nested argument conversion, literal JSON `null`,
  and builder snapshots split inside a multibyte UTF-8 character. Both response
  aggregation helpers and the function accumulator retain complete calls.
- **34 unusable-call cases** spanning empty-only and absent arguments,
  whitespace, malformed/truncated JSON, array/scalar roots, and missing/blank
  metadata under both eligible finish reasons. Exact diagnostics and their raw
  representations survive aggregation; valid siblings, refusal, and usage
  survive alongside unusable calls.
- Controlled bodies held open after the finish choice, then completed with
  trailing usage. Calls and final updates wait for successful exhaustion.
  Transport failure, malformed SSE JSON, cancellation, and early disposal under
  both finish reasons preserve delivered text/reasoning and dispose the stream
  without publishing successful final updates or calls.
- `Length` and `ContentFilter` boundaries retain content and usage without
  publishing executable buffered calls. Existing refusal tests also pass.

[ConversationCompletionsToolCallTests.cs](../tests/AI.Tests/Chat/ConversationCompletionsToolCallTests.cs)
adds **20 AI cases** covering committed history, `LastTurnResponses`, usage,
timestamps, manually invoking a collected stop-ended call, and streaming and
non-streaming continuations with its correlated result. Malformed, empty, and
metadata-incomplete diagnostics remain in history while replay includes only
valid sibling calls. The tests also cover delayed commit until complete
enumeration and rollback/recovery after all four interruption modes under both
eligible finish reasons.

All fixtures reuse the injected SDK client, scripted HTTP handler, SSE helpers,
and controlled stream, with shared additions in
[OpenAICompletionsTestSupport.cs](../tests/Core.Tests/Utilities/OpenAICompletionsTestSupport.cs).
No live API calls were made.

### Before the production change

The approved baseline reported **78 Core tests and 69 AI tests passed**, with no
failures or skips and an unchanged working tree. Before changing production
code, the new reproductions ran sequentially:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsToolCallTests.ReportedReproduction' --verbosity quiet --logger 'console;verbosity=normal'

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletionsToolCallTests.CompletedStopCall' --verbosity quiet --logger 'console;verbosity=normal'
```

The Core selection produced **1 passed, 1 failed, 0 skipped**. The `tool_calls`
control passed; the forced `stop` case failed with
`InvalidOperationException: Sequence contains no elements` when collecting the
missing call at test line 39. Both conversation continuation cases failed at
their missing-call collection (test line 46): **0 passed, 2 failed, 0 skipped**,
with the same exception. This establishes the regression before implementation.

### After the production change

The initial Core reproduction then passed both cases. During fixture expansion,
six numeric assertions initially expected `Int64` instead of the existing
`Double` argument conversion; only the fixture expectation was corrected. The
expanded conversation selection passed all **20 cases**. The approved final
selections then ran sequentially:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletions|FullyQualifiedName~ChatClientResponseMappingTests.StreamingCompletions|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletions|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationManualModeTests' --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Results: **141 Core tests and 89 AI tests passed**, with **0 failures and 0 skips**.
The whitespace check passed with no output. The increases over the approved
baseline are the 63 Core and 20 AI cases added here.

Issue **#3 is closed**: the reproduced stop-ended call is collectable, manually
executable, retained in conversation history, and replayable with a correlated
tool result. At completion of this implementation, **only the streaming portion
of issue #4 was addressed**; its non-streaming argument-conversion failure was
still open. The [issue #4 implementation below](#issue-4-implementation-and-verification--2026-12-02)
completes that correction. Premature normal EOF
without a finish-bearing choice (issue #6), legacy function calls, and function
schema validation remain separate work. The original review findings above
remain as historical evidence.

## Issue #4 implementation and verification — 2026-12-02

Non-streaming Chat Completions now convert every returned tool call individually
in provider order, including calls with absent or blank metadata. In
[OpenAICompletionsChatClient.cs](../src/Clients/OpenAI/Completions/OpenAICompletionsChatClient.cs),
`GetResponseAsync` supplies each call's zero-based list position and original SDK
`ChatToolCall` to the shared private `FromToolCall` converter.
`FromStreamingToolCall` retains the existing native-call reconstruction and
snapshot fallback, then delegates validation and diagnostic construction to the
same converter.

Nonblank IDs and function names with nonempty JSON object arguments produce
executable `FunctionCallContent`. Explicit `{}` remains executable; literal JSON
`null` retains null arguments. `JsonUtil.ExtractArguments` is unchanged, including
its `double` numbers and cloned nested objects and arrays. Missing buffers and
unsupported JSON roots are guarded explicitly, and `JsonException` is caught
locally during argument conversion.

Absent, empty, whitespace-only, malformed, truncated, array/scalar arguments and
incomplete metadata produce non-executable `ErrorContent` with the established
message `Function call could not be finalized.` and error code
`openai_completions_function_call_unusable`. The four properties remain
`openai.completions.tool_call_index`, `openai.completions.call_id`,
`openai.completions.function_name`, and
`openai.completions.function_arguments`. Argument text is preserved exactly;
absent arguments use an empty diagnostic string while the original native SDK
call retains its null buffer. Both executable and diagnostic non-streaming
content retain the original `ChatToolCall` instance as raw data.

Non-streaming conversion is independent of finish reason: `Stop`, `ToolCalls`,
`Length`, and `ContentFilter` retain valid calls, unusable-call diagnostics,
accompanying content, reasoning, genuine refusal, annotations, response metadata,
and available usage. Missing non-streaming usage remains null. Streaming
`Length` and `ContentFilter` behavior is unchanged, including withholding buffered
executable calls. SDK response-envelope failures and cancellation still propagate.

[OpenAICompletionsNonStreamingToolCallTests.cs](../tests/Core.Tests/Converters/OpenAICompletionsNonStreamingToolCallTests.cs)
adds **94 Core cases** covering:

- The reported `{"query":"Pa` / `length` reproduction with accompanying text
  and usage, with and without a valid sibling, plus an executable `{}` control.
- **72 unusable-call cases** spanning all four finish reasons, absent/empty/
  whitespace-only arguments, malformed/truncated Unicode text, array/scalar
  roots, missing/blank IDs and names, and entirely absent metadata/arguments.
- Missing or null function objects and explicit null metadata; one output per
  returned call, zero-based provider ordering, original native identity, and
  preservation of absent argument buffers.
- Mixed calls under all four finish reasons, exact Unicode/whitespace arguments,
  nested values, literal `null`, valid `{}` siblings, reasoning, genuine refusal,
  citation annotations, response metadata, and all five available usage counts.
- Missing usage with and without calls, malformed JSON response envelopes,
  SDK-incompatible argument field types, HTTP failures, and in-flight request
  cancellation.

[ConversationCompletionsNonStreamingToolCallTests.cs](../tests/AI.Tests/Chat/ConversationCompletionsNonStreamingToolCallTests.cs)
adds **56 AI cases** covering:

- **16 diagnostic-only cases** across manual/automatic mode, all four finish
  reasons, and present/omitted usage. Responses commit without invoking tools and
  retain prior history, diagnostics, `LastTurnResponses`, usage, and timestamps.
- **8 mixed-call cases** across manual/automatic mode and all four finish reasons.
  Only valid siblings execute, their results preserve correlated call IDs, and
  diagnostics remain in the original response and committed history.
- **32 serialization/replay cases** across all four finish reasons, retained or
  deserialized history, streaming or non-streaming continuation, and presence or
  absence of valid siblings. Existing JSON serialization preserves diagnostic
  messages/properties and non-executable types. The function accumulator sees
  only valid calls; outgoing requests retain valid calls and correlated results,
  reasoning, and refusal while omitting unusable calls and diagnostic payloads.

The shared
[OpenAICompletionsTestSupport.cs](../tests/Core.Tests/Utilities/OpenAICompletionsTestSupport.cs)
completion fixture now accepts optional tool calls, reasoning, annotations, and
omitted usage. Diagnostic assertions accept original non-streaming native calls
without changing the existing streaming expectations. Conversation assertions
account for the existing assistant replay cache while checking that diagnostics
retain their original native calls.

All fixtures use the injected SDK client and scripted in-memory HTTP responses;
**no live API calls were made**. OpenAI remains **2.15.0**. There are no public
signature, dependency, shared JSON utility, or production conversation changes.
Existing reasoning-text normalization is preserved. Streaming cutoff diagnostics,
function-schema validation, legacy function calls, and other review findings
remain separate work.

### Before the production change

The approved planning baseline reported **191 Core tests and 96 AI tests passed**,
with no failures or skips and a clean working tree. The initial new fixtures ran
before changing production code:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsNonStreamingToolCallTests' --verbosity quiet --logger 'console;verbosity=normal'
```

Results: **1 passed, 2 failed, 0 skipped**. The `{}` control passed. Both
truncated-argument cases, including the mixed valid/unusable response, threw
`System.Text.Json.JsonReaderException: Expected end of string, but instead reached
end of data.` from `JsonUtil.ExtractArguments` at line 49, called by
`GetResponseAsync` at line 127. This establishes the regression before the fix.

### After the production change

The initial three fixtures passed after extracting the shared converter. Expanded
focused selections passed all **94 Core cases and 56 AI cases**. Fixture
assertions were adjusted to match existing reasoning-text normalization and the
assistant replay cache; those production behaviors were unchanged.

The approved final selections ran sequentially:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletions|FullyQualifiedName~ChatClientResponseMappingTests.StreamingCompletions|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests|FullyQualifiedName~JsonUtilTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletions|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationManualModeTests|FullyQualifiedName~ConversationToolLoopTests' --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Results: **285 Core tests and 152 AI tests passed**, with **0 failures and 0
skips**. The whitespace check passed with no output. These selections retain the
existing streaming finalization, aggregation, accumulator, interruption, cutoff,
manual-mode, rollback, and tool-loop coverage. The increases over the approved
baseline are the 94 Core and 56 AI cases added here.

Issue **#4 is fully closed**. Unusable arguments no longer discard non-streaming
responses or become executable calls; valid siblings and completion information
survive execution, persistence, and replay. The original reproduction evidence
above is retained as historical context.

## Issue #5 implementation and verification — 2026-12-02

Non-streaming ordinary assistant text now remains exactly as supplied by the SDK.
In [OpenAICompletionsChatClient.cs](../src/Clients/OpenAI/Completions/OpenAICompletionsChatClient.cs),
`ToAIContent` constructs `TextContent` directly from `contentPart.Text` instead of
calling `Trim()`. A comment documents why unchanged response text is required for
provider citation coordinates to continue referencing the returned text.

The reported `"  answer  "` response retains all ten characters at
`TextContent.Text`, `ChatMessage.Text`, and `ChatResponse.Text`. Its original
citation span `[2,8)` stays in bounds and selects `"answer"`. Original SDK content
parts and annotations remain in `RawRepresentation`; citation coordinates,
title, URL, ordering, and the existing attachment to the last text part remain
unchanged. Presentation formatting remains the caller's responsibility.

[OpenAICompletionsTextNormalizationTests.cs](../tests/Core.Tests/Converters/OpenAICompletionsTextNormalizationTests.cs)
adds **35 Core cases** covering:

- The reported padded-text reproduction, exact equality at all three text
  surfaces, citation selection, and original native part and annotation identity.
- **14 ordinary-text cases** with leading-only and trailing-only spaces,
  whitespace-only and empty output, tabs, LF/CRLF, indentation, Unicode
  whitespace, emoji, and combining characters.
- **3 multipart cases** preserving each part's text, whitespace, order, and
  aggregate concatenation, plus null content without annotations as a control.
- Multiple citations in provider order, including a span ending at text length,
  with unchanged coordinates, metadata, selections, and native identity. A
  multipart citation control retains the existing attachment to the last part.
- **8 cited completion cases** across `stop`, `tool_calls`, `length`, and
  `content_filter`, with present or omitted usage. Text, citation coordinates,
  native identity, response IDs, model, timestamps, and available usage survive.
- **6 fragmented SSE cases** compared with equivalent non-streaming output
  through both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()`.
  Fragment text, aggregate text, response metadata, and usage retain parity.

[ConversationCompletionsTextNormalizationTests.cs](../tests/AI.Tests/Chat/ConversationCompletionsTextNormalizationTests.cs)
adds **20 AI cases** covering:

- **4 non-streaming commits** across all four finish reasons, retaining exact
  padded text and spans in returned responses, committed history, and
  `LastTurnResponses`, alongside native identity, usage, and timestamps.
- **16 serialization/replay cases** across all four finish reasons, retained or
  deserialized history, and streaming or non-streaming continuations. Existing
  JSON serialization preserves text, citation coordinates and metadata, response
  metadata, and usage. Decoded outgoing assistant content retains exact text.
  A repeated continuation exercises the cached native assistant message, while
  stored citations and original native content/annotation references remain
  intact. Follow-up text also includes whitespace, CRLF, emoji, and a combining
  character.

All fixtures reuse the injected SDK client, scripted in-memory HTTP handler, and
existing completion/SSE helpers. Content-array and null-content fixtures are
constructed locally without changing shared helper signatures. **No live API
calls were made**. OpenAI remains **2.15.0**. There are no public API, dependency,
serializer, shared fixture, or production conversation changes.

### Before the production change

The approved baseline reported **285 Core tests and 152 AI tests passed**, with
no failures or skips and a clean working tree. The new reproduction ran before
changing production code:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsTextNormalizationTests.ReportedReproduction' --verbosity quiet --logger 'console;verbosity=normal'
```

Results: **0 passed, 1 failed, 0 skipped**. `Assert.AreEqual` at test line 29
reported an expected string length of **10** but an actual length of **6**:
expected `"  answer  "`, actual `"answer"`. This establishes the trimming
regression before the fix.

### After the production change

The reported reproduction passed after removing `Trim()`. During fixture
expansion, six streaming cases initially applied the non-streaming message-ID
expectation to aggregate messages. Only those fixture expectations were
corrected; response IDs, model, timestamps, usage, and text parity remain checked,
and production streaming aggregation is unchanged.

Both new focused suites passed: **35 Core cases and 20 AI cases**, with **0
failures and 0 skips**:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsTextNormalizationTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletionsTextNormalizationTests' --verbosity quiet --logger 'console;verbosity=normal'
```

The exact final selections from issue #4's "After the production change" section
then ran sequentially:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletions|FullyQualifiedName~ChatClientResponseMappingTests.StreamingCompletions|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests|FullyQualifiedName~JsonUtilTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletions|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationManualModeTests|FullyQualifiedName~ConversationToolLoopTests' --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Results: **320 Core tests and 172 AI tests passed**, with **0 failures and 0
skips**. The whitespace check passed with no output. The increases over the
approved baseline are the 35 Core and 20 AI cases added here; existing streaming,
accumulator, interruption, cutoff, manual-mode, rollback, tool-loop, and JSON
utility coverage continues to pass.

Issue **#5 is closed**. Ordinary response text and its original citation spans
survive conversion, persistence, serialization, and replay. Existing reasoning
normalization is unchanged. Citation rebasing, clamping, validation, multipart
reassignment, streaming citation support, and the other review findings remain
outside this change. The original findings and reproduction evidence above are
retained as historical context.

## Issue #6 implementation and verification — 2026-12-02

Normal Chat Completions stream exhaustion now requires an SDK update with a
non-null finish reason. In
[OpenAICompletionsChatClient.cs](../src/Clients/OpenAI/Completions/OpenAICompletionsChatClient.cs),
`GetStreamingResponseAsync` initializes `receivedFinishReason` for each enumeration
at line 206 and sets it at line 268. Later null finish reasons cannot clear it.
After SDK enumeration, the guard at line 304 checks cancellation first and then
throws `SimulacrumChatException` with the model, hosting provider, null inner
exception, and exact message:

> OpenAI Chat Completions stream ended before receiving a finish reason.

The guard runs before tool-call finalization, refusal conversion, usage emission,
and the synthetic final update. Already-delivered text and reasoning remain
available to callers. Intentional early disposal skips the guard and releases the
body. SDK enumeration continues after finish evidence to collect trailing usage
and observe subsequent failures. The streaming method documents these behaviors
and cancellation precedence.

The existing rollback in
[Conversation.CompleteStreamingAsync](../src/AI/Chat/Conversation.cs) removes the
attempted turn when enumeration fails. No production Conversation changes were
needed. OpenAI SDK **2.15.0**, public signatures, request settings, finish mappings,
tool eligibility, content ordering, and missing-usage behavior remain unchanged.

The new suites use the existing injected SDK client, scripted HTTP handler, SSE
helpers, and controlled stream. All fixtures are local; **no live API calls were
made**:

- [OpenAICompletionsStreamTerminationTests.cs](../tests/Core.Tests/Converters/OpenAICompletionsStreamTerminationTests.cs)
  covers partial text followed by EOF, empty/role/reasoning/refusal/tool/usage
  streams, unusable calls and mixed buffered content, with and without `[DONE]`.
  It checks exception context, retained updates, body disposal, and absence of a
  synthetic final update. `[DONE]` alone is insufficient; the SDK still ignores
  events after that marker. Finish-bearing streams succeed without the marker.
- The Core suite also verifies `stop`, `tool_calls`, `length`, and `content_filter`
  with present or absent usage, exact content ordering and metadata, and both
  `ToChatResponse` and `ToChatResponseWithRawRepresentation`. Controlled bodies
  demonstrate pending reads before EOF and finalization delayed until trailing
  usage and exhaustion. Cancellation during reads and at EOF, transport/parsing
  failures before or after finish evidence, disposal failures, early break,
  explicit disposal, and alternating repeated enumerations are covered.
- [ConversationCompletionsStreamTerminationTests.cs](../tests/AI.Tests/Chat/ConversationCompletionsStreamTerminationTests.cs)
  covers fresh and populated history with partial, empty, and mixed output. Failure
  preserves prior message identities, `LastTurnResponses`, the usage reference,
  `UpdatedAt`, and delivered updates. Streaming and non-streaming recovery requests
  are inspected to prove they replay only completed history and recovery input.
  Valid finish-bearing streams commit, including empty output and delayed usage;
  interruption, early break, and explicit disposal still roll back.

### Before the production change

The approved baseline was **320 Core tests and 172 AI tests passed**, with no
failures or skips and a clean working tree. Both new reported reproductions ran
before changing production code:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsStreamTerminationTests.ReportedReproduction' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletionsStreamTerminationTests.ReportedReproduction' --verbosity quiet --logger 'console;verbosity=normal'
```

Each run reported **0 passed, 1 failed, 0 skipped**. The Core reproduction expected
`SimulacrumChatException`, but enumeration completed normally. The Conversation
reproduction failed `CollectionAssert.AreEqual` at test line 36 with a different
number of history messages: the incomplete attempted turn had been committed.

### After the production change

The first expanded Core run reported **45 passed, 2 failed, 0 skipped** using the
focused Core command below with `--logger 'console;verbosity=normal'`. Those two
fixtures incorrectly expected reference identity between the body's cancellation
exception and the SDK's propagated cancellation exception. The assertions now
check cancellation propagation and requested cancellation without requiring SDK
exception identity. The first expanded AI run failed compilation because its
fixture accessed the internal `HostingProvider` property; it now checks the
injected client's known `Provider.OpenAI` context. These fixture corrections
required no further production changes.

Both focused suites then passed: **47 Core cases and 40 AI cases**, with **0
failures and 0 skips**, including both reported reproductions:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletionsStreamTerminationTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletionsStreamTerminationTests' --verbosity quiet --logger 'console;verbosity=normal'
```

The approved regression selections and whitespace check ran sequentially:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAICompletions|FullyQualifiedName~ChatClientResponseMappingTests.StreamingCompletions|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests|FullyQualifiedName~JsonUtilTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationCompletions|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationManualModeTests|FullyQualifiedName~ConversationToolLoopTests' --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Results: **367 Core tests and 212 AI tests passed**, with **0 failures and 0
skips**. The whitespace check passed with no output. The increases over the
approved baseline are the 47 Core and 40 AI cases added here. Issue **#6 is
closed**; the original findings and reproduction evidence are retained above.
