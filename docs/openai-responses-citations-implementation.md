# Issue #4: Citation preservation and replay — 2026-12-02

Issue #4 in the [OpenAI Responses review](openai-responses-response-review.md#4-citation-conversion-breaks-replay-and-loses-metadata)
is implemented and verified. Both response paths retain citation metadata and
support captured follow-up replay. OpenAI SDK **2.15.0**, Microsoft.Extensions.AI
**11.0.1**, and public signatures remain unchanged.

## Implementation and replay contract

[OpenAIResponsesConverter](../src/Clients/OpenAI/Responses/OpenAIResponsesConverter.cs)
retains each output-text `ResponseContentPart` in `TextContent.RawRepresentation`
and each `ResponseMessageAnnotation` in `AIAnnotation.RawRepresentation`, by
reference. It preserves annotation order and duplicates. URL citations expose
their URL, title, and unchanged SDK start/end indices in a
`TextSpanAnnotatedRegion`. File citations expose `FileId` and `Title = Filename`.
File citations and file paths retain integer `openai.responses.annotation_index`
and wire subtype `openai.responses.citation_type` (`file_citation` or `file_path`).

Native text parts remain authoritative on replay. If the native part is removed,
native annotations take precedence over generic reconstruction. Generic URL
citations require a nonempty title and complete nonempty spans with
`0 <= start < end <= text.Length`; each usable span produces an SDK annotation.
Generic file citations require a file ID, filename/title, and nonnegative integer
annotation index. File paths require an explicit `file_path` subtype, file ID,
and index; the SDK path model has no filename field. Missing or invalid metadata
is omitted while usable text and annotations survive. Citation-bearing text is
never trimmed. When all native data is discarded, uncited text retains the
existing request conversion behavior: trailing whitespace is trimmed and empty
or whitespace-only parts are omitted. Exact native replay preserves these parts.

[OpenAIResponsesChatClient](../src/Clients/OpenAI/Responses/OpenAIResponsesChatClient.cs)
tags text deltas and completion carriers with integer
`openai.responses.output_index` and `openai.responses.content_index`. Every
output-text part completes once from `response.output_item.done`, including
uncited, empty and whitespace-only parts. The carrier retains the native part,
annotations, and exact text under `openai.responses.completed_text`. Its display
text is empty when deltas already supplied text; otherwise the completed text is
published once. Redundant item completions do not repeat text, citations or
refusals. Annotation-added, text-done, content-part-done and terminal output copies
do not publish completion content. Late text deltas for a completed text part
are ignored. Refusal and terminal failure behavior from issues #1–#3 remains.

[StreamingResponseExtensions](../src/Core/StreamingResponseExtensions.cs)
uses common AI content wrappers to group OpenAI text by provider, response ID,
output index and content index within each message. Completed fragments become
one `TextContent` at the first completion carrier's position with authoritative
completed text, original native objects and annotation references, and cloned
additional properties. This preserves completed content-part order alongside
refusals. Uncompleted fragments retain their original objects and positions.
Updates are enumerated once and are not mutated. Anthropic placement at the
first fragment, signed reasoning, and Llama raw framing remain unchanged. Core
gains no OpenAI SDK reference.

Ordinary SDK aggregation remains suitable for display. Exact OpenAI text-part
association and replay require `ToChatResponseWithRawRepresentation()`, also
used by in-memory `Conversation`. The XML comments document these metadata and
replay contracts. No Conversation production changes were needed.

## Regression evidence

[OpenAIResponsesCitationTests](../tests/Core.Tests/Converters/OpenAIResponsesCitationTests.cs)
adds **36 Core cases**, and
[StreamingResponseExtensionsTests](../tests/Core.Tests/StreamingResponseExtensionsTests.cs)
adds **6 Core cases**.
[ConversationCitationTests](../tests/AI.Tests/Chat/ConversationCitationTests.cs)
adds **13 AI cases**. They use the real SDK and adapter with the existing injected
client, `ScriptedHttpHandler`, shared in-memory JSON/SSE fixtures, and controlled
streams for cancellation and disposal. No live API calls were made.

Coverage includes URL `[0,7)` replay; filenames and file indices; file-path
subtypes; native part and annotation identity; repeated annotations; mixed
citation types; Unicode and trailing whitespace; multiple output items and
content parts; interleaved fragments; response, message and provider boundaries;
missing deltas; incomplete fragments; redundant annotation and completion events;
single enumeration; and no mutation of input updates. Captured second requests
exercise all four streaming/non-streaming initial and follow-up combinations
with native data intact, native text parts removed, and native annotations also
removed. Generic reconstruction covers multiple spans and omission of missing
filenames, indices, titles, file IDs, incomplete spans and invalid spans.

Real conversations assert native committed messages, `LastTurnResponses`, usage
and timestamps, followed by captured replay. Provider failures before and after
citation completion, including a late failure after terminal completion, roll
back history and preserve prior responses. Cancellation and early disposal on
both sides of citation completion dispose the provider stream and permit a
successful recovery request containing prior citations.

The mixed-content refusal fixture now uses the actual plain-text content index
`2`. Its completion assertion includes the new uncited native text carrier while
retaining refusal, text, usage and finish-reason assertions.

