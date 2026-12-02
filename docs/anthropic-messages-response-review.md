# Anthropic Messages response review

Reviewed on 2026-12-02 against Anthropic SDK 13.15.0. Both Simulacrum's package
reference and the local SDK checkout use that version.

`AnthropicMessagesChatClient` does not fully handle all supported response shapes.
The nine findings below are supported by SDK sources and local fixtures. Each
includes the conditions that trigger it, its impact, a high-level closure plan,
and an assessment of whether the correction merits the effort.

The original review changed documentation only. No implementation changes were
made as part of that review. The findings and original verification below
describe the reviewed revisions; later closure evidence is recorded separately.

## Sources and review boundary

Simulacrum sources reviewed:

- [AnthropicMessagesChatClient](../src/Clients/Anthropic/Messages/AnthropicMessagesChatClient.cs): response conversion and streaming lifecycle.
- [AnthropicConverter](../src/Clients/Anthropic/Messages/AnthropicConverter.cs): finish reasons, usage, citations, and response replay.
- [AnthropicEventProcessor](../src/Clients/Anthropic/Messages/AnthropicEventProcessor.cs): content-block accumulation.
- [StreamingResponseExtensions](../src/Core/StreamingResponseExtensions.cs): preservation of signed streaming reasoning.
- [Conversation](../src/AI/Chat/Conversation.cs) and [ConversationService](../src/AI/Chat/ConversationService.cs): downstream response assembly, history, and usage persistence.

SDK sources were read from `D:\Repos\anthropic-sdk-csharp`, principally its stable
Messages models, SSE transport, message aggregator, and aggregation tests.
The source revisions at review time were:

- Simulacrum: `b6bf84c1dcb8baf3c73c52c15c579de4076edb0d`.
- Anthropic SDK: `b4d32609e263a5b7b30b13a360e4a78d47e6b961`.

The review covers response shapes reachable through this adapter's existing
capabilities, including hosted web search and signed thinking. It also considers
the compatible hosts supported by the public endpoint constructor. SDK features
that this adapter does not enable are listed separately below rather than counted
as current response-handling defects.

## Findings

### 1. Non-streaming conversion modifies signed thinking

**Conditions and behavior.** A thinking block contains leading or trailing
whitespace and the caller subsequently replays the response, particularly during
a tool exchange. `GetResponseAsync` trims `Thinking` before constructing both
`TextReasoningContent` and its replay representation. A fixture receiving
`" first "` sent back `"first"` with the original signature.

**Impact and evidence.** The SDK's
[ThinkingBlockParam](../../anthropic-sdk-csharp/src/Anthropic/Models/Messages/ThinkingBlockParam.cs)
contract, at line 18, explicitly requires thinking blocks to remain unmodified
and states that modifications cause HTTP 400 `invalid_request_error`. The local
fixture confirms the altered outbound payload; signature validation was not
tested against the live API. The affected client code begins at line 93.

Ordinary text is also trimmed per block by `AnthropicConverter.ToTextContent`
(line 517). Two blocks containing `"first "` and `"second"` become
`"firstsecond"`, so normalization can change visible output as well.

**High-level closure plan.** Preserve original thinking and text in returned
content and replay representations. Apply any display formatting separately.
Keep the existing handling of irrelevant empty text blocks distinct from
modifying meaningful text.

**Worth the effort?** **Yes, high priority.** The correction is small, and signed
thinking modification can break otherwise valid tool conversations. Ordinary
text preservation is a small related correction.

### 2. Valid truncated tool-input streams throw before returning completion information

**Conditions and behavior.** Generation reaches `max_tokens` while emitting tool
arguments. At `content_block_stop`, the client unconditionally passes accumulated
fragments to `JsonUtil.ExtractArguments` (client line 303). Incomplete JSON throws
before the later finish reason and usage can be returned.

**Impact and evidence.** A fixture ending its tool-input fragments with
`{"location":"Pa` reproduced `JsonReaderException`, despite subsequently
providing `max_tokens` completion metadata and `message_stop`. The SDK's
[StreamedToolInput](../../anthropic-sdk-csharp/src/Anthropic/Core/StreamedToolInput.cs),
at line 18, explicitly identifies truncated and non-object fragments as legal
streaming outcomes and preserves the start block instead of throwing.
[MessageStreamingAggregationTest](../../anthropic-sdk-csharp/src/Anthropic.Tests/Services/MessageStreamingAggregationTest.cs)
also covers truncated input at line 775.

