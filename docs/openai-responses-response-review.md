# Document the OpenAI Responses client review

## Summary

The review is complete and all eight findings are closed. This document records
the original findings and closure plans, followed by implementation and verification
records for issues #1–#3 and #5–#8 and a
[separate issue #4 record](openai-responses-citations-implementation.md).
The historical review evidence is preserved below.

Both repositories use OpenAI SDK **2.15.0**. The reviewed revisions are:

- Simulacrum: `8eb44f47dc5f44637c3a2d0036b7cd6d91d39c26`
- OpenAI SDK: `df2ac26b0f466aa022d5418833cdf70d86cfd40a`

The report covers response conversion, streaming completion, and replay through
[OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs)
and [OpenAIResponsesConverter](../src/Clients/OpenAI/Responses/OpenAIResponsesConverter.cs).
SDK sources were read from `D:\Repos\openai-dotnet`.

## Findings to document

### 1. Provider failures can disappear

**Conditions and evidence:** An established stream contains `response.failed` or
an `error` event. The SDK deserializes these into typed updates; the adapter
ignores them. Fixtures returned `"partial"` with no exception or finish reason.
Non-streaming `status: failed` with populated usage returned an empty response
marked `Stop`; null usage instead caused the exception described below.

**Closure plan:** Handle provider failure envelopes and typed failure events
explicitly, preserving their code and message. Report failure before ordinary
completion conversion, while leaving already-delivered streaming updates
available.

**Worth the effort:** **Yes, high priority.** Small effort prevents failed
generation from appearing successful. HTTP errors and malformed SSE already
propagate through the SDK and need no duplicate handling.

### 2. Refusals disappear from streaming output and replay

**Status:** Closed by the [issue #2 implementation](#issue-2-implementation-and-verification--2026-12-02).
The following conditions describe the original reviewed behavior.

**Conditions and evidence:** The response contains a refusal content part.
Non-streaming returns `ErrorContent("Cannot assist.")`; the equivalent stream
returns no content and finishes with `Stop`. Refusal delta events are ignored,
and completed message conversion filters out everything except `TextContent`.

Replaying the non-streaming response also omits the refusal: its `ErrorContent`
retains no native content part, and request conversion does not translate it.

**Closure plan:** Emit completed refusal content once and preserve its native
refusal part for subsequent requests.

**Worth the effort:** **Yes.** Refusal is an ordinary supported response variant,
and the correction is small.

### 3. Incomplete responses expose inconsistent function-call behavior

**Conditions and evidence:** Generation stops while producing function arguments,
or after completing one call. The SDK supports `FunctionCallStatus.Incomplete`.

Fixtures demonstrated three problems:

- Arguments ending with `{"query":"Pa` throw `JsonReaderException` in both paths
  before returning truncation metadata.
- An incomplete call containing `{}` or empty arguments becomes an ordinary
  non-streaming `FunctionCallContent` with `ToolCalls`. The conversation's
  automatic tool loop can select it for execution.
- A completed call followed by `response.incomplete` disappears from streaming
  output because buffered calls are published only on `response.completed`.
  Non-streaming preserves the same call.

**Closure plan:** Respect call completion status, preserve incomplete provider
data without exposing it as executable, and finalize buffered completed calls
consistently. Retain the response's incomplete cause independently of its calls.

**Worth the effort:** **Yes, high priority.** Moderate effort addresses both lost
output and possible execution of unfinished calls.

### 4. Citation conversion breaks replay and loses metadata

**Status:** Closed by the [issue #4 implementation and verification](openai-responses-citations-implementation.md).
The following conditions describe the original reviewed behavior.

**Conditions and evidence:** Hosted search produces citations. File citations
lose `Filename`; replay then constructs an SDK annotation with a null filename
and throws `ArgumentNullException`. Fixtures reproduced this after both
streaming and non-streaming responses.

URL citations lose their answer spans. Non-streaming replay replaces an original
`[0,7)` span with hard-coded `[1,2)` coordinates. Streaming returns citations on
separate empty text content; a replay fixture discarded the URL annotation
entirely.

**Closure plan:** Preserve native completed text parts and annotations, associate
streamed annotations with their corresponding text, and map filenames and actual
URL spans. Avoid fabricating coordinates.

**Worth the effort:** **Yes, especially for hosted file search.** Moderate effort
prevents follow-up requests from failing; metadata preservation belongs in the
same correction.

### 5. Content filtering is reported as token exhaustion

**Status:** Closed by the [issue #5 implementation](#issue-5-implementation-and-verification--2026-12-02).
The following conditions describe the original reviewed behavior.

**Conditions and evidence:** A response is incomplete with
`incomplete_details.reason: content_filter`. Both paths return `Length` because
conversion examines only response status. The SDK distinguishes `content_filter`
from `max_output_tokens`.

**Closure plan:** Map content filtering to `ChatFinishReason.ContentFilter`, token
exhaustion to `Length`, and retain native incomplete details.

**Worth the effort:** **Yes.** Small effort gives callers the correct reason for
interrupted output.

### 6. Null usage causes unrelated conversion exceptions

**Status:** Closed by the [issue #6 implementation](#issue-6-implementation-and-verification--2026-12-02).
The following conditions describe the original reviewed behavior.

**Conditions and evidence:** A terminal response supplies `usage: null`, which
the SDK accepts. Both response paths unconditionally dereference usage. Fixtures
reproduced `NullReferenceException`, including after streamed answer text.

Missing usage-detail objects also caused an exception in a compatibility
fixture. This does **not** establish that ordinary successful OpenAI responses
omit those objects.

**Closure plan:** Allow absent usage and guard absent detail objects, retaining
available counters without fabricating unknown counts.

**Worth the effort:** **Yes alongside completion fixes; lower standalone
priority.** The correction is small. The review establishes the failure
mechanism, not its frequency in successful OpenAI traffic.

### 7. Hosted-search failure handling differs between response paths

**Status:** Closed by the [issue #7 implementation](#issue-7-implementation-and-verification--2026-12-02).
The following conditions describe the original reviewed behavior.

**Conditions and evidence:** Web or file search returns `Failed`. Non-streaming
throws and discards accompanying assistant text; streaming ignores the search
status and returns the answer with `Stop`.

A file-search item marked `Incomplete` also makes non-streaming throw a "failed"
exception, while streaming returns partial text with `Length`. These statuses
exist in the SDK's supported models.

**Closure plan:** Distinguish failed searches from interrupted searches and handle
both paths consistently. Surface hosted failures alongside usable assistant
content, retaining native status.

**Worth the effort:** **Yes when hosted search is used.** Small to moderate effort
improves an existing capability. Whether a hosted failure should abort the whole
turn is an adapter policy choice; the current inconsistency is confirmed.

### 8. Clean premature EOF silently completes enumeration

**Status:** Closed by the [issue #8 implementation](#issue-8-implementation-and-verification--2026-12-02).
The following conditions describe the original reviewed behavior.

**Conditions and evidence:** The transport ends normally before a terminal
response event, without raising a network or parsing exception. A fixture
returned `"partial"` with no finish reason and no exception. The SDK's SSE reader
permits EOF; the adapter performs no completion check. Conversation aggregation
can consequently append partial output as successful history.

**Closure plan:** Track terminal completion and report interrupted generation
when normal exhaustion occurs without it. Keep caller cancellation and early
disposal separate.

**Worth the effort:** **Yes, as a small guard.** Impact can be significant, but
occurrence depends on a host or transport ending cleanly. Network truncations
that already throw need no additional handling.

## Verification and report requirements

- Record **94 passing targeted tests**, with zero failures or skips.
- Include the in-memory fixture results above and link each finding to affected
  adapter code and relevant SDK models or SSE handling.
- State that fixtures used the actual SDK and adapter, made no live API calls,
  and added no repository files.
- Distinguish demonstrated behavior from unknown production frequency.

## Boundaries and defaults

Document SDK capabilities the adapter does not enable -- such as MCP, computer
use, code interpretation, image generation, custom tools, and audio -- as
capability boundaries, not current defects.

Ignoring redundant argument/text completion events is acceptable where completed
items already supply their data. Existing reasoning replay and ordinary citation
delivery pass tests. Summary separator formatting and hypothetical unknown
protocol extensions will not be counted as gaps.

## Issue #1 implementation and verification — 2026-12-02

Issue #1 is implemented in
[OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs).
The SDK remains **2.15.0**, and the public exception types are unchanged.

The client now rejects `ResponseStatus.Failed` or a non-null `ResponseResult.Error`
immediately after receiving a non-streaming response, before output items,
function arguments, hosted-search statuses, or usage are converted. It checks
the same envelope before converting completed and incomplete streaming responses.
At the start of streaming event handling, `StreamingResponseFailedUpdate` and
`StreamingResponseErrorUpdate` throw immediately. A failed event establishes
failure even when its response, status, or error details are missing.

Shared private helpers construct `SimulacrumChatException` with the client's
`ModelInfo` and `HostingProvider`. Supplied strings are preserved unchanged in
`Exception.Data` under `openai.responses.error_code` and
`openai.responses.error_message`; missing values are omitted. Available details
also appear in the readable exception message. When neither value provides
descriptive text, the message is
`OpenAI Responses provider reported a failure.` Empty and whitespace-only
supplied strings still retain their exact metadata values. The contract is
documented in the client's XML documentation.

Failure stops enumeration without publishing buffered calls, emitting a success
terminal update, consuming subsequent events, or retrying the generation.
Previously yielded updates remain available, and enumeration continues after
ordinary completion so a later failure still propagates. The existing SDK
enumerator disposes the response body on failure. HTTP, JSON/SSE parsing,
transport, cancellation, and early-disposal behavior remain intact.

Relevant SDK sources at the reviewed SDK revision:

- [ResponseResult: status and error envelope](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseResult.cs)
- [ResponseError: provider details](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseError.cs)
- [ResponseErrorCode: exact string representation, including unknown codes](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseErrorCode.cs)
- [StreamingResponseFailedUpdate](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseFailedUpdate.cs)
- [StreamingResponseErrorUpdate](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseErrorUpdate.cs)
- [AsyncSseUpdateCollection: enumeration and response disposal](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI/src/Utility/AsyncSseUpdateCollection.cs)

### Regression evidence

[OpenAIResponsesFailureTests](../tests/Core.Tests/Converters/OpenAIResponsesFailureTests.cs)
adds **58** cases using the real SDK and adapter through the existing
injected-client constructor, `ScriptedHttpHandler`, and in-memory JSON/SSE.
[OpenAIResponsesTestSupport](../tests/Core.Tests/Utilities/OpenAIResponsesTestSupport.cs)
shares response and event builders with AI.Tests. Existing controlled-stream
fixtures supply transport and cancellation failures. No live API calls were made.

Coverage includes failed envelopes with populated or null usage, malformed
function arguments, failed web/file searches, error envelopes with other or
missing statuses, absent details, unknown codes, Unicode and whitespace,
failure events before and after text/reasoning deltas, buffered calls followed
by failure and trailing completion/malformed events, errors after ordinary
completion, and SDK body disposal and exception behavior.

[ConversationRollbackTests](../tests/AI.Tests/Chat/ConversationRollbackTests.cs)
and [ConversationStreamingTests](../tests/AI.Tests/Chat/ConversationStreamingTests.cs)
add **6** real-adapter cases. They establish a successful prior turn, fail a
later turn, and confirm that messages, `LastTurnResponses`, and `UpdatedAt`
retain their prior values. Streamed partial text/reasoning remains in the
caller's updates, failed non-streaming output never invokes a tool, and recovery
requests exclude the failed input and output. Late errors after a streamed
completion also roll back the entire failed turn.

The regressions were run against the unchanged production implementation before
the fix. **52 Core cases failed and 6 SDK/lifecycle cases passed**; all **6 new
AI cases failed** because the adapter returned without a provider exception.
Core failures demonstrated silent success, unrelated usage/argument conversion
exceptions, hosted-search exceptions without provider metadata, and consumption
of malformed events after an ignored provider failure.

Commands run from the repository root (TRX files are outside the repository):

```powershell
# Before changing production code:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesFailureTests --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-failure" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesFailure_' --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-failure" --verbosity quiet

# After implementation:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests' --logger 'trx;LogFileName=core-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-failure" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-failure" --verbosity quiet

# Preserve the client's existing CRLF line endings when checking whitespace:
git -c core.whitespace=cr-at-eol diff --check
```

Fresh post-implementation results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core.Tests, all seven selected classes | 259 | 0 | 0 |
| AI.Tests, all three selected classes | 29 | 0 | 0 |

The totals include the planning baseline of **201 Core** and **23 AI** cases,
plus the **58 Core** and **6 AI** regressions. Acceptance is satisfied.

### Historical verification and scope

The original review's **94 passing targeted tests**, with zero failures or
skips, are a separate historical result. Its exploratory in-memory fixtures
used the actual SDK and adapter, made no live calls, and added no repository
files. The regression files added for this implementation and the fresh counts
above are separate from that historical review evidence.

Only issue #1 is closed here. Issues #2–#8 remain separate findings. Failed
responses with null usage are covered by failure precedence; successful-response
usage handling remains issue #6. These fixtures demonstrate the error contract
and adapter behavior without establishing provider-failure frequency in
production.

## Issue #2 implementation and verification — 2026-12-02

Issue #2 is implemented in
[OpenAIResponsesConverter](../src/Clients/OpenAI/Responses/OpenAIResponsesConverter.cs)
and [OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs).
The SDK remains **2.15.0**, and public signatures are unchanged.

Each refusal remains an `ErrorContent` with its exact message and existing error
properties. Conversion now assigns the original SDK `ResponseContentPart` to
`RawRepresentation` by reference. The existing native-part request conversion
branch consequently replays it as an assistant `{"type":"refusal","refusal":…}`
part without adding a new `ErrorContent` translation.

Streaming completed-message conversion traverses all converted content once.
It publishes refusal content unchanged, retains annotated text with an empty
text value, and skips ordinary completed text because text already arrived as
deltas. The assistant update retains the existing response ID, model ID, and
timestamp fields. Terminal events continue supplying usage and finish reason;
refusal-only completed turns still finish with `Stop`.

`response.output_item.done` is the authoritative refusal completion event.
Refusal deltas, refusal-done events, content-part completion events, and terminal
output copies do not publish additional refusals. Separate refusal parts remain
separate even when their messages are identical. Ordinary SDK aggregation and
`ToChatResponseWithRawRepresentation()` preserve the refusal and native part
without aggregation changes.

### Regression evidence

[OpenAIResponsesRefusalTests](../tests/Core.Tests/Converters/OpenAIResponsesRefusalTests.cs)
adds **22 Core cases**, and
[ConversationRefusalTests](../tests/AI.Tests/Chat/ConversationRefusalTests.cs)
adds **8 AI cases**. They reuse
[OpenAIResponsesTestSupport](../tests/Core.Tests/Utilities/OpenAIResponsesTestSupport.cs),
the injected SDK client, and `ScriptedHttpHandler`. Fixtures use the actual SDK
and adapter with in-memory JSON/SSE; no live API calls were made.

Coverage includes exact non-streaming messages and native-part identity, full
refusal streams with redundant completion events, completed items without
refusal deltas, event ordering at item completion, mixed cited and ordinary text,
multiple items and identical refusal messages, and exact replay of empty,
whitespace, and Unicode refusal values through a second adapter request.
Both streaming aggregation methods retain the original `ErrorContent` and its
native part by reference, together with finish reason and usage.

Conversation cases exercise `CompleteAsync` and `CompleteStreamingAsync`,
including both follow-up request paths. Completed refusals enter messages and
`LastTurnResponses`, replay on the next request, and finish without invoking
tools. Provider failures before item completion expose no refusal; failures
afterward retain the already-yielded refusal update. Both failure event types
roll back messages, `LastTurnResponses`, and `UpdatedAt`, and recovery requests
exclude the failed turn.

All new regressions were written and run before modifying production code:

| Before-fix regression selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core refusal cases | 4 | 18 | 0 |
| AI conversation refusal cases | 2 | 6 | 0 |

Core failures demonstrated missing streamed content and omitted replayed parts,
including missing native representations and lost refusals after item completion.
AI failures demonstrated missing committed native content and missing caller
updates after refusal completion. The passing cases already excluded refusals
before item completion or from terminal-only output copies.

Commands run sequentially from the repository root, with TRX files outside the
repository:

```powershell
# Before changing production code:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesRefusalTests --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-refusal" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationRefusalTests --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-refusal" --verbosity quiet

# After implementation:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests' --logger 'trx;LogFileName=core-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-refusal" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-refusal" --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Fresh post-implementation results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core.Tests, all eight selected classes | 281 | 0 | 0 |
| AI.Tests, all five selected classes | 43 | 0 | 0 |

These totals contain the approved-plan baseline of **259 Core** and **35 AI**
cases plus the **22 Core** and **8 AI** refusal regressions, all now passing.
The whitespace check also passed. Acceptance is satisfied.

### Historical verification and scope

The original review's **94 passing targeted tests** are a separate historical
result, as are the earlier issue #1 implementation totals. The before/after
regression evidence and fresh counts above belong only to this implementation.

This change closes only issue #2. Issue #1 remains closed by its earlier
implementation; issues #3–#8 remain open. Replay covers returned messages and
in-memory conversation history retaining native content. Persistence formats
and recovery after native data is discarded remain outside this change.

## Issue #3 implementation and verification — 2026-12-02

Issue #3 is implemented in
[OpenAIResponsesConverter](../src/Clients/OpenAI/Responses/OpenAIResponsesConverter.cs)
and [OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs).
The SDK remains **2.15.0**, and public signatures are unchanged. The client's
XML documentation describes the call, replay, and completion metadata contract.

Both response paths use the same conversion rules:

| Function-call status | Enclosing response | Returned content |
|---|---|---|
| `Completed` | Any non-failed response | Ordinary executable `FunctionCallContent` |
| Absent | `Completed` | Ordinary executable `FunctionCallContent` |
| `Incomplete` or `InProgress` | Any non-failed response | Non-executable `ErrorContent` |
| Absent | Other or absent status | Non-executable `ErrorContent` |

Executable calls retain the existing argument conversion, including zero-argument
calls and exceptions for malformed completed arguments. Unfinished arguments
are never parsed. Their diagnostic has
`ErrorCode = "openai_responses_function_call_incomplete"` and
`Message = "Function call did not complete."`. `RawRepresentation` retains the
original `FunctionCallResponseItem` by reference. Primitive additional properties
retain item ID, call ID, function name, exact argument string, and SDK wire status
under `openai.responses.item_id`, `openai.responses.call_id`,
`openai.responses.function_name`, `openai.responses.function_arguments`, and
`openai.responses.function_call_status`. Missing item IDs and statuses are omitted.

Request conversion skips these diagnostics before native-item replay. Returned
messages and in-memory history retain them, while completed calls and their
results still reach follow-up requests. The conversation's automatic loop
therefore invokes only completed calls. Unfinished-only responses commit their
diagnostics without invoking a tool or making an automatic follow-up request;
streaming continues to require manual tool handling.

Streaming buffers native calls from `response.output_item.done` by output index
without converting arguments. Completed and incomplete terminal responses share
finalization: check provider failure first, merge terminal function-call items
over buffered copies at the same output index, convert and publish each call or
diagnostic once in index order, and clear the buffer. This includes calls found
only in terminal output and buffered calls omitted from terminal output.
Redundant argument completion events remain ignored. Enumeration continues
after terminal updates, preserving issue #1's late-failure behavior. Failure
before finalization, cancellation, and early disposal publish no buffered calls
or diagnostics; premature EOF does not flush the buffer.

An incomplete response finishes with `Length`, including when it contains
executable completed calls. Available response-scoped additional properties
retain the original SDK `ResponseIncompleteStatusDetails` object under
`openai.responses.incomplete_details` and its exact supplied reason string under
`openai.responses.incomplete_reason`. Absent values are omitted. Streaming puts
these properties on the terminal update, so both ordinary SDK aggregation and
`ToChatResponseWithRawRepresentation()` retain them independently of call content.
`StreamingFunctionCallAccumulator` collects only the executable calls and keeps
their native objects. No changes to aggregation or the accumulator were needed.

### Regression evidence

[OpenAIResponsesIncompleteTests](../tests/Core.Tests/Converters/OpenAIResponsesIncompleteTests.cs)
adds **96 Core cases**, and
[ConversationIncompleteTests](../tests/AI.Tests/Chat/ConversationIncompleteTests.cs)
adds **12 AI cases**. They use the real SDK and adapter, the injected SDK client,
`ScriptedHttpHandler`, and shared in-memory JSON/SSE builders in
[OpenAIResponsesTestSupport](../tests/Core.Tests/Utilities/OpenAIResponsesTestSupport.cs).
The builders now support call status, exact arguments, optional IDs, and
incomplete details. Controlled streams exercise cancellation and disposal.
No live API calls were made.

Coverage includes unfinished arguments `{"query":"Pa`, `{}`, empty strings,
whitespace, and valid JSON; completed and statusless compatibility; mixed calls;
terminal-only partial calls; buffered-only calls; duplicate item and terminal
copies; authoritative terminal replacements; output-index ordering; ignored
argument completion events; and native preservation through both aggregation
methods and the function-call accumulator. Metadata cases cover no calls,
completed calls, and unfinished calls with `max_output_tokens`, `content_filter`,
absent details, details without a reason, empty strings, and unknown whitespace
and Unicode reasons. Follow-up requests use all streaming/non-streaming path
combinations and preserve completed calls and results while omitting diagnostics.

Real conversations assert messages, `LastTurnResponses`, and `UpdatedAt` after
unfinished-only and mixed responses. Failure events and failed terminal envelopes
precede argument conversion, and cancellation and early disposal preserve prior
conversation state. Existing failure regressions still cover late provider
failures after completion. Malformed provider-marked completed calls continue
throwing their existing JSON exceptions.

The new regressions were written and run before production edits:

| Before-fix regression selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core incomplete cases | 10 | 86 | 0 |
| AI conversation incomplete cases | 0 | 12 | 0 |

Core failures demonstrated argument-parsing exceptions before truncation or
provider-failure metadata, missing streamed calls, executable unfinished calls,
incorrect finish-reason precedence, and missing incomplete details. Existing
passes covered completed/statusless compatibility, malformed completed-call
exceptions, and absent details on incomplete responses without calls. AI failures
demonstrated argument-parsing exceptions before history could commit or the
expected provider error could propagate.

Commands run sequentially from the repository root, with TRX files outside the
repository:

```powershell
# Before changing production code:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesIncompleteTests --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-incomplete" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationIncompleteTests --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-incomplete" --verbosity quiet

# After implementation, including the exact approved baseline selections:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests' --logger 'trx;LogFileName=core-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-incomplete" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationIncompleteTests|FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-incomplete" --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Fresh post-implementation results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core.Tests, all ten selected classes | 392 | 0 | 0 |
| AI.Tests, all six selected classes | 55 | 0 | 0 |

These totals contain the approved planning baseline of **296 Core** and **43 AI**
cases plus **96 Core** and **12 AI** regressions. The whitespace check passed.
Acceptance is satisfied.

### Historical verification and scope

The original review's **94 passing targeted tests**, with zero failures or
skips, remain separate historical evidence, as do the earlier issue #1 and #2
implementation totals. The counts above belong to this implementation.

At issue #3 acceptance, that change closed only issue #3. Issues #1 and #2 were
already closed, and issues #4–#8 remained open. In particular, `content_filter`
still mapped to `Length` under issue #5. Later issue #4 and #5 records document
their closure separately. Null usage, hosted-search status handling, and
premature EOF remain issues #6–#8. Native preservation covers returned messages
and in-memory history; no persistence migration is included.

## Issue #5 implementation and verification — 2026-12-02

Issue #5 is implemented in
[OpenAIResponsesConverter](../src/Clients/OpenAI/Responses/OpenAIResponsesConverter.cs)
and [OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs).
Both non-streaming conversion and streaming terminal conversion pass the full
SDK `ResponseResult` to the shared `ToChatFinishReason(ResponseResult source,
bool hasFunctionCalls)` method, replacing the internal status-only overloads.
Public interfaces and dependency versions remain unchanged; OpenAI SDK is
**2.15.0**. Client and converter XML documentation describe the mapping and
fallback.

### Implementation contract and SDK references

After the existing provider-failure checks, both response paths apply:

| Response status | Incomplete reason | Finish reason |
|---|---|---|
| `Incomplete` | `ContentFilter` | `ContentFilter` |
| `Incomplete` | `MaxOutputTokens` | `Length` |
| `Incomplete` | Missing or unrecognized | `Length` |
| Other or absent | Any; executable calls present | `ToolCalls` |
| Other or absent | Any; no executable calls | `Stop` |

The comparison uses the SDK `ResponseIncompleteStatusReason.ContentFilter`
constant and its equality operator. SDK equality is case-insensitive:
`CONTENT_FILTER` maps to `ContentFilter`, while ` content_filter ` remains
unrecognized and falls back to `Length`. Metadata is never trimmed or normalized.
`openai.responses.incomplete_details` retains the native
`ResponseIncompleteStatusDetails` object by reference, and
`openai.responses.incomplete_reason` retains the exact supplied string; absent
values remain omitted. Completed and statusless responses retain stray details
without using them to select a finish reason.

Incomplete status still takes precedence over executable completed calls.
Function-call executability, diagnostic conversion, and the conversation tool
loop retain their existing behavior. Completed calls can still run in the
non-streaming automatic loop, while streaming tool handling remains manual.
Filtered partial text commits a completed conversation turn with one request
and no automatic retry. Provider failures continue to throw before completion
mapping and call finalization.

Relevant SDK sources at revision `df2ac26b0f466aa022d5418833cdf70d86cfd40a`:

- [ResponseResult: nullable response status](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseResult.cs)
- [ResponseResult: native IncompleteStatusDetails property](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Custom/ResponseResult.cs)
- [ResponseIncompleteStatusReason: constants, equality, and exact ToString value](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseIncompleteStatusReason.cs)
- [ResponseIncompleteStatusDetails: nullable Reason](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseIncompleteStatusDetails.cs)
- [ResponseIncompleteStatusDetails: wire deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseIncompleteStatusDetails.Serialization.cs)

### Regression evidence and exact commands

[OpenAIResponsesIncompleteTests](../tests/Core.Tests/Converters/OpenAIResponsesIncompleteTests.cs)
now contains **154 cases**, adding **58** to the prior 96. Its reason matrix
supplies explicit expected finish reasons and covers empty output, partial text,
completed calls, unfinished calls, and mixed calls. Token exhaustion, absent
details, details without a reason, empty strings, unknown reasons, and padded
reasons retain `Length`; uppercase content filtering retains its exact metadata
string while mapping to `ContentFilter`. Completed and statusless responses
select `Stop` or `ToolCalls` despite stray incomplete details. Terminal updates
and both aggregation methods preserve finish reasons, all usage fields, and
native metadata references. Earlier updates have no finish reason, and text,
calls, diagnostics, and usage appear once.

[ConversationIncompleteTests](../tests/AI.Tests/Chat/ConversationIncompleteTests.cs)
now contains **14 cases**, adding **2** filtered partial-text cases. Both
completion methods verify committed messages, `LastTurnResponses`, usage,
metadata, and `UpdatedAt`, with one request and no automatic retry. Existing
filtered mixed-call cases now expect `ContentFilter` and continue to verify
the established automatic and manual tool behavior.

Regressions were written and run before production edits. Every failure below
reported expected `content_filter` and actual `length`; all other cases passed.
Fixtures use the real SDK and adapter with injected HTTP JSON/SSE, without live
API requests.

| Before-fix regression selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core incomplete cases | 132 | 22 | 0 |
| AI conversation incomplete cases | 10 | 4 | 0 |

Commands ran sequentially from the repository root. TRX evidence is outside the
repository in `C:\Users\Vadim\AppData\Local\Temp\simulacrum-openai-responses-content-filter`:

```powershell
# Before changing production code:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesIncompleteTests --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-content-filter" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationIncompleteTests --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-content-filter" --verbosity quiet

# After implementation, rerun both incomplete classes:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesIncompleteTests --logger 'trx;LogFileName=core-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-content-filter" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationIncompleteTests --logger 'trx;LogFileName=ai-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-content-filter" --verbosity quiet

# Rerun the approved planning baseline selections, including the added cases:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~OpenAIResponsesCitationTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests' --logger 'trx;LogFileName=core-baseline-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-content-filter" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationIncompleteTests|FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationCitationTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-baseline-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-content-filter" --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Fresh post-implementation results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core incomplete cases | 154 | 0 | 0 |
| AI conversation incomplete cases | 14 | 0 | 0 |
| Core.Tests, all eleven selected classes | 492 | 0 | 0 |
| AI.Tests, all seven selected classes | 70 | 0 | 0 |

The broad selections contain the approved planning baseline of **434 Core** and
**68 AI** cases plus **58 Core** and **2 AI** added regressions. Targeted reruns
are subsets of those totals. The whitespace check passed. Acceptance is satisfied.

### Historical verification and scope

The original review's **94 passing targeted tests**, with zero failures or skips,
remain separate historical evidence, as do the earlier issue implementation
results. The before/after counts above belong only to this implementation.

This change closes only issue #5. Issues #1–#4 remain closed by their earlier
implementations; issues #6–#8 remain open. Null usage, hosted-search statuses,
premature EOF, and persistence changes remain outside this implementation.

## Issue #6 implementation and verification — 2026-12-02

Issue #6 is implemented in
[OpenAIResponsesConverter](../src/Clients/OpenAI/Responses/OpenAIResponsesConverter.cs)
and [OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs).
The internal conversion contract is now `UsageDetails? ToUsageDetails(ResponseTokenUsage? usage)`.
Public signatures and dependency versions remain unchanged; OpenAI SDK remains
**2.15.0**. Converter and client XML comments document nullable usage and detail counts.

### Implementation contract and SDK references

Completed and incomplete responses return normally when usage or its detail
objects are null or omitted. Both response paths use the same conversion:

| Available SDK data | Returned usage |
|---|---|
| No usage object | `ChatResponse.Usage` is null; no streaming `UsageContent` |
| Usage object | Preserve input and output counts; calculate total as input plus output |
| No input detail object | `CachedInputTokenCount` is null |
| No output detail object | `ReasoningTokenCount` is null |
| Reported zero counter | Preserve zero |

Non-streaming continues to assign the helper result directly to response usage.
Streaming adds `UsageContent` only when conversion returns an object. It always
yields the terminal update, even when its contents are empty, retaining the
existing finish reason, captured response identity, native incomplete metadata,
and finalized function calls. Completed calls remain executable; unfinished
calls retain their non-executable diagnostics and exact unparsed arguments.
Provider failures still take precedence. Both aggregation methods preserve
nullable usage and terminal metadata, and in-memory conversation completion
commits text turns without retry. No aggregation or persistence changes are needed.

SDK sources were checked in `D:\Repos\openai-dotnet` at revision
`df2ac26b0f466aa022d5418833cdf70d86cfd40a`:

- [ResponseResult: Usage property](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseResult.cs)
- [ResponseResult: null and omitted usage deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseResult.Serialization.cs)
- [ResponseTokenUsage: renamed scalar and detail properties](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Custom/ResponseTokenUsage.cs)
- [ResponseTokenUsage: omitted detail objects default to null](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseTokenUsage.Serialization.cs)
- [ResponseInputTokenUsageDetails: explicit null deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseInputTokenUsageDetails.Serialization.cs)
- [ResponseOutputTokenUsageDetails: explicit null deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseOutputTokenUsageDetails.Serialization.cs)

The SDK deserializers accept absent usage and detail objects, despite reference
properties without nullable annotations. Missing scalar fields default to
integers; reconstructing their wire presence remains outside this fix.

### Regression evidence and exact commands

[OpenAIResponsesUsageTests](../tests/Core.Tests/Converters/OpenAIResponsesUsageTests.cs)
adds **105 cases**: 72 text cases across both response paths, 9 empty streams
that yield only a terminal update, and 24 completed or unfinished function-call
cases with absent usage. Text cases cover completed responses and incomplete
responses for both `max_output_tokens` and `content_filter`, null and omitted
usage, all nine combinations of present/null/omitted input and output detail
objects, populated nonzero details, and explicit zeros. A deliberately different
wire total verifies the retained input-plus-output calculation. Streaming checks
answer deltas, terminal metadata, no usage content when absent, and exactly one
usage content when present. Both `ToChatResponse()` and
`ToChatResponseWithRawRepresentation()` are checked for text, usage and metadata.

[ConversationUsageTests](../tests/AI.Tests/Chat/ConversationUsageTests.cs) adds
**72 cases** using the same text matrix. Both completion methods verify committed
messages and response references, `LastTurnResponses`, `UpdatedAt`, available
and nullable counters, and one request without retry. The shared envelope builder
accepts custom usage JSON while preserving existing defaults; omitted usage and
detail fields are removed structurally with `JsonObject.Remove`.

Regressions were written and run before production edits. All **150 failures**
were `NullReferenceException` from `OpenAIResponsesConverter.ToUsageDetails`.
The **27 passing controls** had populated detail objects or explicit zero
counters. Fixtures use the actual SDK and adapter through `ScriptedHttpHandler`
and in-memory JSON/SSE, with no live API calls.

| Before-fix regression selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core usage cases | 15 | 90 | 0 |
| AI conversation usage cases | 12 | 60 | 0 |

Commands ran sequentially from the repository root. TRX evidence is outside the
repository in `C:\Users\Vadim\AppData\Local\Temp\simulacrum-openai-responses-null-usage`:

```powershell
# Before changing production code:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesUsageTests --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-null-usage" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationUsageTests --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-null-usage" --verbosity quiet

# After implementation, rerun both new classes:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesUsageTests --logger 'trx;LogFileName=core-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-null-usage" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationUsageTests --logger 'trx;LogFileName=ai-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-null-usage" --verbosity quiet

# Rerun the issue #5 baseline selections, adding the new classes:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesUsageTests|FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~OpenAIResponsesCitationTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests' --logger 'trx;LogFileName=core-baseline-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-null-usage" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationIncompleteTests|FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationCitationTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-baseline-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-null-usage" --verbosity quiet

git -c core.whitespace=cr-at-eol diff --check
```

Fresh post-implementation results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core usage cases | 105 | 0 | 0 |
| AI conversation usage cases | 72 | 0 | 0 |
| Core.Tests, eleven prior classes plus the new usage class | 597 | 0 | 0 |
| AI.Tests, seven prior classes plus the new usage class | 142 | 0 | 0 |

The broad selections contain the approved planning baseline of **492 Core** and
**70 AI** cases plus **105 Core** and **72 AI** added regressions. Targeted reruns
are subsets of those totals. Coverage includes provider-failure precedence,
tools, citations, refusals, aggregation, cancellation and disposal. All selected
tests passed with zero skips, and the whitespace check passed. Acceptance is satisfied.

### Historical verification and scope

The original review's **94 passing targeted tests**, with zero failures or skips,
remain separate historical evidence, as do the earlier issue implementation
results. The before/after counts above belong only to issue #6.

This change closes only issue #6; issues #1–#5 remain closed by their earlier
implementations. Hosted-search statuses and premature EOF remain separate open
issues #7 and #8. Fixtures establish compatibility behavior without claiming how
frequently successful OpenAI responses omit usage or detail objects.

## Issue #7 implementation and verification — 2026-12-02

Issue #7 is implemented in
[OpenAIResponsesConverter](../src/Clients/OpenAI/Responses/OpenAIResponsesConverter.cs)
and [OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs).
Both response paths now return hosted-search diagnostics alongside usable
assistant content. Public signatures and OpenAI SDK **2.15.0** remain unchanged.
Client and converter XML comments document the observable contract. No
aggregation or persistence changes were needed.

### Diagnostic and streaming contract

| SDK search status | Returned content |
|---|---|
| `Completed` | None, preserving successful-search behavior |
| `Failed` | `ErrorContent`, code `openai_responses_hosted_search_failed` |
| File-search `Incomplete`, either search's `InProgress` or `Searching`, or absent status | `ErrorContent`, code `openai_responses_hosted_search_incomplete` |

Failure messages are `Hosted web search call failed.` or
`Hosted file search call failed.`; unfinished-search messages end in
`did not complete.`. Each diagnostic retains the original native search item by
reference in `RawRepresentation`. Additional properties include
`openai.responses.hosted_search_type` (`web_search` or `file_search`), available
`openai.responses.item_id`, and available `openai.responses.hosted_search_status`.
Statuses use canonical SDK wire strings such as `in_progress`; absent IDs and
statuses are omitted. The SDK uses enums and accepts case-insensitive wire
strings, so original wire casing is unavailable.

Streaming buffers function calls and both search item types from
`response.output_item.done` by output index. Search progress/completion
notification events remain ignored. At completed or incomplete terminal
responses, provider failure checks run first. Authoritative terminal items
replace buffered copies, and retained items are converted in output-index order,
including terminal-only and buffered-only searches. A terminal `Completed`
search suppresses an earlier unfinished copy. Every search index is finalized
once, including successful searches and redundant terminal copies. Distinct
indices remain distinct even when their diagnostics and native IDs are equal.
The buffer is cleared after finalization and available usage stays last.

Search diagnostics do not throw or trigger retries. Response-level failures
still throw before conversion, and enumeration continues after terminal events
so late failures propagate while already-yielded content remains available.
Search status does not change finish reasons: completed responses use `Stop` or
`ToolCalls`; incomplete responses use `ContentFilter` or `Length`, with missing
incomplete details retaining `Length`. Completed function calls remain executable.
Text, refusal, reasoning, usage, response identity and incomplete metadata retain
their existing behavior. Both search diagnostic codes are skipped before native
request replay; returned messages and in-memory history retain diagnostics,
while follow-up requests retain usable text and completed calls/results.
Premature EOF does not flush buffered searches; EOF detection remains issue #8.

SDK sources were checked in `D:\Repos\openai-dotnet` at revision
`df2ac26b0f466aa022d5418833cdf70d86cfd40a`:

- [WebSearchCallStatus: supported enum values](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Custom/Items/WebSearchTool/WebSearchCallStatus.cs)
- [FileSearchCallStatus: supported enum values, including Incomplete](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Custom/Items/FileSearchTool/FileSearchCallStatus.cs)
- [Web status: canonical wire values and case-insensitive parsing](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/WebSearchCallStatus.Serialization.cs)
- [File status: canonical wire values and case-insensitive parsing](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/FileSearchCallStatus.Serialization.cs)
- [Web search item: nullable/omitted status deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/WebSearchCallResponseItem.Serialization.cs)
- [File search item: nullable/omitted status deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/FileSearchCallResponseItem.Serialization.cs)
- [Output-item completion event: native item and output index](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseOutputItemDoneUpdate.cs)
- [Completed terminal response event](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseCompletedUpdate.cs)
- [Incomplete terminal response event](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseIncompleteUpdate.cs)

### Regression evidence and exact commands

[OpenAIResponsesHostedSearchTests](../tests/Core.Tests/Converters/OpenAIResponsesHostedSearchTests.cs)
adds **192 cases**: 104 status cases across both response paths with text/search-only
output and available/null usage; 32 response-precedence cases; 16 streaming
finalization cases; 2 mixed-order cases; 2 search-notification cases; 8 replay
cases covering both diagnostic codes and all four initial/follow-up streaming
combinations; 4 absent-ID cases; 18 provider-failure cases including late failures;
4 cancellation/early-disposal cases; and 2 premature-EOF cases. Both aggregation
methods preserve diagnostics and native references. Repeated item events,
redundant terminal copies, terminal-only/buffered-only searches, authoritative
status replacement, successful-search finalization, equal diagnostics at
distinct indices, function/search ordering, and no diagnostics before terminal
finalization are covered.

[ConversationHostedSearchTests](../tests/AI.Tests/Chat/ConversationHostedSearchTests.cs)
adds **60 cases**: 32 text-plus-diagnostic/diagnostic-only turns and follow-ups;
8 mixed completed-call cases preserving automatic non-streaming and manual
streaming behavior; 16 provider-failure/rollback cases, including late failures
after already-yielded diagnostics; and 4 cancellation/early-disposal cases.
Successful turns commit message references, `LastTurnResponses` and `UpdatedAt`
without retry. Failed or interrupted turns retain prior conversation state,
and subsequent recovery requests exclude rolled-back turns.

Fixtures extend the shared
[JSON/SSE builders](../tests/Core.Tests/Utilities/OpenAIResponsesTestSupport.cs)
and use shared
[search assertions](../tests/Core.Tests/Utilities/OpenAIResponsesHostedSearchTestSupport.cs),
the actual SDK and adapter through `ScriptedHttpHandler`, and in-memory response
bodies. No live API calls were made. Body disposal is checked on the stream the
SDK consumes; an initial fixture assertion on `HttpContent` disposal was
corrected and the pre-production selections were rerun before production edits.

The corrected before-fix runs demonstrated **204 failures**: **156 Core** and
**48 AI**. Non-streaming threw hosted-search exceptions, while streaming omitted
required diagnostics. The **48 passing controls** comprised **36 Core** and
**12 AI** cases: completed searches, successful terminal replacements,
provider-failure precedence before finalization, cancellation, early disposal,
and no buffered-search flush at EOF. These counts come from the preserved
`core-before.trx` and `ai-before.trx` files.

| Before-fix selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core hosted-search regressions | 36 | 156 | 0 |
| AI conversation hosted-search regressions | 12 | 48 | 0 |

Commands ran sequentially from the repository root. TRX evidence is outside the
repository in `$env:TEMP\simulacrum-openai-responses-hosted-search`, resolved to
`C:\Users\Vadim\AppData\Local\Temp\simulacrum-openai-responses-hosted-search`.
The test invocations, including their log redirections, were:

```powershell
# Before changing production code (rerun after correcting the disposal fixture):
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesHostedSearchTests --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-hosted-search" --verbosity quiet *> "$env:TEMP\simulacrum-hosted-search-core-before.log"
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationHostedSearchTests --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-hosted-search" --verbosity quiet *> "$env:TEMP\simulacrum-hosted-search-ai-before.log"

# After implementation, rerun both new classes:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter FullyQualifiedName~OpenAIResponsesHostedSearchTests --logger 'trx;LogFileName=core-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-hosted-search" --verbosity quiet *> "$env:TEMP\simulacrum-hosted-search-core-after.log"
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationHostedSearchTests --logger 'trx;LogFileName=ai-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-hosted-search" --verbosity quiet *> "$env:TEMP\simulacrum-hosted-search-ai-after.log"

# Exact issue #6 broad selections, adding the two hosted-search classes:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesHostedSearchTests|FullyQualifiedName~OpenAIResponsesUsageTests|FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~OpenAIResponsesCitationTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests' --logger 'trx;LogFileName=core-baseline-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-hosted-search" --verbosity quiet *> "$env:TEMP\simulacrum-hosted-search-core-baseline.log"
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationHostedSearchTests|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationIncompleteTests|FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationCitationTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-baseline-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-hosted-search" --verbosity quiet *> "$env:TEMP\simulacrum-hosted-search-ai-baseline.log"

git -c core.whitespace=cr-at-eol diff --check
```

Fresh post-implementation results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core hosted-search regressions | 192 | 0 | 0 |
| AI conversation hosted-search regressions | 60 | 0 | 0 |
| Core.Tests, exact issue #6 selection plus hosted-search class | 789 | 0 | 0 |
| AI.Tests, exact issue #6 selection plus hosted-search class | 202 | 0 | 0 |

The broad selections contain the approved planning baseline of **597 Core** and
**142 AI** cases plus **192 Core** and **60 AI** new regressions. Targeted reruns
are subsets of these totals. All selected tests passed with zero skips, and
the whitespace check passed. Acceptance is satisfied.

### Historical verification and closure

The original review's **94 passing targeted tests**, with zero failures or skips,
remain separate historical evidence, as do the prior issue implementation
results and the planning baseline. The before/after counts above belong only
to issue #7. Fixtures establish the adapter's observable compatibility contract
without making production-frequency claims about hosted-search failures or
unfinished statuses.

This change closes issue #7. Issues #1–#6 remain closed by their earlier
implementations; issue #8 (premature EOF detection) remains open.

## Issue #8 implementation and verification — 2026-12-02

Issue #8 is implemented in
[OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs)
in the verified working tree based on Simulacrum revision
`86aafd20745e16730a12738eaa27c2b31a9534ce`.
Normal stream exhaustion without a successfully constructed terminal update now
throws `SimulacrumChatException`. Public signatures and OpenAI SDK **2.15.0**
remain unchanged. XML documentation describes EOF failure, cancellation,
early disposal and retained updates. Existing conversation and aggregation code
provides rollback; no persistence or aggregation changes were needed.

### Exception and lifecycle contract

Each enumeration starts with a local terminal-response flag set to false.
Only the existing non-null `response.completed` or `response.incomplete`
response branch can set it, after `CreateTerminalUpdate` succeeds and before
the update is yielded. Provider failure checks and conversion run first.
The response's supported status values retain their existing finish-reason
behavior, including statusless and mismatched event/envelope compatibility.

After normal SDK exhaustion, an unset flag causes a cancellation check followed
by `SimulacrumChatException` with the exact message:

```text
OpenAI Responses stream ended before receiving response.completed or response.incomplete.
```

The exception carries the client's `ModelInfo` and `HostingProvider`, has a null
inner exception, and adds no provider-error code or message metadata.
Previously delivered text, reasoning, completed text carriers and refusals
remain available to the caller. EOF publishes no buffered function calls,
hosted-search diagnostics, usage or synthetic finish reason. Malformed buffered
function arguments are neither parsed nor published. SDK `[DONE]` exhaustion
and terminal events with null or omitted response payloads are insufficient
completion evidence.

The guard runs after the loop, outside cleanup logic. Cancellation at a pending
read and cancellation as EOF is reported throw cancellation exceptions.
Early break and explicit disposal release the SDK response body without an EOF
exception. Enumeration continues after valid terminal events, so later provider,
JSON parsing and transport failures propagate while delivered updates remain
available. Completed and incomplete responses, including empty output and
null or omitted usage, exhaust normally with their existing metadata and finish
reasons. Completion state remains local across repeated enumerations.

### SDK evidence

SDK sources were checked in the clean `D:\Repos\openai-dotnet` checkout at
revision `df2ac26b0f466aa022d5418833cdf70d86cfd40a`:

- [ResponsesClient streaming creation](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Custom/ResponsesClient.cs#L255)
  uses `SseStreamingResult` and the Responses update deserializer.
- [SseStreamingResult SSE enumeration](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI/src/Utility/SseStreamingResult.cs#L134)
  treats parser exhaustion and `[DONE]` as enumeration completion, checks
  cancellation before reads/events, and disposes parser enumerators in cleanup.
  A cancellation raised by the zero-byte EOF read therefore needs the adapter's
  final cancellation check when SDK enumeration returns normally.
- [SseStreamingResult response ownership](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI/src/Utility/SseStreamingResult.cs#L109)
  transfers the established response to `AsyncStreamingResult`; fixture assertions
  inspect disposal of the actual consumed body.
- [Completed event deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseCompletedUpdate.Serialization.cs#L96)
  and [incomplete event deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseIncompleteUpdate.Serialization.cs#L96)
  initialize the response to null when omitted.
- [ResponseResult deserialization](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/ResponseResult.Serialization.cs#L380)
  accepts an explicit null response. An event name alone cannot establish
  successful finalization.

### Regression evidence and exact commands

[OpenAIResponsesStreamTerminationTests](../tests/Core.Tests/Converters/OpenAIResponsesStreamTerminationTests.cs)
adds **50 cases**: 10 EOF boundaries; 4 null/omitted terminal payloads; SDK
`[DONE]`; a synchronized delayed-EOF test; 12 completed/incomplete, output and
usage combinations; 6 supported status-compatibility controls; 2 early-disposal
controls; pending-read and EOF-time cancellation; 4 late provider failures;
4 late parsing/transport failures; 2 terminal-event pending-read controls; and
2 repeated-enumeration controls. Controlled streams use synchronization signals
and bounded ten-second waits. Tests verify the exception context, retained
updates, suppressed buffers, one request per enumeration and body disposal.
The existing EOF case in
[OpenAIResponsesIncompleteTests](../tests/Core.Tests/Converters/OpenAIResponsesIncompleteTests.cs)
and two EOF cases in
[OpenAIResponsesHostedSearchTests](../tests/Core.Tests/Converters/OpenAIResponsesHostedSearchTests.cs)
now expect the exception while retaining their buffer-suppression assertions.
Existing provider-failure, malformed-SSE, transport-error and late-failure
controls remain passing.

[ConversationStreamingTests](../tests/AI.Tests/Chat/ConversationStreamingTests.cs)
and [ConversationServiceUsageTests](../tests/AI.Tests/Chat/ConversationServiceUsageTests.cs)
add **10 EOF cases each**, using the same EOF boundaries. In-memory conversation
tests preserve delivered updates, prior message references, `LastTurnResponses`,
`CreatedAt` and `UpdatedAt`. Service tests start with saved message metadata and
a successful turn's usage record, then verify failure preserves stored messages,
conversation metadata, timestamps and existing usage records. Recovery commits
only the successful turn and its usage, and recovery requests exclude the
interrupted user message, partial text, reasoning, refusal and buffered calls
or searches. No summarizer calls occur.

Fixtures use the actual SDK and adapter through `ScriptedHttpHandler`, existing
JSON/SSE builders and in-memory or controlled streams. No live API calls were
made. Regressions were written and run before production edits. The corrected
before-fix runs demonstrated **42 failures**: **22 Core** (19 new termination
cases and 3 updated EOF cases) and **20 AI**. Every failure expected an exception
but observed normal exhaustion. The new termination class's **31 lifecycle and
successful-completion controls** passed before implementation.

An initial Core fixture run also had two incorrect control assumptions: unknown
response status strings are rejected by the SDK, and pending-read cancellation
does not promise exception-object identity. Those assertions were corrected
and the Core before-fix selection was rerun before any production edit. The
initial **430 passed / 24 failed** result remains in `core-fixture-before.trx`;
the acceptance baseline below uses corrected `core-before.trx`.

| Before-fix selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core termination, incomplete, hosted-search and provider-failure classes | 432 | 22 | 0 |
| AI streaming and service-usage classes | 27 | 20 | 0 |

Commands ran sequentially from the repository root. Separate before/after TRX
results are outside the repository in
`$env:TEMP\simulacrum-openai-responses-eof`, resolved to
`C:\Users\Vadim\AppData\Local\Temp\simulacrum-openai-responses-eof`.
The exact test commands, including log redirections, were:

```powershell
# Before changing production code; Core rerun after correcting the two controls:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesStreamTerminationTests|FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesHostedSearchTests|FullyQualifiedName~OpenAIResponsesFailureTests' --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-eof" --verbosity quiet *> "$env:TEMP\simulacrum-openai-responses-eof-core-before.log"

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationServiceUsageTests' --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-eof" --verbosity quiet *> "$env:TEMP\simulacrum-openai-responses-eof-ai-before.log"

# After implementation, rerun all five affected classes:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesStreamTerminationTests|FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesHostedSearchTests' --logger 'trx;LogFileName=core-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-eof" --verbosity quiet *> "$env:TEMP\simulacrum-openai-responses-eof-core-targeted-after.log"

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationServiceUsageTests' --logger 'trx;LogFileName=ai-targeted-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-eof" --verbosity quiet *> "$env:TEMP\simulacrum-openai-responses-eof-ai-targeted-after.log"

# Exact issue #7 broad selections, adding the termination and service-usage classes:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesStreamTerminationTests|FullyQualifiedName~OpenAIResponsesHostedSearchTests|FullyQualifiedName~OpenAIResponsesUsageTests|FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~OpenAIResponsesCitationTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests' --logger 'trx;LogFileName=core-broad-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-eof" --verbosity quiet *> "$env:TEMP\simulacrum-openai-responses-eof-core-broad-after.log"

dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationServiceUsageTests|FullyQualifiedName~ConversationHostedSearchTests|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationIncompleteTests|FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationCitationTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-broad-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-eof" --verbosity quiet *> "$env:TEMP\simulacrum-openai-responses-eof-ai-broad-after.log"

git -c core.whitespace=cr-at-eol diff --check
```

Fresh post-implementation results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core termination, incomplete and hosted-search classes | 396 | 0 | 0 |
| AI streaming and service-usage classes | 47 | 0 | 0 |
| Core.Tests, exact issue #7 selection plus termination class | 839 | 0 | 0 |
| AI.Tests, exact issue #7 selection plus service-usage class | 230 | 0 | 0 |

The broad selections contain the approved planning baseline of **789 Core**,
**202 AI** and **8 additional service tests**, plus **50 new Core** and **20 new
AI** regressions. Targeted reruns are subsets of the **1,069** broad-selection
tests. All selected tests passed with zero skips, rollback and recovery are
demonstrated, disposal and error behavior are preserved, and the whitespace
check passed. Acceptance is satisfied.

### Historical verification and closure

The original review's **94 passing targeted tests**, with zero failures or skips,
remain separate historical evidence. Earlier issue implementation results and
the planning baseline are preserved; the before/after counts in this section
belong only to issue #8. Fixtures establish the adapter's observable behavior
without making claims about premature EOF frequency in production.

This change closes issue #8. All eight review findings are now closed.