All new regression selections were run before production edits:

| Before-fix selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| New Core citation and OpenAI aggregation cases | 2 | 40 | 0 |
| New AI conversation citation cases | 0 | 13 | 0 |
| Existing Core selection, including Anthropic citations | 433 | 0 | 0 |
| Existing AI selection | 55 | 0 | 0 |

Failures demonstrated null-filename replay exceptions, missing native objects
and completion carriers, incorrect text-part grouping, duplicated completion
content, and trailing-whitespace loss before span assertions. The two existing
passes within the new Core selection covered an incomplete fragment without an
item completion and the provider association boundary. Initial post-edit runs
also exposed fixture assumptions about uncited fallback trimming, SDK newlines
between messages, and a marker delta incorrectly targeting an already completed
part; those fixtures were corrected before the final selection below.

Commands ran sequentially from the repository root. TRX files are outside the
repository in `$env:TEMP\simulacrum-openai-responses-citations`:

```powershell
# Before production edits:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesCitationTests|FullyQualifiedName~StreamingResponseExtensionsTests.OpenAITextParts' --logger 'trx;LogFileName=core-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-citations" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter FullyQualifiedName~ConversationCitationTests --logger 'trx;LogFileName=ai-before.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-citations" --verbosity quiet
dotnet test tests/Core.Tests/Core.Tests.csproj --filter '(FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests|FullyQualifiedName~AnthropicCitationTests)&FullyQualifiedName!~StreamingResponseExtensionsTests.OpenAITextParts' --logger 'trx;LogFileName=core-baseline.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-citations" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationIncompleteTests|FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests' --logger 'trx;LogFileName=ai-baseline.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-citations" --verbosity quiet

# Final implementation, including both approved baseline selections:
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~OpenAIResponsesIncompleteTests|FullyQualifiedName~OpenAIResponsesFailureTests|FullyQualifiedName~OpenAIResponsesRefusalTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~ReasoningResponseTests|FullyQualifiedName~ReasoningConverterTests|FullyQualifiedName~OpenAIResponsesToolResultTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests|FullyQualifiedName~AnthropicCitationTests|FullyQualifiedName~OpenAIResponsesCitationTests' --logger 'trx;LogFileName=core-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-citations" --verbosity quiet
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationIncompleteTests|FullyQualifiedName~ConversationRefusalTests|FullyQualifiedName~ConversationTests|FullyQualifiedName~ConversationStreamingTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationRollbackTests|FullyQualifiedName~ConversationCitationTests' --logger 'trx;LogFileName=ai-after.trx' --results-directory "$env:TEMP\simulacrum-openai-responses-citations" --verbosity quiet
git -c core.whitespace=cr-at-eol diff --check
```

Final results:

| Selection | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Core: 433 baseline + 42 new cases | 475 | 0 | 0 |
| AI: 55 baseline + 13 new cases | 68 | 0 | 0 |

The whitespace check passed. Captured replay retains text-part order, exact
native text, annotation subtypes, filenames, indices, spans and duplicates.
Acceptance is satisfied.

## SDK model references

SDK sources were inspected at `D:\Repos\openai-dotnet`, revision
`df2ac26b0f466aa022d5418833cdf70d86cfd40a`, matching the review's SDK revision:

- [UriCitationMessageAnnotation](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/UriCitationMessageAnnotation.cs): `Uri`, `StartIndex`, `EndIndex`, `Title`; constructor requires a URI and title.
- [FileCitationMessageAnnotation](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/FileCitationMessageAnnotation.cs): `FileId`, `Index`, `Filename`; constructor requires file ID and filename.
- [FilePathMessageAnnotation](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/FilePathMessageAnnotation.cs): `FileId`, `Index`; no filename field.
- [StreamingResponseOutputTextDeltaUpdate](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseOutputTextDeltaUpdate.cs): integer `OutputIndex` and `ContentIndex` with the text delta.
- [StreamingResponseOutputItemDoneUpdate](https://github.com/openai/openai-dotnet/blob/df2ac26b0f466aa022d5418833cdf70d86cfd40a/OpenAI.Responses/src/Generated/Models/StreamingResponseOutputItemDoneUpdate.cs): `OutputIndex` and the completed native item whose content order supplies content indices.

Microsoft.Extensions.AI 11.0.1's `TextSpanAnnotatedRegion` exposes nullable
`StartIndex` and `EndIndex`, with inclusive start and exclusive end semantics.
The installed package XML documentation was read from
`D:\Packages\microsoft.extensions.ai.abstractions\11.0.1\lib\net10.0\Microsoft.Extensions.AI.Abstractions.xml`.

## Historical evidence and scope

The original review's **94 passing targeted tests**, with zero failures or skips,
remain separate historical evidence in the review. The issue #1–#3 verification
records and their counts remain unchanged. This implementation closes issue #4
and preserves the earlier fixes; issues #5–#8 and additional annotation/tool
capabilities remain separate work. Native preservation covers returned messages
and in-memory conversation history. There is no persistence migration or general
recovery once native data has been discarded.