**High-level closure plan.** Assemble tool input tolerantly, preserve incomplete
provider data, and return completion metadata. Represent incomplete calls without
exposing them as executable calls with fabricated arguments. Preserve normal
assembly of complete argument objects.

**Worth the effort?** **Yes, high priority.** This is a documented response
condition. The implementation cost is moderate because returning partial output
must also avoid making incomplete calls appear executable.

### 3. Usage accounting loses streaming input counts and excludes cached input

**Conditions and behavior.** `message_start` contains input and cache counts,
while `message_delta` supplies only cumulative output tokens. The client ignores
start usage and replaces its usage object from the delta (client lines 227-246).
A fixture returned input `null`, output `99`, and total `99`.

Both response paths also exclude cached tokens from normalized input and total
counts (`AnthropicConverter.ToUsageDetails`, line 384). For uncached input `25`,
cache creation `7`, cache read `3`, and output `99`, the client reports input `25`
and total `124`; the SDK defines total input as `35`, making total usage `134`.

**Impact and evidence.** Usage reports undercount actual input and can lose all
input accounting in normal streams. Cached and reasoning counts also remain
absent from the standard `UsageDetails` properties consumed by
`ConversationService` for persistence. Cache counts retained only in
`AdditionalCounts` do not populate those standard properties.

The SDK's
[MessageContentAggregator](../../anthropic-sdk-csharp/src/Anthropic/Helpers/MessageContentAggregator.cs),
at line 58, preserves start usage when optional delta fields are omitted and
overwrites cumulative counters rather than adding them. Its
[Message](../../anthropic-sdk-csharp/src/Anthropic/Models/Messages/Message.cs)
documentation, at line 213, defines total input as the sum of uncached,
cache-creation, and cache-read tokens. Microsoft's `UsageDetails` contract also
requires cached input to be included in `InputTokenCount`.

**High-level closure plan.** Seed usage from `message_start`; overwrite cumulative
counters only when supplied. Include cached input in normalized totals, populate
standard cached and reasoning properties from their native counters, and retain
the cache-creation breakdown. Keep output tokens inclusive of reasoning rather
than adding reasoning tokens a second time.

**Worth the effort?** **Yes.** These are ordinary response shapes. The correction
is small and improves persisted usage as well as direct client results.

### 4. Hosted web-search errors discard otherwise valid responses

**Status (2026-12-02).** Closed by `c3ecf92`. See
[closure verification](#closure-verification-for-finding-4) for the implemented
behavior and regression results. The conditions and evidence below describe the
original reviewed revision.

**Conditions and behavior.** A `web_search_tool_result` contains the SDK's error
variant instead of a result list. The non-streaming client throws
`SimulacrumChatException` (client line 182), discarding accompanying assistant
text.

**Impact and evidence.** A `max_uses_exceeded` fixture reproduced the exception
even though the response contained an assistant explanation. The adapter itself
sets `MaxUses = 3`. Other SDK-defined errors include temporary unavailability,
throttling, and invalid input.

The error is a supported content variant in
[WebSearchToolResultBlockContent](../../anthropic-sdk-csharp/src/Anthropic/Models/Messages/WebSearchToolResultBlockContent.cs),
at line 62; the supported codes appear in
[WebSearchToolResultErrorCode](../../anthropic-sdk-csharp/src/Anthropic/Models/Messages/WebSearchToolResultErrorCode.cs).
This is distinct from a transport-level SSE error, which the SDK already raises
as an exception.

**High-level closure plan.** Return the search error as nonfatal content, retain
its native replay representation, and continue processing the assistant response.
Apply equivalent handling to streaming.

**Worth the effort?** **Yes.** Hosted search is already supported. This is a small
correction to its supported result union, including the adapter's own search-use
limit.

### 5. Hosted web-search transcripts are incomplete

**Conditions and behavior.** The model performs hosted search and the caller
retains or replays its response. Non-streaming conversion drops `server_tool_use`
(client line 137) while retaining the associated result. Streaming conversion
drops both the server invocation and search result: the event processor stores
them, but the client never emits corresponding content.

**Impact and evidence.** Fixtures confirmed a non-streaming replay containing a
search result with no corresponding server invocation, and a streamed response
exposing only answer text. This loses queries, results, and the complete
transcript needed for faithful replay or paused-turn continuation. A live API
rejection was not established.

The SDK's
[MessageContentAggregator](../../anthropic-sdk-csharp/src/Anthropic/Helpers/MessageContentAggregator.cs),
at line 160, preserves complete result blocks and assembles server-tool input.
Its aggregation tests cover server-tool input and complete web-search results.

**High-level closure plan.** Return hosted invocations and results using the
existing web-search content types. Preserve their native blocks, identifiers,
and original order in both response paths. Keep hosted invocations distinct from
client-executable function calls.

**Worth the effort?** **Yes when hosted search is used.** Moderate effort, with
direct relevance to an existing capability. This also supports correct handling
of paused hosted-tool turns.

### 6. Citation information is lost or mapped incorrectly

**Status (2026-12-02).** Closed by `7ef73ac`. See
[closure verification](#closure-verification-for-finding-6) for the implementation,
replay guarantees, and regression results. The conditions and evidence below
describe the original reviewed revision.

**Conditions and behavior.** Responses contain citations.

- Streaming collects citations but never returns them. Each citation delta also
  resets the accumulated list (`AnthropicEventProcessor`, line 130), leaving
  only the last newly received citation.
- Non-streaming replay representations omit native citations, including
  encrypted web-search indices (`AnthropicConverter.ToTextContent`, line 521).
- Source block indices are placed into `TextSpanAnnotatedRegion`, whose indices
  refer to characters in the assistant's text (`ToAIAnnotation`, line 441).
- Document citation titles are lost because conversion reads `Title` without
  using `DocumentTitle` (`ToAIAnnotation`, line 434).

**Impact and evidence.** Fixtures confirmed missing streamed citations and a
document citation mapped to answer-character span `[1, 2)` with a missing title.
Callers lose attribution, replay data, or receive misleading highlighting
coordinates.

The SDK's
[MessageContentAggregator](../../anthropic-sdk-csharp/src/Anthropic/Helpers/MessageContentAggregator.cs),
at line 143, preserves start citations and appends citation deltas.
[CitationsSearchResultLocation](../../anthropic-sdk-csharp/src/Anthropic/Models/Messages/CitationsSearchResultLocation.cs)
defines block indices as locations in the source's content array.
[TextCitation](../../anthropic-sdk-csharp/src/Anthropic/Models/Messages/TextCitation.cs)
exposes document titles separately. Microsoft's `TextSpanAnnotatedRegion`
contract defines character indices into the associated answer content.

**High-level closure plan.** Accumulate and expose every citation, retain native
citation data for replay, and map titles and source metadata correctly. Leave
answer spans unspecified when the protocol provides only source locations.
Preserve streamed text without duplicating it when adding completed annotations.

**Worth the effort?** **Yes for citation-enabled usage.** Moderate effort.
Prioritize preserving citations before adding richer presentation metadata.

### 7. Two known stop reasons become ordinary completion

**Status (2026-12-02).** Closed in the verified, uncommitted working tree. See
[closure verification](#closure-verification-for-finding-7) for the implemented
contract, regression coverage, and test results. The conditions and evidence
below describe the original reviewed revision.

**Conditions and behavior.** The API returns `model_context_window_exceeded` or
`pause_turn`. Both currently map to `ChatFinishReason.Stop`, and the native reason
is not retained (`AnthropicConverter.ToChatFinishReason`, line 411).

**Impact and evidence.** The first indicates truncation; the second indicates a
resumable, unfinished turn. Fixtures confirmed both become `stop`, so callers
cannot distinguish these outcomes from ordinary completion. The SDK's
[Message](../../anthropic-sdk-csharp/src/Anthropic/Models/Messages/Message.cs)
documentation, at line 145, describes both meanings and continuation of paused
turns by sending the response back as-is.

**High-level closure plan.** Map context-window exhaustion to `Length` and expose
`pause_turn` distinctly. Keep automatic continuation separate from this
correction; faithful continuation also depends on preserving hosted-tool blocks.

**Worth the effort?** **Yes for preserving the distinction.** Small effort.
Automatic paused-turn continuation is a larger feature and can be deferred.

### 8. Content supplied in block-start events is ignored

**Status.** Closed on 2026-12-02; see [closure verification for finding 8](#closure-verification-for-finding-8).
Initial text and client-tool input were already preserved and covered by regression
tests. This correction completes initial thinking and signature handling. The
conditions below describe the original reviewed revision.

**Conditions and behavior.** A text or thinking block begins with content already
present in `content_block_start`. Builders start empty, and the client emits only
delta content. An initial-only text fixture returned an empty response.

**Impact and evidence.** Initial content is lost rather than combined with
subsequent deltas. The SDK explicitly tests initial-only text and initial text
followed by deltas in
[MessageStreamingAggregationTest](../../anthropic-sdk-csharp/src/Anthropic.Tests/Services/MessageStreamingAggregationTest.cs),
at lines 118 and 164. Its aggregator includes initial text, thinking, and
signatures when assembling blocks.

**High-level closure plan.** Seed accumulated content and signatures from start
blocks, emit initial display content once, and retain initial tool input when no
replacement fragments arrive.

**Worth the effort?** **Low priority, but worthwhile alongside streaming fixes.**
Standard Anthropic streams commonly start with empty text; the risk is more
relevant to compatible hosts. There is no evidence from this review about its
frequency on deployed hosts.

### 9. Premature stream termination is treated as successful enumeration

**Status.** Closed on 2026-12-02; see [closure verification for finding 9](#closure-verification-for-finding-9).
The conditions below describe the original reviewed revision.

**Conditions and behavior.** The response body ends before `message_stop` without
producing an SDK exception. The client returns normally with partial updates.
Conversation streaming then aggregates and appends that partial response as
successful output.

**Impact and evidence.** A fixture returned `"partial"` with no finish reason or
usage and no exception. This can silently promote interrupted output into
completed history. The SDK's
[SseAggregator](../../anthropic-sdk-csharp/src/Anthropic/Helpers/SseAggregator.cs),
at line 61, rejects source exhaustion without its terminal event.
[MessageStreamingAggregationTest](../../anthropic-sdk-csharp/src/Anthropic.Tests/Services/MessageStreamingAggregationTest.cs)
covers the missing-end-event condition at line 87. The adapter uses raw streaming
enumeration rather than that validating aggregator.

**High-level closure plan.** Track receipt of `message_stop` and report interrupted
completion when normal source exhaustion occurs before it. Preserve partial
updates already delivered to the caller. Intentional early disposal by a caller
should remain separate from normal source exhaustion.

**Worth the effort?** **Yes.** A small guard prevents incomplete responses from
silently entering completed history.

## Verification

The following targeted existing test run passed **60 tests**, with zero failures
or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~CloudToolResultTests' --verbosity quiet
```

Additional in-memory HTTP/SSE fixtures exercised optional delta usage, cached
totals, signed-thinking replay, text-block boundaries, hosted-search errors and
replay, streamed citations, truncated tool input, initial-only text, premature
EOF, both omitted stop reasons, and document citations. These used the actual
client and SDK with a local HTTP handler; they made no live API calls and added
no repository test files. Findings based on source inspection, such as the
per-delta citation-list reset and standard reasoning-count omission, are
identified as such in the evidence above.

## Closure verification for finding 4

Verified on 2026-12-02 at Simulacrum commit
`c3ecf92cd70b7a748cb85309d7ecdbe1df61e2da`, using Anthropic SDK 13.15.0.
The existing implementation and regression tests satisfy the closure plan; this
follow-up adds the closure record without additional production or test changes.

**Implemented behavior.** Both response paths use
`AnthropicConverter.ToWebSearchErrorContent` to return nonfatal `ErrorContent`.
Its `ErrorCode` is the provider's wire code, its `Message` is
`Hosted web search failed: {code}.`, and
`AdditionalProperties["anthropic.tool_use_id"]` retains the original identifier.
Its `RawRepresentation` is a `ContentBlockParam` created from the complete native
error block, preserving caller information and additional provider fields for
outbound replay through the existing raw-block conversion path.

Non-streaming responses retain the error at its original content position and
continue processing assistant text and completion metadata. Streaming responses
emit one assistant error update at `content_block_stop`, including the response
ID, model ID, and creation time, before reading subsequent events. Later text,
usage, and terminal completion metadata continue normally. Search error content
does not become an executable function call or cause additional requests.
HTTP failures, SSE error events, and cancellation still propagate through the SDK.
No public types or method signatures changed.

**Regression coverage.**
[AnthropicHostedWebSearchErrorTests](../tests/Core.Tests/Converters/AnthropicHostedWebSearchErrorTests.cs)
uses the actual client and SDK with local HTTP/SSE fixtures to verify:

- Both response paths for all six supported codes: `invalid_tool_input`,
  `unavailable`, `max_uses_exceeded`, `too_many_requests`, `query_too_long`, and
  `request_too_large`.
- Text and whitespace around errors, error-only responses, multiple errors,
  distinct tool-use identifiers, and original content order.
- Response IDs, model IDs, timestamps, usage, and `end_turn`/`max_tokens`
  completion metadata, with JSON-equivalent native error blocks after streaming
  aggregation and outbound replay.
- Controlled SSE delivery proving one error update at block completion without
  waiting for later text or terminal metadata.
- Successful and empty non-streaming search results, including annotations and
  encrypted result data, and the unchanged `MaxUses = 3` configuration.
- HTTP and SSE failures and cancellation, including streaming failures and
  cancellation after an error has already been emitted, with no extra requests
  caused by content-level search errors.

**Verification result.** The following command passed **161 tests**, with zero
failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~AnthropicHostedWebSearchErrorTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~AnthropicUsageAccountingTests|FullyQualifiedName~StreamingResponseExtensionsTests' --verbosity quiet
```

This verification made no live API calls. It establishes native error-block
replay fidelity; complete hosted-search transcripts, successful streaming search
results, and paused-turn continuation remain separate work under finding 5.

## Closure verification for finding 6

Verified on 2026-12-02 with implementation commit
`7ef73acde73df810659b8e1bd5306ad9d8005a1b`, using Anthropic SDK 13.15.0 and
Microsoft.Extensions.AI.Abstractions 11.0.1. All four citation defects in finding
6 are closed. Public types, method signatures, and package versions are unchanged.

**Implemented behavior.** `AnthropicConverter` returns every citation in provider
order with its title (falling back to `DocumentTitle`), cited-text snippet, file
identifier, and absolute web URL or search-result source URI where available.
Unparseable search-result sources remain in `anthropic.source` metadata and native
data. `AnnotatedRegions` is null for all five variants: the provider's coordinates
refer to source locations and do not establish character spans in the answer.
Each annotation retains its original SDK `TextCitation` and `anthropic.citation_type`.
Applicable document, character, page, block, and search-result indices retain their
original `long` values in `anthropic.*` metadata; web citations retain
`anthropic.encrypted_index`.

Each converted text block carries a `ContentBlockParam` created with
`TextBlockParam.FromRawUnchecked(textBlock.RawData)`. This preserves the complete
native citation JSON, encrypted indices, additional provider fields, and the
distinction between absent, null, and empty citation arrays. Outbound conversion
uses the existing raw-block replay path.

Streaming seeds text and citations from the start block, appends every citation
delta without deduplication, and copies the native start block at completion.
Only accumulated text is replaced unless citation deltas arrived, in which case
the complete citation list is also replaced. Initial text and subsequent text
deltas are emitted exactly once; citation deltas do not produce display updates.
Every relevant text block emits one empty `TextContent` with its completed
annotations and native replay block at `content_block_stop`, before reading later
text or terminal events. Text fragments and completion content carry the original
`anthropic.content_block_index`. Response IDs, model IDs, creation times, usage,
and terminal completion behavior are preserved.

`ToChatResponseWithRawRepresentation` protects tagged text from SDK coalescing
using internal wrappers with no provider SDK dependency. Within each assembled
message it groups content by response ID and block index, replacing a completed
group at its first content position with one ordinary `TextContent`. That content
contains concatenated display text and the completion marker's annotations and
native representation. Incomplete groups restore their original fragments.
Inputs are enumerated once and supplied updates are not mutated. Signed reasoning
preservation and SDK aggregation of untagged content continue unchanged.

**Replay guarantees and regression coverage.**
[AnthropicCitationTests](../tests/Core.Tests/Converters/AnthropicCitationTests.cs)
uses the actual client and SDK with local HTTP/SSE fixtures and captured follow-up
requests. It verifies all five citation variants in both response paths, multiple
start citations, interleaved text and citation deltas, repeated citations, null
titles and file IDs, unparseable sources, indices above `int.MaxValue`, and
additional native fields. Fixtures cover initial-only text, initial text followed
by deltas, cited empty and whitespace blocks, mixed cited and uncited blocks,
signed thinking and hosted-search errors between text blocks, and response metadata.

Native text blocks remain JSON-equivalent after conversion, repository streaming
aggregation, and outbound replay, including encrypted indices and absent/null/empty
citation arrays. Each completed text block replays once at its original block
position, without additional display-fragment blocks. Controlled SSE delivery
proves annotations arrive at block completion before later text or terminal
events. An actual `Conversation` streaming turn followed by another request proves
its citation-bearing history also replays each completed block once.
[StreamingResponseExtensionsTests](../tests/Core.Tests/StreamingResponseExtensionsTests.cs)
add coverage for single enumeration, input immutability, first content positions,
message and response boundaries, incomplete fragments, and signed reasoning.
Standard SDK aggregation preserves visible text and annotations; faithful native
streamed replay uses the repository helper, as existing conversation code does.

**Verification results.** The required Core command passed **204 tests**, and the
required AI command passed **15 tests**. Both runs had zero failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~AnthropicCitationTests|FullyQualifiedName~AnthropicHostedWebSearchErrorTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~AnthropicUsageAccountingTests|FullyQualifiedName~StreamingResponseExtensionsTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --no-restore --filter 'FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --verbosity quiet
```

Verification made no live API calls. Citation enablement, complete hosted-search
transcripts, inferred highlighting, persisted SDK replay state, and initial
thinking/tool content handling remain outside this change. Initial text handling
is included because displayed text must match citation-bearing replay blocks;
the broader block-start work in finding 8 remains separate.

## Closure verification for finding 7

Verified on 2026-12-02 in the uncommitted working tree based on Simulacrum commit
`14acc52e62553d9d6c5e451ee47ec45b1e802b28`, using Anthropic SDK 13.15.0 and
Microsoft.Extensions.AI.Abstractions 11.0.1. The verified implementation changes
are in [AnthropicConverter](../src/Clients/Anthropic/Messages/AnthropicConverter.cs)
and [AnthropicMessagesChatClient](../src/Clients/Anthropic/Messages/AnthropicMessagesChatClient.cs),
with new [AnthropicStopReasonTests](../tests/Core.Tests/Converters/AnthropicStopReasonTests.cs)
and additions to [ConversationStreamingTests](../tests/AI.Tests/Chat/ConversationStreamingTests.cs).
This review records their closure after verification. No new commit was created;
public types, method signatures, and package versions are unchanged.

**Implemented behavior.** Both response paths map
`model_context_window_exceeded` to `ChatFinishReason.Length` and `pause_turn` to
the custom `new ChatFinishReason("pause_turn")`. The existing `end_turn`,
`stop_sequence`, `max_tokens`, `tool_use`, and `refusal` mappings are preserved.
Null remains null, and unknown strings retain the fallback to `Stop`.

Every supplied non-null native reason is retained as the exact SDK `Raw()` string
in response-scoped `AdditionalProperties["anthropic.stop_reason"]`; the key is
omitted when no non-null reason is available. Streaming retains the latest
non-null `message_delta` reason in enumeration-local state. Repeated reasons do
not duplicate completion metadata, and later null or omitted reasons preserve
the last supplied value. The existing `message_stop` terminal update emits its
normalized finish reason and native string together, alongside usage, response
ID, model ID, and creation time.

Standard SDK aggregation and `ToChatResponseWithRawRepresentation` both preserve
the finish reason and native string on the assembled response. The metadata is
not copied to content blocks or message history, and the repository aggregation
helper required no changes. Available text and metadata are returned without
throwing or issuing additional requests because of either corrected outcome.
Both methods document this finish-reason contract.

**Regression coverage.** `AnthropicStopReasonTests` adds **27 cases** using the
actual adapter and SDK with local HTTP/SSE fixtures. Coverage includes all seven
known reasons through both response paths, exact native strings, null and omitted
reasons, an unknown string, streams without reason deltas, repeated deltas,
replacement by the latest non-null reason, later null/omitted reasons, and
consecutive enumerations of the same enumerable without state leakage.
Assertions verify terminal-only completion metadata, both aggregation paths,
text, IDs, timestamps, usage including cache and reasoning counts, response
scoping, and request counts.

`ConversationStreamingTests` adds **2 parameterized cases** using the existing
fake-client pattern. Both corrected outcomes survive in `LastTurnResponses`
with their native reason and available content/metadata. Streaming makes one
client call even with `AutoInvokeTools` enabled and does not automatically
continue either outcome.

**Verification results.** The required Core command passed **231 tests**, and the
required AI command passed **17 tests**. Both runs had zero failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~AnthropicStopReasonTests|FullyQualifiedName~AnthropicCitationTests|FullyQualifiedName~AnthropicHostedWebSearchErrorTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~AnthropicUsageAccountingTests|FullyQualifiedName~StreamingResponseExtensionsTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --no-restore --filter 'FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --verbosity quiet
```

Verification made no live API calls. Automatic paused-turn continuation,
hosted-tool transcript repair under finding 5, and conversation completion-policy
changes remain separate work.

## Closure verification for finding 8

Verified on 2026-12-02 in the uncommitted working tree based on Simulacrum commit
`5c0c44ec149590e150ce6055f84a59972f586421`, using the resolved Anthropic SDK
13.15.0 and Microsoft.Extensions.AI.Abstractions 11.0.1 packages. The verified
implementation changes are in
[AnthropicEventProcessor](../src/Clients/Anthropic/Messages/AnthropicEventProcessor.cs)
and [AnthropicMessagesChatClient](../src/Clients/Anthropic/Messages/AnthropicMessagesChatClient.cs),
with new [AnthropicBlockStartTests](../tests/Core.Tests/Converters/AnthropicBlockStartTests.cs).
Finding 8 is closed. Public types, method signatures, metadata keys, package
versions, and the existing aggregation and replay helpers are unchanged.

**Implemented behavior.** Thinking accumulation starts with `ThinkingBlock.Thinking`
and `ThinkingBlock.Signature`; subsequent thinking and signature deltas append in
arrival order, preserving whitespace exactly. A nonempty initial thinking string
emits one assistant `TextReasoningContent` update at `content_block_start`, with
the current response ID, model ID, and creation time. The length check includes
whitespace-only thinking. Initial display content has neither `ProtectedData` nor
`RawRepresentation`.

At `content_block_stop`, the existing signed completion update carries the exact
initial-plus-delta thinking and signature in its native replay block and the full
signature in `ProtectedData`. Its display text remains empty, avoiding duplicate
reasoning. Empty thinking starts emit no initial display update; signature-only
starts retain their signed completion representation. Each completed signed block
remains independent through repository aggregation and outbound replay.

Initial text display and citation completion markers retain their existing
behavior. Client-tool input remains unchanged: absent or empty fragments retain
start input, usable JSON-object fragments replace it, and unusable fragments
return diagnostic errors alongside completion metadata.

**Regression coverage.** `AnthropicBlockStartTests` adds **14 cases** using the
actual adapter and SDK with local HTTP/SSE fixtures. Regressions were added and
observed failing before the production correction. They verify initial-only signed
thinking, ordinary and Unicode whitespace-only thinking, thinking and signature
deltas appended to initial values, empty starts, signature-only starts, and empty
starts followed by deltas. Assertions cover unsigned display updates, empty signed
completion text, exact native thinking/signature JSON, both standard SDK and
repository aggregation, response metadata, terminal usage, and finish reasons.

Mixed-block fixtures verify multiple thinking blocks, text, redacted thinking,
signature-only thinking, and a client tool retaining its start input. Captured
follow-up requests prove each completed signed block replays once in order with
its own thinking and signature. An actual streamed `Conversation` turn verifies
the same behavior through conversation history and a tool-result follow-up.
Controlled SSE delivery proves initial reasoning arrives before further deltas
or block completion, and signed completion arrives at block stop before terminal
metadata is supplied. Existing citation and tool-input tests verify the
already-correct behavior remains intact.

**Verification results.** The approved Core command passed **245 tests**, including
all 14 new cases, and the approved AI command passed **17 tests**. Both runs had
zero failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~AnthropicBlockStartTests|FullyQualifiedName~AnthropicStopReasonTests|FullyQualifiedName~AnthropicCitationTests|FullyQualifiedName~AnthropicHostedWebSearchErrorTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~AnthropicUsageAccountingTests|FullyQualifiedName~StreamingResponseExtensionsTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --no-restore --filter 'FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --verbosity quiet
```

Verification made no live API calls. Hosted server-tool transcript repair remains
finding 5, and premature-stream termination remains finding 9.

## Closure verification for finding 9

Verified on 2026-12-02 in the uncommitted working tree based on Simulacrum commit
`e83a20a08d3bc1b4dcdcf6cee4ee5d846fce96cd`, using the resolved Anthropic SDK
13.15.0 and Microsoft.Extensions.AI.Abstractions 11.0.1 packages. The production
change is confined to
[AnthropicMessagesChatClient](../src/Clients/Anthropic/Messages/AnthropicMessagesChatClient.cs).
Finding 9 is closed. Public signatures, types, metadata keys, and package versions
are unchanged; no commit was created as part of this verification.

**Implemented behavior.** Each streaming enumeration starts with its own
`messageStopReceived = false`. Handling `RawMessageStopEvent` sets the flag before
emitting the existing terminal update. After normal SDK source exhaustion, a
missing flag first checks cancellation, then throws the exact
`SimulacrumChatException` with message
`Anthropic message stream ended before receiving message_stop.`, the client's
model, hosting provider, and null inner exception.

Already delivered updates remain available to the caller. Missing `message_stop`
does not synthesize finish reasons, usage, tool calls, or diagnostic completion
content, even if block completion or a finish-reason/usage delta was received.
Valid streams preserve the existing terminal update and both aggregation paths;
`message_stop` without a finish-reason delta completes with a null finish reason.
The adapter continues enumerating the SDK source after `message_stop`, preserving
later source errors and normal resource cleanup.

The guard runs after the loop, outside cleanup logic. Caller `break` and explicit
enumerator disposal therefore release the response content and body without
reporting premature EOF. SDK SSE errors, the original body-read exception, and
the SDK's original linked-token cancellation exception propagate unchanged.
The existing `Conversation` rollback and `ConversationService` persistence
sequencing required no production changes.

**Regression coverage.**
[AnthropicStreamTerminationTests](../tests/Core.Tests/Converters/AnthropicStreamTerminationTests.cs)
adds **20 cases**, using the actual adapter and SDK with `ScriptedHttpHandler` and
local SSE fixtures. Coverage includes empty, ping-only, start-only, mid-text,
completed-block, and finish-reason/usage-delta EOF; deferred usable or unusable
tool input; valid completion with and without a finish-reason delta; early break
and explicit disposal; cancellation and transport/SSE errors; continued source
enumeration after `message_stop`; and alternating complete/incomplete enumerations
of the same enumerable with exactly one request per enumeration. Controlled
streams and ten-second bounded waits prove `"partial"` arrives while the body is
open and the pending next move throws only when EOF is supplied.

[ConversationStreamingTests](../tests/AI.Tests/Chat/ConversationStreamingTests.cs)
adds **6 cases** establishing a successful baseline turn before each EOF boundary.
Partial updates reach callers, the interrupted user/assistant turn is rolled
back, prior messages and `LastTurnResponses` retain their identities, and
`UpdatedAt` stays unchanged. A subsequent successful turn works, and its captured
request contains only prior completed history and the new user message.
[ConversationServiceUsageTests](../tests/AI.Tests/Chat/ConversationServiceUsageTests.cs)
adds **6 cases** verifying stored messages, message properties, and conversation
metadata survive interruption with no usage records. Recovery persists its user
and assistant messages and normalized cache/reasoning usage exactly once.

The eight initial Core EOF regressions and twelve AI rollback/persistence
regressions were observed failing before the guard because no exception was
thrown. The broader suite also exposed a missing final SSE blank-line delimiter
in the existing Anthropic `CloudToolResultTests` reply fixture. That fixture now
terminates its final `message_stop` event so the SDK emits it; its request-mapping
assertions are unchanged.

**Verification results.** The approved Core command passed **265 tests**, including
all 20 new termination cases, and the approved AI command passed **31 tests**,
including all 12 new integration cases. The suites ran sequentially and both had
zero failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --no-restore --filter 'FullyQualifiedName~AnthropicStreamTerminationTests|FullyQualifiedName~AnthropicBlockStartTests|FullyQualifiedName~AnthropicStopReasonTests|FullyQualifiedName~AnthropicCitationTests|FullyQualifiedName~AnthropicHostedWebSearchErrorTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~AnthropicUsageAccountingTests|FullyQualifiedName~StreamingResponseExtensionsTests' --verbosity quiet

dotnet test tests/AI.Tests/AI.Tests.csproj --no-restore --filter 'FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests|FullyQualifiedName~ConversationServiceUsageTests' --verbosity quiet
```

Verification made no live API calls. Broader protocol validation and hosted
server-tool transcript repair under finding 5 remain outside this correction.

## Covered behavior and exclusions

- Normal tool-argument assembly and signed streaming-thinking replay are covered
  by existing tests. The streaming replay path retains complete signed blocks
  through `ToChatResponseWithRawRepresentation`; it should not be reported as
  missing.
- Redacted thinking has explicit handling in both response paths.
- Initial thinking and signatures are preserved through display, aggregation,
  and native replay; finding 8 records the correction and verification.
- SDK handling already skips pings, raises SSE error events, and propagates
  cancellation. These are not missing client branches.
- The adapter maps all seven known stop reasons and preserves their native
  strings as response metadata; finding 7 records the correction and verification.
- Web fetch, code execution, tool search, uploads, and beta-only response blocks
  require capabilities this adapter does not enable. They are feature limits,
  not current reachable response-handling defects. Adding those capabilities
  would require their associated response support.
- Optional SDK metadata without a demonstrated correctness requirement is not
  counted as a defect merely because it lacks a generic representation.
- Hypothetical future variants and unverified live API failures are not counted
  as additional findings.

The recommendations address demonstrated conditions. This review does not
establish their production frequency or propose general protocol hardening for
unspecified malformed responses.
