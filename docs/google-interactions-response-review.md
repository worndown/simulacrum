# Google response review findings

## Summary

This review covers the client's actual `generateContent` API, including streaming and response replay.

Reviewed revisions:

- Simulacrum: `815a64509941a5f79684055615d56dc2936e84c0`
- Google SDK: `d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb`, exactly matching the installed Google.GenAI 2.2.0 package.

Findings **#1, #2, #3, #4, #5, #6, #7, #8, and #9 are closed** by the approved implementations, verified on December 2, 2026. The original evidence and closure contracts are recorded below.

## Findings to document

1. **Blocked prompts and content-free completions lose their status.**  
   Before the fix, `PopulateResponseContents` read completion metadata only when the first candidate had a non-null `Content`. It also ignored `PromptFeedback`, which the SDK explicitly documents for blocked requests with no candidates. Local probes returned empty streaming responses marked `Stop` for both blocked prompts and candidates containing `SAFETY` without content; usage was also lost. An empty `Content` object already passed the guard—the omission/null case triggered this gap.  
   **Closed:** Candidate finish reasons and supplied diagnostics are now processed independently of content. Missing/null/empty candidate lists with native prompt feedback produce `ContentFilter`, including unknown, unspecified, null, and missing block reasons. Content-free candidates retain the existing finish-reason mapping and return empty assistant content. Supplied native diagnostics and usage survive both response paths and `Conversation.LastTurnResponses`. The regressions below pass.  
   **Worthwhile:** **Yes, high priority.** Small correction for documented response conditions.

2. **Premature stream exhaustion is reported as successful completion.**  
   Before the fix, complete SSE events ending before a terminal response could exhaust normally when SDK continuation could not recover the stream. The adapter then emitted its terminal update with a default `Stop`. A local HTTP/SSE probe containing only `"partial"` reproduced this behavior. `Conversation.CompleteStreamingAsync` accepted normal exhaustion and committed the response to history.

   **Closed:** After normal SDK enumeration and disposal, the adapter checks cancellation and requires independent provider completion evidence. The selected first candidate must supply a non-null finish reason other than `FINISH_REASON_UNSPECIFIED` or `CONTINUATION`, or non-null prompt feedback must accompany a missing/null/empty candidate list. Evidence accumulates across events. Incomplete streams throw `SimulacrumChatException` with the original model, hosting provider, null inner exception, and the exact message recorded below, before any terminal update or `UsageContent`. Already delivered content remains available; existing conversation rollback preserves history, last-turn responses, and timestamps. SDK continuation, original exceptions, and intentional early disposal remain intact. The regressions below pass.

   **Worthwhile:** **Yes, high priority.** Production frequency is unknown, but the guard is small and prevents incomplete conversation history.

3. **Multiple function calls without provider IDs can replay results under the wrong function name.**  
   Function-call IDs are optional in the SDK, and recorded Gemini calls omit them. Before the fix, the client represented every missing ID as `""`; request conversion stored function names in a dictionary keyed by that ID. For two different functions in one response, the second overwrote the first. A conversion-and-replay probe produced names `["second", "second"]` for results belonging to `first` and `second`.

   **Closed:** Every call occurrence with a null or empty native ID now receives a distinct opaque internal `CallId`; nonempty provider IDs remain verbatim. Original native parts, arguments, and thought signatures are retained. Content-level `google.function_call_id` stores the original nullable SDK ID on every call and survives JSON and SQLite persistence. Request conversion registers outstanding calls by internal identity before native replay, resolves each result to its function name and original provider ID, then consumes that binding. Duplicate outstanding identities and unmatched results throw `ArgumentException` with the offending ID and `messages` parameter before HTTP dispatch. Completed rounds can reuse IDs. The regressions below pass.

   **Worthwhile:** **Yes when multiple functions are available.** Moderate effort; incorrect result attribution can disrupt tool conversations. A single ID-less call works.

4. **Per-part trimming changes generated text and citation spans.**  
   Before the fix, both response paths called `Trim()` on ordinary and reasoning text. SDK recordings contain meaningful spaces at chunk boundaries and a newline-only chunk. An actual streaming probe returned `"helloworld"` from `"hello "` followed by `"world\n"`. A citation probe returned `"answer"` from `"  answer  "` while retaining span `[2,8)`, whose end exceeds the returned text length.  
   **Closed:** The shared response helper now passes every nonempty ordinary and reasoning text part directly to its AI content type. Whitespace-only parts, formatting, and stream boundaries remain exact through both aggregation helpers and conversation commits. The null/empty guard, native parts, thought signatures, signature-only reasoning entries, and content order retain their existing behavior. Citation indices stay unchanged: `[2,8)` selects `"answer"` from the preserved `"  answer  "`. The regressions below pass.  
   **Worthwhile:** **Yes, high priority.** Very small correction affecting ordinary streams.

5. **Usage is gated by content and finish reason, then overwritten by absent usage.**  
   Before the fix, usage conversion occurred inside the content guard and required a mapped finish reason. Streaming then assigned the resulting nullable usage on every event. Consequently, content-free responses lost usage, and a later metadata-only event could erase counts already received. An actual SDK/adapter SSE probe with a finish-bearing response followed by usage-only metadata returned null input, output, and total counts.  
   **Closed:** Every non-null usage object is now converted independently of content and finish status. Streaming retains the latest supplied object, leaves it unchanged for absent/null usage, and emits one terminal `UsageContent` after SDK enumeration completes. SDK cumulative counts are used without summing events again. That retention fix preserved existing missing-usage behavior and token-count conversion; finding #6 below corrects normalized output. The regressions below pass.\
   **Worthwhile:** **Yes.** Small correction to accounting and persisted usage. The trailing usage-only case was a local protocol fixture; its production frequency was not established.

6. **Normalized output counts exclude reasoning tokens.**  
   Google reports candidate and thought tokens separately. Microsoft's `UsageDetails` contract requires reasoning tokens to be included in `OutputTokenCount`. Before the fix, the converter copied only `CandidatesTokenCount`. A recorded Gemini response contains input `8`, candidate tokens `8`, thoughts `24`, and total `40`; conversion reported output `8` instead of `32`.\
   **Closed:** The shared converter now sums known candidate and thought counts as `long`, treating a missing component as zero. When both are missing/null, output remains `0` if prompt count exists (including zero), otherwise null. Native reasoning, provider total, cached input, and tool-use prompt counts remain intact. The recorded example now reports input/output/reasoning/total **8 / 32 / 24 / 40** in both completion modes, streaming aggregation, and conversation responses. Saved usage retains output **32** and reasoning **24**. The regressions below pass.\
   **Worthwhile:** **Yes.** Small correction affecting thinking models and downstream usage reporting.

7. **Attribution handling omits Google Search grounding and some citation responses.**  
   Hosted web search is already enabled by request conversion. Recorded Google Search responses contain sources, queries, supporting spans, and a search entry point in `GroundingMetadata`; before this implementation, the adapter ignored all of it. Legacy citation conversion additionally required text in the same response event and attached every citation to its first text part. A metadata-only citation probe emitted no attribution content.
   **Closed:** An invocation-local accumulator preserves every supplied first-candidate grounding/citation object, including empty snapshots. Google Search queries, web sources, titles, and entry points use informational search content. Valid grounding byte spans and legacy answer spans are attached to the correct ordinary parts/fragments; invalid or ambiguous associations retain spanless attribution and original metadata. Streaming publishes attribution only after successful SDK exhaustion and disposal. The repository aggregation helper restores original fragment positions, annotations, native parts, reasoning and signatures without mutating delivered updates. JSON and SQLite capture preserve attribution after native objects disappear, and follow-up requests omit search and attribution-only artifacts. The contract and verification below close finding #7.
   **Worthwhile:** **Yes for Google Search usage.** Moderate effort with recorded evidence. Metadata-only and multipart citation handling has lower demonstrated exposure and should accompany attribution work.

8. **Hosted code execution loses identifiers and output-free results.**  
   Before the fix, the adapter replaced matching SDK IDs on `ExecutableCode` and `CodeExecutionResult` with `"wants_call_id_here"`. It also dropped a result unless `Output` was non-null, although output is optional. A probe containing two identified executions returned the same placeholder for every retained item and omitted the output-free result.

   **Closed:** Nonempty provider IDs remain verbatim. Invocation-local FIFO matching correlates ID-less calls/results across a complete response or stream, including SDK continuation and recovery. Every supplied result, including `{}`, survives without stdout; supplied non-success outcomes retain their native code in `ErrorContent`. Serializable hosted payload metadata supports JSON/SQLite history replay with original provider IDs and signatures. The [contract and verification below](#closure-verification-for-finding-8) close finding #8.

   **Worthwhile:** **Yes when hosted code execution is used; otherwise lower priority.** Small-to-moderate effort. The demonstrated impact is transcript and correlation loss.

9. **Some finish reasons are classified inaccurately.**  
   Before this fix, `MALFORMED_FUNCTION_CALL` and `UNEXPECTED_TOOL_CALL` became `ToolCalls`, including a reproduced response containing no executable call. Every remaining reason became `ContentFilter`, including SDK-defined outcomes such as `OTHER` and `TOO_MANY_TOOL_CALLS`. This obscured the provider's actual cause. Existing conversation tool execution checks returned calls, so this classification alone did not establish accidental execution.\
   **Closed:** Genuine filtering outcomes map explicitly to `ContentFilter`; provider errors and future nonblank values retain their exact native string as custom finish reasons. Function calls promote only missing/null, `STOP`, or `FINISH_REASON_UNSPECIFIED` status to `ToolCalls`. Streaming accumulates call presence independently and uses the latest completion-bearing outcome, preserving the separate completion guard and SDK continuation/recovery. The [contract and verification below](#closure-verification-for-finding-9) close finding #9.\
   **Worthwhile:** **Lower priority.** Small effort, mainly benefiting diagnostics and caller retry decisions.

## Documentation and verification

The original review evidence distinguishes SDK recordings, SDK-documented response shapes, and synthetic local probes. The original probes used loaded production assemblies and local HTTP/SSE fixtures without source changes or live API calls. No production frequency was measured.

Implementation references:

- [Response adapter](../src/Clients/Google/Interactions/GoogleInteractionsChatClient.cs) and [finish/usage conversion](../src/Clients/Google/Interactions/GoogleInteractionsConverter.cs).
- SDK [prompt-feedback contract](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/types/GenerateContentResponse.cs), [candidate diagnostics](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/types/Candidate.cs), [response conversion and enumeration](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/Models.cs), and [continuation usage accumulation](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/ContinuationHelper.cs).
- [Blocked/content-free regressions](../tests/Core.Tests/Converters/GoogleInteractionsBlockedResponseTests.cs), [usage regressions](../tests/Core.Tests/Converters/GoogleInteractionsUsageTests.cs), [conversation regressions](../tests/AI.Tests/Chat/ConversationGoogleBlockedResponseTests.cs), and [shared JSON/SSE fixtures](../tests/Core.Tests/Utilities/GoogleInteractionsTestSupport.cs).
- [Stream termination regressions](../tests/Core.Tests/Converters/GoogleInteractionsStreamTerminationTests.cs) and [conversation rollback/recovery regressions](../tests/AI.Tests/Chat/ConversationGoogleStreamTerminationTests.cs).

Supplied diagnostics use existing response-level `AdditionalProperties`:

| Key | Value |
|---|---|
| `google.finish_reason` | Exact SDK wire string, including unknown values |
| `google.finish_message` | Original candidate message |
| `google.safety_ratings` | Native candidate `List<SafetyRating>` |
| `google.prompt_feedback` | Native `GenerateContentResponsePromptFeedback`, including reason, message, and ratings |

Only non-null SDK values are added; supplied empty strings and empty lists are retained. Streaming merges supplied diagnostic properties across events and attaches them to the terminal update. Later absent/null values leave earlier diagnostics unchanged. Native feedback and rating objects retain their references through both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()`.

Google.GenAI 2.2.0's Gemini response conversion omits candidate `finishMessage` and response `createTime`; the adapter exposes metadata supplied by the SDK. Gemini fixtures verify status, finish strings, native feedback/ratings, and usage. Injected Vertex SDK fixtures additionally verify original and empty finish messages. Both use `ScriptedHttpHandler` and fixed test credentials; no live API or credential-service calls occur.

For findings #1 and #5, the initial new regressions were run before production edits: Core had **16 passed / 71 failed** and AI had **76 passed / 26 failed**. After correcting SDK-specific fixture expectations and adding the remaining cases, that complete test set was also run against the unchanged reviewed revision and then against the implementation:

| Test group | Baseline passed / failed | Implemented passed / failed |
|---|---:|---:|
| `GoogleInteractionsBlockedResponseTests` | 7 / 88 | 95 / 0 |
| `GoogleInteractionsUsageTests` | 9 / 10 | 19 / 0 |
| Existing Core mapping, cloud tool-result, JSON, and streaming aggregation tests | 153 / 0 | 153 / 0 |
| `ConversationGoogleBlockedResponseTests` | 0 / 26 | 26 / 0 |
| Existing conversation usage and streaming disposal tests | 76 / 0 | 76 / 0 |

The existing response-mapping, cloud tool-result, and JSON selection accounts for **136 passed**; streaming aggregation adds **17 passed**. The earlier focused commands for findings #1 and #5 finished with **267 Core tests passed** and **102 AI tests passed**, with zero failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsBlockedResponseTests|FullyQualifiedName~GoogleInteractionsUsageTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleBlockedResponseTests|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests'
```

Verified scenarios include omitted/null/empty candidates; known/unknown/unspecified/missing block reasons; omitted/null/empty content; `SAFETY`, `STOP`, and `MAX_TOKENS`; absent finish status without filtering; complete native diagnostics and retention across metadata-free events; usage before finish status and in trailing usage-only events; replacement by the latest whole usage object; zero and missing counts; and partial text followed by content-free filtering with exactly one terminal finish update and one `UsageContent`.

Two actual SDK continuation requests forward the continuation token and retain final cumulative input/output/total counts of **15 / 5 / 20**, without adding per-event totals again. Both streaming aggregation helpers and conversation persistence retain the completed metadata. Ordinary text, null/empty function arguments, and signed function-call replay pass. Transport errors, mid-stream read failures, cancellation, and early disposal propagate without a synthesized terminal update.

### Premature stream exhaustion verification

The new termination tests and revised streaming expectations were run against unchanged production code first. The approved selections had **296 Core tests passed / 51 failed** and **109 AI tests passed / 8 failed**. After implementing the guard, the same commands ran sequentially and passed with **347 Core tests** and **117 AI tests**, with zero failures or skips:

| Test group | Before guard passed / failed | With guard passed / failed |
|---|---:|---:|
| `GoogleInteractionsStreamTerminationTests` | 31 / 49 | 80 / 0 |
| Revised blocked/content-free and usage regressions | 112 / 2 | 114 / 0 |
| Existing Core mapping, cloud tool-result, JSON, and streaming aggregation tests | 153 / 0 | 153 / 0 |
| `ConversationGoogleStreamTerminationTests` | 0 / 8 | 8 / 0 |
| Existing Google conversation, usage, streaming disposal, and tool-loop tests | 109 / 0 | 109 / 0 |

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractions|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogle|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationToolLoopTests'
```

The failure message is exactly:

```text
Google generateContent stream ended before receiving a terminal finish reason or blocked-prompt completion.
```

Completion is independent of content and the mapped finish reason. Empty streams, metadata/usage-only streams, content-free candidates, reasoning, and function calls cannot establish completion on their own. Omitted/null/unspecified finish status and unrecoverable `CONTINUATION` are rejected. Feedback accompanying candidates and terminal status on an ignored second candidate cannot establish completion. Content-free `STOP`, `MAX_TOKENS`, filtering reasons, and unknown supplied terminal reasons retain their existing classification. Empty feedback and feedback with missing/null/unspecified block reasons complete only when candidates are absent, null, or empty.

Nonterminal unspecified/continuation statuses cannot set the retained streaming finish reason. Content-derived `ToolCalls` remains available, but still needs independent provider completion. Unspecified status followed by `SAFETY` completes as `ContentFilter`; trailing metadata retains completion, diagnostics, and the latest supplied usage. Successful streams emit exactly one terminal update and one `UsageContent`.

Actual Google SDK fixtures verify recovery after checkpoint EOF and explicit `CONTINUATION`, unchanged request contents with forwarded tokens, delivered `firstsecond` text, and cumulative usage of **15 / 5 / 20**. Continued streams that ultimately exhaust are rejected, including repeated continuation tokens and the SDK's bounded retries of a repeated checkpoint token. Transport/read failures propagate without replacement; read failures after terminal evidence still produce no terminal update. Cancellation during reading, at EOF, and during SDK disposal takes precedence over the guard. Early break and explicit disposal skip validation and dispose resources without synthesizing completion.

Conversation tests cover interrupted first turns and turns following a successful baseline, with `AutoInvokeTools` enabled and disabled. Externally delivered partial content survives while `Messages`, `LastTurnResponses`, usage references, and `UpdatedAt` retain their prior state. Both streaming and non-streaming recovery complete successfully; captured recovery requests contain only completed baseline history and the recovery question. All verification uses local HTTP/SSE fixtures, the installed SDK, and fixed credentials without live API calls.

### Function-call correlation verification

The new correlation tests and revised regressions ran against unchanged production code first. The Core selection had **358 passed / 47 failed** and AI had **123 passed / 16 failed**. In particular, the two-function fixture reproduced wrong-name result replay, including reversed result order; ambiguous and unmatched histories were dispatched instead of rejected. SQLite's existing extension-property serialization already retained nullable provider-ID metadata. After implementation, all approved selections passed with **405 Core**, **139 AI**, and **32 SQLite** tests, with zero failures or skips:

| Test group | Before correlation fix passed / failed | With correlation fix passed / failed |
|---|---:|---:|
| `GoogleInteractionsFunctionCallCorrelationTests` | 2 / 41 | 43 / 0 |
| Retained Core Google, mapping, cloud result, JSON, and streaming tests | 356 / 6 | 362 / 0 |
| `ConversationGoogleFunctionCallCorrelationTests` | 0 / 16 | 16 / 0 |
| Retained Google conversation, usage, disposal, tool-loop, and accumulator caller tests | 123 / 0 | 123 / 0 |
| `StoreCrudTests` and `JournalLedgerTests`, including six new metadata round trips | 32 / 0 | 32 / 0 |

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractions|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogle|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationToolLoopTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests'
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --filter 'FullyQualifiedName~StoreCrudTests|FullyQualifiedName~JournalLedgerTests'
```

The installed Google.GenAI 2.2.0 SDK and local JSON/SSE fixtures verify different and repeated function names, mixed identified/ID-less calls, calls in separate stream events, reversed results, and completed rounds reusing IDs. Both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()` retain call identities, content metadata, original native parts, normalized arguments, and signatures. `StreamingFunctionCallAccumulator` retains the same call objects. JSON-restored responses retain identities and signatures and replay without native SDK objects. Generated internal IDs never appear in outbound calls or results.

The content-level extension property has the following contract:

| Key | Value |
|---|---|
| `google.function_call_id` | Original nullable SDK function-call ID, including null and empty strings |

The property is present on every converted function call, including identified calls. Native `Part.FunctionCall.Id` takes precedence when available; reconstructed calls use the property, accepting CLR strings/nulls and deserialized `JsonElement` strings/nulls. Invalid property values fail locally. The SDK collapses missing and explicit-null IDs to null, so both replay without an outbound ID. Explicit empty IDs replay as empty strings. Unmarked manually constructed calls use a nonempty `CallId` as the provider ID; an unmarked empty ID is omitted. A single legacy empty-ID call remains usable, but multiple outstanding empty IDs cannot be repaired automatically. Duplicate IDs are accepted only after their preceding result has consumed the binding, and an unmatched result never falls back to the last function name.

The six revised null/empty-argument checks now require a nonempty internal identity. The Google stale-result regression updates the matching call when changing a result ID; separate new cases verify unmatched-ID rejection. Conversation regressions run two tools once each through automatic invocation and manual streaming, preserve matching result identities, inspect follow-up names/provider IDs, and replay restored history without rerunning completed tools. SQLite CRUD and journal checkpoint/outcome round trips retain metadata, arguments, signatures, and matching result identities through reopen. No storage migration, public signature change, dependency change, or conversation production change was required. All verification uses local fixtures and fixed credentials without live API calls.

References: [Core correlation regressions](../tests/Core.Tests/Converters/GoogleInteractionsFunctionCallCorrelationTests.cs), [conversation correlation regressions](../tests/AI.Tests/Chat/ConversationGoogleFunctionCallCorrelationTests.cs), [SQLite CRUD regressions](../tests/Storage.Sqlite.Tests/StoreCrudTests.cs), and [journal regressions](../tests/Storage.Sqlite.Tests/JournalLedgerTests.cs).

### Text preservation verification

The new text regressions ran against unchanged production code first. After correcting fixture expectations for Gemini's wire `citationSources` field and the AI type's empty signature-only reasoning text, the Core suite had **6 passed / 56 failed** and the AI suite had **0 passed / 30 failed**, with zero skips. The failures reproduced trimming of ordinary and reasoning text, lost whitespace at stream boundaries, and altered conversation text. Removing the two `Trim()` calls made both suites pass:

| Test group | Before text fix passed / failed | With text fix passed / failed |
|---|---:|---:|
| `GoogleInteractionsTextPreservationTests` | 6 / 56 | 62 / 0 |
| `ConversationGoogleTextPreservationTests` | 0 / 30 | 30 / 0 |

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsTextPreservationTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleTextPreservationTests'
```

The approved Core/AI selections from **Function-call correlation verification** then passed with **467 Core tests** (405 retained plus 62 new) and **169 AI tests** (139 retained plus 30 new), with zero failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractions|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogle|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationToolLoopTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests'
```

The installed Google.GenAI 2.2.0 SDK and local JSON/SSE fixtures verify exact leading/trailing spaces, tabs, CRLF, multiline indentation, Unicode whitespace, wholly whitespace-only parts, and Unicode text. Ordinary and reasoning fragments `"hello "` followed by `"world\n"` aggregate to exactly `"hello world\n"`. Newline-only events and multiple parts within one event retain their ordered concatenation. Both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()` preserve the text and citation metadata; aggregation leaves source content lists, objects, native parts, and fragment text unchanged. The raw-preserving helper also retains the original reasoning entries for replay.

The citation reproduction preserves `"  answer  "`, title, URL, and span `[2,8)`, whose selected text is exactly `"answer"`, including after subsequent text and trailing metadata events. Null, empty, and missing text remain omitted; signed ordinary/reasoning text retains native text and signatures, and signature-only entries remain present in their original order. Conversation tests exercise both completion modes with `AutoInvokeTools` enabled and disabled, asserting exact ordinary text, reasoning, signatures, and citation spans in committed `Messages` and `LastTurnResponses`. Streaming exposes the original fragments and leaves them unchanged after the commit.

References: [Core text regressions](../tests/Core.Tests/Converters/GoogleInteractionsTextPreservationTests.cs), [conversation text regressions](../tests/AI.Tests/Chat/ConversationGoogleTextPreservationTests.cs), and [shared JSON/SSE fixtures](../tests/Core.Tests/Utilities/GoogleInteractionsTestSupport.cs). All verification uses fixed credentials and local fixtures without live API calls. Aggregation implementations, public signatures, dependencies, storage formats, and presentation code were unchanged. Broader citation association, metadata-only citations, grounding offsets, and request-side reasoning replay remain outside finding #4.

### Usage retention verification

Finding #5 remains **closed**. On December 2, 2026, two targeted regression additions passed against unchanged production code. The Core regression sends a content-free `STOP` with populated usage, followed by usage-only `{}`, explicit-null usage, and omitted usage. Both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()` retain the replacement empty object: input, output, total, cached input, reasoning, and additional counts are all absent. The stream emits exactly one terminal update containing one `UsageContent`.

The new conversation regression covers usage before finish and trailing usage with `AutoInvokeTools` enabled and disabled. The first sequence sends text with usage **10 / 2 / 12** and no finish, a content-free `STOP`, null usage, and omitted usage. The second sends text with `STOP` and usage **3 / 1 / 4**, usage-only **10 / 2 / 12**, null usage, and omitted usage. All four cases deliver and commit exactly `"  answer\n"`, retain `Stop` and final usage **10 / 2 / 12** in `LastTurnResponses`, and preserve cached input **3**, reasoning **4**, and tool-use prompt **5**. Each case emits one terminal `UsageContent` and makes one HTTP request.

The focused suites and the two approved Core/AI selections under **Text preservation verification** above passed with zero failures or skips:

| Test group | Passed | Failed | Skipped |
|---|---:|---:|---:|
| `GoogleInteractionsUsageTests` | 20 | 0 | 0 |
| `ConversationGoogleUsageTests` | 4 | 0 | 0 |
| Approved Core selection (467 retained plus 1 new) | 468 | 0 | 0 |
| Approved AI selection (169 retained plus 4 new) | 173 | 0 | 0 |

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsUsageTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleUsageTests'
```

The broader selections retained successful content-free, blocked-response, continuation, cancellation, read-failure, and early-disposal checks. At that stage, both continuation response paths reported cumulative usage **15 / 5 / 20**, confirming no double counting. Missing-usage defaults and partial/zero-count conversion remained successful. All verification used the installed Google SDK, fixed test credentials, and local JSON/SSE fixtures without live API calls. Public interfaces, dependencies, token-count conversion, and conversation production code were unchanged; reasoning-token normalization was still separate finding #6.

References: [Core usage regressions](../tests/Core.Tests/Converters/GoogleInteractionsUsageTests.cs), [conversation usage regressions](../tests/AI.Tests/Chat/ConversationGoogleUsageTests.cs), and [shared JSON/SSE fixtures](../tests/Core.Tests/Utilities/GoogleInteractionsTestSupport.cs).

### Reasoning-token normalization verification

Finding #6 is **closed**. On December 2, 2026, the new and updated usage tests ran against unchanged production code first. The focused Core usage suite had **63 passed / 36 failed**; the revised SDK recovery checks had **0 passed / 2 failed**. The combined Google conversation and conversation-service usage selection had **18 passed / 18 failed**. Failures reproduced output **8** instead of **32**, missing output on thoughts-only responses, exclusion of cumulative thoughts, and undercounted persisted usage. After updating the shared converter, the focused suites and both approved broader selections passed with zero failures or skips:

| Test group | Before normalization passed / failed | With normalization passed / failed |
|---|---:|---:|
| `GoogleInteractionsUsageTests` | 63 / 36 | 99 / 0 |
| Revised SDK checkpoint/continuation recovery checks | 0 / 2 | 2 / 0 |
| `ConversationGoogleUsageTests` | 0 / 16 | 16 / 0 |
| `ConversationServiceUsageTests` | 18 / 2 | 20 / 0 |
| Approved broader Core selection (468 retained plus 79 new) | — | 547 / 0 |
| Approved broader AI selection (173 retained plus 12 new Google cases and 20 service cases) | — | 205 / 0 |

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsUsageTests'
dotnet test tests/Core.Tests/Core.Tests.csproj --no-build --filter 'FullyQualifiedName~GoogleInteractionsStreamTerminationTests.SdkRecovery_CheckpointEofAndExplicitContinuationForwardTokenAndCumulativeUsage'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleUsageTests|FullyQualifiedName~ConversationServiceUsageTests'

dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractions|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogle|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationToolLoopTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationServiceUsageTests'
```

The focused usage selections ran before and after the production change; the revised recovery checks ran before it and then passed within the broader Core selection. Runs also used the TRX logger and `--results-directory artifacts/google-usage-verification` to retain results locally.

The installed Google.GenAI 2.2.0 SDK and local JSON/SSE fixtures exercise canonical usage, omitted/null/zero candidate counts with thoughts, omitted/null thoughts with candidates, zero counts, prompt-only usage (including prompt zero), and absent counts. Two `int.MaxValue` operands produce **4,294,967,294** output tokens without overflowing. If either candidate or thought count is supplied, their known values are added after promotion to `long`. If both are missing/null, output is **0** when prompt count is supplied, otherwise **null**. Reasoning remains the native thought count. Provider totals remain authoritative, including fixtures whose total differs from normalized input plus output; output is never derived from total minus input. Cached input and tool-use prompt counts retain their native values.

Ordinary plus reasoning content, reasoning-only content, and content-free `MAX_TOKENS` responses all retain normalized usage. Both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()` match every count in the single terminal `UsageContent`. Finding #5 coverage remains successful: usage before finish, trailing usage, omitted/null events, zero counts, prompt-only replacement, and empty-object replacement. A new thoughts-only replacement discards earlier candidate, input, total, cached input, and tool-use prompt counts and reports output/reasoning **24 / 24**.

SDK continuation in both completion modes, plus checkpoint EOF and explicit streaming continuation recovery, now reports cumulative input/output/reasoning/total **15 / 13 / 8 / 20**: candidates **5** plus thoughts **8**, included once. The provider total remains **20**. Conversation tests verify `LastTurnResponses` and committed messages in both completion modes with `AutoInvokeTools` enabled and disabled, including reasoning-only and content-free completions. The existing conversation-service harness without a summarizer saves exactly one usage record with input **8**, output **32**, reasoning **24**, and cached input **3** in both modes, linked to the saved assistant message.

References: [Core usage regressions](../tests/Core.Tests/Converters/GoogleInteractionsUsageTests.cs), [SDK recovery regressions](../tests/Core.Tests/Converters/GoogleInteractionsStreamTerminationTests.cs), [Google conversation usage regressions](../tests/AI.Tests/Chat/ConversationGoogleUsageTests.cs), [conversation-service usage regressions](../tests/AI.Tests/Chat/ConversationServiceUsageTests.cs), and [shared JSON/SSE fixtures](../tests/Core.Tests/Utilities/GoogleInteractionsTestSupport.cs). All verification uses local fixtures and fixed credentials without live API calls. The correction applies to newly converted responses; historical usage is not backfilled. Public signatures, dependencies, schemas, and conversation production code are unchanged.

### Attribution contract

The adapter collects attribution independently of content, finish reason, and usage, selecting only the first candidate. Response properties contain ordered lists of every non-null object supplied by the SDK:

| Property | Value |
|---|---|
| `google.grounding_metadata` | Native `List<GroundingMetadata>`, including supplied empty objects |
| `google.citation_metadata` | Native `List<CitationMetadata>`, including supplied empty objects |

Absent/null events do not erase previous objects. JSON serialization retains their SDK property names and values after native references are discarded. Non-streaming automatic continuation exposes the SDK's merged response; the adapter retains the metadata supplied in that merged object. Streaming retains each supplied event snapshot.

A response containing Google Search information has one `WebSearchToolCallContent` / `WebSearchToolResultContent` pair sharing one opaque internal `CallId`. Queries retain first-seen order with exact repeated strings suppressed. Web sources retain first-seen order with only identical URI/title pairs suppressed; different titles for the same URI remain distinct. Valid sources become `UriContent` outputs with the existing `"title"` property. Search-result `CitationAnnotation` entries retain source titles, URLs when valid, native chunks, and serializable `google.grounding_chunk` data. Missing/invalid URLs do not discard usable answer text or source attribution. Retrieval, Maps, image grounding, and other fields remain in native snapshots without web-search normalization.

The result's `google.search_entry_point` holds the latest supplied non-null native `SearchEntryPoint`, including exact `RenderedContent` HTML and `SdkBlob` bytes. A supplied empty object replaces an earlier entry; null does not. Earlier entries remain available in the snapshot history. The entry point is informational data and is never injected into answer text or outbound history. Search content does not become an executable function call or alter finish classification.

Grounding supports use `Segment.PartIndex`, with omitted part/start indices defaulting to zero. Only valid UTF-8 byte boundaries convert to UTF-16 indices. The ledger includes every native part, including reasoning, media, and omitted text, plus each emitted ordinary fragment's exact text, event position, and response identity. Resolution considers native part indices, accumulated stream parts, event-local parts, and continuation text. Supplied segment text verifies the selected substring. Distinct plausible associations remain spanless; offsets are never guessed or clipped into a valid region. Resolved spans split across affected fragments and rebase to each fragment's own text.

Legacy citation indices retain their existing UTF-16 convention over ordered ordinary answer text. Reasoning and nontext content are excluded from that answer coordinate space. Valid cross-part/fragment citations split and rebase; missing ends, invalid ranges, and ambiguous continuation associations remain spanless. Support annotations keep native `GroundingSupport` objects and serializable `google.grounding_support` / `google.grounding_chunk` properties. Legacy annotations keep native `Citation` objects and serializable `google.citation` properties, including original offsets, licenses, and publication dates. Confidence scores and all supplied support/chunk fields remain available. Identical normalized attributions to the same fragments are suppressed across repeated snapshots, while every native snapshot remains in the history.

Attribution without resolvable text is retained on an empty `TextContent` tagged with `google.attribution_only`. Streaming text remains immediate and unchanged; annotation carriers are published only after normal SDK enumeration/disposal and the existing completion guard succeed. Each affected fragment has an opaque `google.fragment_id`; its empty completion carrier supplies `google.completed_text`, final annotations, and its native part. Search content is emitted once, followed by the existing single terminal finish/usage update. Cancellation, read/transport failure, incomplete exhaustion, and early disposal publish no completed attribution.

`ToChatResponseWithRawRepresentation()` restores affected Google fragments at their original positions, preserving uncited fragments, intervening reasoning/media, signatures, and native parts. It recognizes fragment identities/completed text after JSON or SQLite journal capture, enumerates once, and never mutates input objects. `Conversation` already uses this helper. Standard `ToChatResponse()` retains display text and attribution content; exact span-to-fragment association and replay require the repository helper. Unresolved attribution carriers remain empty in both paths. Request conversion skips informational search entries and attribution-only carriers before native replay, without adding empty model parts/messages. Follow-up requests retain answer fragments and signatures after native objects disappear.

### Attribution verification

Finding #7 is **closed**. New regressions ran before production edits on December 2, 2026: the initial Core suite had **4 passed / 33 failed**, conversation suite **0 passed / 6 failed**, and SQLite suite **0 passed / 2 failed**. The completed suites were also copied into an isolated checkout of original revision `f4589ff` and compared with the implementation:

| Test group | Original revision passed / failed | Implemented passed / failed |
|---|---:|---:|
| `GoogleInteractionsAttributionTests` | 4 / 69 | 73 / 0 |
| `ConversationGoogleAttributionTests` | 0 / 12 | 12 / 0 |
| `GoogleAttributionPersistenceTests` | 0 / 2 | 2 / 0 |
| Broader Core selection | — | 914 / 0 |
| Broader AI selection | — | 296 / 0 |
| SQLite CRUD and journal selection | — | 261 / 0 |

All runs had zero skips. TRX files and logs are retained locally in `artifacts/google-attribution-verification`, including `core-before.trx`, `ai-before.trx`, `storage-before.trx`, the `*-final-baseline.trx` comparisons, `core-focused-final.trx`, `ai-focused-final.trx`, `storage-focused.trx`, and `*-broad-final.trx` results.

Repository-owned [Gemini/Vertex Search fixtures](../tests/Core.Tests/Fixtures/GoogleSearch/README.md) copy only response bodies from Google.GenAI 2.2.0's matching source commit `d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb`. Both ordinary and streaming recordings verify exact answer text, recorded queries/sources/entry points, and supporting spans, including supports spanning multiple delivered fragments. All tests use the installed SDK, `ScriptedHttpHandler`, fixed credentials, and local JSON/SSE bodies without live API calls.

Synthetic fixtures verify metadata before/after text and metadata-only responses, empty/null/absent snapshots, source/query deduplication, multiple sources per span, nonzero/omitted indices, reasoning/media before cited text, multipart and cross-fragment legacy citations, whitespace, accented text, CJK, emoji, combining characters, missing ends, negative/reversed/out-of-range offsets, byte offsets inside UTF-8 sequences, invalid chunk references/URLs, unsupported grounding, and ambiguous associations. Native metadata survives invalid normalization; usable text remains exact.

Streaming and conversation tests verify one search pair and one terminal usage update, original mixed-content order, exact text once, rebased spans, unchanged delivered content/annotations/native parts, and single enumeration. Actual SDK explicit continuation, checkpoint EOF recovery, and recoverable read failure retain attribution until successful completion without repeating normalized citations. Cancellation/read failure/early disposal suppress completed attribution; conversation rollback and subsequent recovery retain clean history. Captured follow-up requests contain committed answer fragments and signatures without search HTML, source URLs, or empty attribution parts.

JSON response/update round trips retain normalized spans and all attribution extension properties after native objects disappear. SQLite create, append, reopen, and journal snapshot/reopen checks retain search outputs, titles, entry-point HTML/blob, grounding supports, legacy licenses/publication dates, unresolved citations, and signatures. Journal checks aggregate the persisted streaming updates through the repository helper. CRUD preserves message content and message extension properties; response metadata is separately verified in JSON and journal terminal updates.

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsAttributionTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleAttributionTests'
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --filter 'FullyQualifiedName~GoogleAttributionPersistenceTests'

dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractions|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests|FullyQualifiedName~AnthropicCitation|FullyQualifiedName~OpenAIResponsesCitation|FullyQualifiedName~OpenAIResponsesHostedSearch|FullyQualifiedName~AnthropicHostedWebSearch'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogle|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationToolLoopTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationServiceUsageTests|FullyQualifiedName~ConversationCitation|FullyQualifiedName~ConversationHostedSearch|FullyQualifiedName~ConversationRollback'
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --filter 'FullyQualifiedName~GoogleAttributionPersistenceTests|FullyQualifiedName~StoreCrudTests|FullyQualifiedName~Journal'
```

The focused suites ran before the broader selections; each command also used `--logger 'trx;LogFileName=<run>.trx' --results-directory artifacts/google-attribution-verification`. Existing Google converter/conversation, response mapping, cloud tool-result, streaming aggregation, Anthropic/OpenAI citation, hosted-search, tool-loop/disposal, and SQLite CRUD/journal checks remain successful.

References: [attribution accumulator](../src/Clients/Google/Interactions/GoogleAttributionAccumulator.cs), [streaming aggregation](../src/Core/StreamingResponseExtensions.cs), [Core regressions](../tests/Core.Tests/Converters/GoogleInteractionsAttributionTests.cs), [conversation regressions](../tests/AI.Tests/Chat/ConversationGoogleAttributionTests.cs), and [persistence regressions](../tests/Storage.Sqlite.Tests/GoogleAttributionPersistenceTests.cs). Rendering, historical backfill, and findings #8–#9 are outside this implementation.

## Closure verification for finding 8

Hosted code conversion uses the existing `CodeInterpreterToolCallContent` and `CodeInterpreterToolResultContent` types. Every nonempty native call/result ID is preserved exactly, including whitespace and Unicode. Each null/empty call ID receives a distinct opaque internal ID and enters an invocation-local FIFO queue. An ID-less result consumes the oldest pending ID-less call; an orphan receives an independent opaque ID. Identified results never consume the queue, and later calls cannot change already delivered results. Streaming retains the queue across all SDK continuation/recovery events. Separate invocations start with empty queues.

Executable code still requires non-null `Code`. Empty code is retained, Python uses `text/x-python`, and every other/missing language uses `text/x-source-code`. Hosted content is emitted immediately in original part order with the native `Part` reference and existing signature attachment. Previously delivered updates are not mutated.

Every supplied `CodeExecutionResult`, including an empty object, produces result content with a non-null output list:

| Native outcome/output | Normalized outputs |
|---|---|
| `OUTCOME_OK` with supplied output, including `""` | One `TextContent`, preserving output exactly |
| `OUTCOME_OK` with missing/null output | Empty list |
| Supplied non-success outcome, including unknown values | One `ErrorContent`, native outcome as `ErrorCode`, output or `""` as message |
| Missing/null outcome with supplied output | Existing `ErrorContent` mapping, including empty `ErrorCode` |
| Missing/null outcome and output | Empty list |

Every converted call stores its native `ExecutableCode` under `google.executable_code`; every converted result stores its native `CodeExecutionResult` under `google.code_execution_result`. These payloads preserve provider ID, language/code, outcome, and output independently of the internal correlation ID. SDK-collapsed missing/null values remain null; explicit empty strings remain empty. The SDK omits null fields on the outbound wire.

Request conversion prefers native `Part` replay. Once native objects disappear, corresponding metadata reconstructs hosted parts from native SDK payload objects or JSON-restored object values, including dictionaries. Replay retains provider IDs, payload order, and signatures; generated correlation IDs never enter the request. Unmarked hosted content keeps its existing conversion behavior. Malformed supplied metadata fails before HTTP dispatch with `ArgumentException`, naming the metadata key and `CallId`, with parameter `messages`. Validation rejects non-object metadata, invalid/duplicate/unknown fields, wrong SDK payload types, and missing/null executable code; empty result objects remain valid.

The focused suites first ran against unchanged production code: Core had **21 passed / 166 failed** across 187 cases, AI had **0 / 12**, and SQLite had **0 / 4**. After adding non-streaming SDK continuation and native-metadata rejection cases and correcting the conversation fixture's null-field wire expectation, the final suites ran again against the original mapper and then the implementation:

| Test group | Final baseline passed / failed | Implemented passed / failed |
|---|---:|---:|
| `GoogleInteractionsCodeExecutionTests` | 21 / 169 | 190 / 0 |
| `ConversationGoogleCodeExecutionTests` | 0 / 12 | 12 / 0 |
| `GoogleCodeExecutionPersistenceTests` | 0 / 4 | 4 / 0 |
| Broader Core selection | — | 1,148 / 0 |
| Broader AI selection | — | 308 / 0 |
| SQLite CRUD and journal selection | — | 265 / 0 |

All final runs have zero skips. TRX files and logs are retained locally under `artifacts/google-code-execution-verification`: `*-final-baseline.trx`, `*-focused-final.trx`, and `*-broader-final.trx`, with corresponding logs, retain the complete final comparison and verification. The broader selections include the focused cases, totaling **1,721 passed**.

The installed Google.GenAI 2.2.0 SDK runs against local JSON/SSE fixtures, scripted HTTP handlers, and fixed credentials. Correlation cases cover two identified executions with reversed results, sequential/multiple pending ID-less calls, mixed IDs, null/empty IDs, orphan results, unmatched calls, and result-before-call order in single responses, single stream events, and separate events. Repeated invocations and SDK non-streaming continuation, explicit streaming continuation, checkpoint EOF recovery, and recoverable read failures verify queue isolation and retention.

The payload matrix crosses success, failure, deadline exceeded, unspecified, unknown, missing, and null outcomes with missing/null/empty/whitespace/Unicode output. Code/language cases cover missing/null/empty code, exact source bytes, Python, unspecified/unknown/missing/null language, native parts, and signatures. Both aggregation helpers preserve hosted identities, outcomes, order, and references without modifying updates. JSON response and update round trips retain payloads after native objects disappear; captured follow-up requests match native replay, including output absence and empty strings.

Both conversation completion modes commit hosted transcripts to `Messages` and `LastTurnResponses` with automatic tools enabled/disabled, without invoking a supplied local function or creating another hosted-code tool round. SQLite create, append, close/reopen, and journal initial/saved snapshot reopening preserve content, identities, metadata, outcomes, and signatures. Follow-up requests from restored CRUD messages, journal messages, and both aggregations of persisted updates match the native hosted payloads in both request modes.

Incomplete exhaustion, original read failure, cancellation, and early disposal deliver available hosted content without a terminal update and preserve conversation rollback of messages, last-turn responses, and timestamps. Subsequent completion uses clean history and a fresh correlation queue. Successful streams still emit exactly one terminal finish/usage update.

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsCodeExecutionTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleCodeExecutionTests'
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --filter 'FullyQualifiedName~GoogleCodeExecutionPersistenceTests'

dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~Google|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests|FullyQualifiedName~AnthropicCitation|FullyQualifiedName~OpenAIResponsesCitation|FullyQualifiedName~OpenAIResponsesHostedSearch|FullyQualifiedName~AnthropicHostedWebSearch'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogle|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationToolLoopTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationServiceUsageTests|FullyQualifiedName~ConversationCitation|FullyQualifiedName~ConversationHostedSearch|FullyQualifiedName~ConversationRollback'
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --filter 'FullyQualifiedName~GoogleCodeExecutionPersistenceTests|FullyQualifiedName~GoogleAttributionPersistenceTests|FullyQualifiedName~StoreCrudTests|FullyQualifiedName~Journal'
```

Each run also used `--logger 'trx;LogFileName=<run>.trx' --results-directory artifacts/google-code-execution-verification`. The Core selection expands the prior review's `GoogleInteractions` filter to `Google` to include existing provider/cache/search checks. Existing response mapping, cloud tool-result, JSON, streaming aggregation, conversation tool-loop/disposal/rollback, attribution, and SQLite CRUD/journal checks remain successful.

References: [response adapter](../src/Clients/Google/Interactions/GoogleInteractionsChatClient.cs), [request converter](../src/Clients/Google/Interactions/GoogleInteractionsConverter.cs), [Core regressions](../tests/Core.Tests/Converters/GoogleInteractionsCodeExecutionTests.cs), [conversation regressions](../tests/AI.Tests/Chat/ConversationGoogleCodeExecutionTests.cs), [persistence regressions](../tests/Storage.Sqlite.Tests/GoogleCodeExecutionPersistenceTests.cs), and [shared hosted-code fixtures](../tests/Core.Tests/Utilities/GoogleCodeExecutionTestSupport.cs).

Finding #8 is closed. The following implementation also closes finish classification, finding #9.

## Closure verification for finding 9

Finish conversion uses this explicit, case-sensitive native contract:

| Native reason | Normalized finish reason |
|---|---|
| Missing/null, default SDK value, or whitespace-only value | null |
| `STOP`, `FINISH_REASON_UNSPECIFIED` | `Stop` |
| `MAX_TOKENS` | `Length` |
| `SAFETY`, `RECITATION`, `LANGUAGE`, `BLOCKLIST`, `PROHIBITED_CONTENT`, `SPII`, `IMAGE_SAFETY`, `IMAGE_PROHIBITED_CONTENT`, `IMAGE_RECITATION`, `ESCALATION`, `MODEL_ARMOR` | `ContentFilter` |
| `MALFORMED_FUNCTION_CALL`, `UNEXPECTED_TOOL_CALL`, `TOO_MANY_TOOL_CALLS`, `OTHER`, `IMAGE_OTHER`, `NO_IMAGE`, `MISSING_THOUGHT_SIGNATURE`, `MALFORMED_RESPONSE`, `PUP_LIMITED_DISABLED`, `CONTINUATION` | Custom `ChatFinishReason` with the exact native string |
| Future nonblank values | Custom `ChatFinishReason` with the exact native string |

Case, Unicode, and surrounding whitespace in nonblank custom values remain exact. Blank values never reach the `ChatFinishReason` constructor. An empty wire string follows the SDK's existing normalization to `FINISH_REASON_UNSPECIFIED`; its non-streaming mapping remains `Stop`. The default SDK value has no string value and maps to null. Supplied diagnostics remain independent of representability and content.

Function-call presence is tracked separately from native status. In a complete response, returned calls promote missing/null, `STOP`, or `FINISH_REASON_UNSPECIFIED` to `ToolCalls`. Filtering, provider errors, token exhaustion, continuation, and unrepresentable supplied values take precedence over calls. Candidate-free prompt feedback retains its existing blocked-request classification. Only the first candidate contributes content, call presence, or candidate outcome; feedback accompanying a candidate does not replace that candidate's outcome.

Streaming accumulates call presence across the entire invocation and retains the latest completion-bearing first-candidate outcome or candidate-free blocked-prompt completion. A later completion replaces the earlier outcome, including when the new native value is blank and maps to null. Later absent/null, unspecified, or continuation status cannot erase the retained outcome. Calls delivered before or after an error/filter cannot mask it. A later successful completion can replace an earlier error/filter and promote accumulated calls to `ToolCalls`.

The independent completion guard is unchanged: normal SDK enumeration/disposal must finish, cancellation must remain clear, and a selected candidate must have supplied a non-null reason other than unspecified/continuation, or candidate-free prompt feedback must establish completion. Call presence alone never establishes completion. SDK automatic continuation, checkpoint EOF recovery, recoverable read failures, original exception propagation, and early disposal retain their prior behavior. Successful streams emit the resolved reason with the existing single terminal `UsageContent`; unrepresentable supplied outcomes have a null normalized reason instead of an unconditional `Stop` fallback.

Diagnostic keys, native strings and objects, merging, latest supplied cumulative usage, and content conversion are unchanged. For example, a trailing `CONTINUATION` can become the latest `google.finish_reason` diagnostic while the terminal normalized reason still represents the preceding completion. Missing/null diagnostics never erase supplied values; supplied empty messages/lists replace earlier values.

Conversation completion continues to execute tools based on returned function-call content. An error with no returned call invokes no tool and causes no automatic retry. Streaming remains manual even when `AutoInvokeTools` is true. Successful calls retain execution, correlation, signatures, and replay after JSON restoration. Provider-outcome precedence does not introduce execution gating or a retry policy.

The new and revised suites first ran against unchanged production code at `96f625e`. Core's combined focused selection had **320 passed / 466 failed**, including three expected failures in revised blocked-response and stream-termination tests. SQLite had **54 / 58**. The initial conversation run had **56 / 67**; after correcting its fixture to exercise existing manual streaming tool execution, the complete conversation suite ran in an isolated checkout of the same original revision and had **58 / 65**. The corrected fixture and all implementations then passed:

| Test group | Baseline passed / failed | Implemented passed / failed |
|---|---:|---:|
| `GoogleInteractionsFinishReasonTests` | 148 / 463 | 611 / 0 |
| Revised blocked-response and stream-termination suites | 172 / 3 | 175 / 0 |
| `ConversationGoogleFinishReasonTests` | 58 / 65 | 123 / 0 |
| `GoogleFinishReasonPersistenceTests` | 54 / 58 | 112 / 0 |
| Broader Core selection | — | 1,465 / 0 |
| Broader AI selection | — | 361 / 0 |
| Broader SQLite selection | — | 366 / 0 |

All baseline and final runs have zero skips. The three broader final selections include the focused suites and total **2,192 passed, zero failures, zero skips**. TRX results and corresponding logs are retained locally under `artifacts/google-finish-reason-verification`: `core-baseline`, `ai-baseline`, `ai-baseline-final`, `storage-baseline`, `core-focused-final`, `ai-focused-final`, `storage-focused`, and `*-broader-final`. Intermediate focused runs remain available too. The temporary baseline checkout was removed after retaining its results.

Mapping tests explicitly enumerate all 24 SDK-defined values and check exact coverage against `FinishReason.AllValues`, plus future strings, case preservation, Unicode, null, unspecified, default values, and whitespace. Local Gemini and Vertex JSON/SSE fixtures exercise content-free responses, exact text, and signed function calls with filtering/error precedence, native diagnostics, usage, and both aggregation helpers. Streaming covers same/separate call/status events, provisional calls followed by errors or filtering, successive completions, blocked completion replacement, trailing absent/null/unspecified/continuation metadata, and successful SDK continuation/recovery. Existing incomplete-exhaustion, read-failure, cancellation, disposal, and conversation rollback tests remain successful.

JSON response/update round trips retain exact custom finish strings, finish messages, safety ratings, prompt feedback, and every usage count after native objects disappear. SQLite journal begin/save/reopen retains the terminal update and diagnostics in both snapshots; restored updates aggregate through both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()`. Ordinary message create/append/reopen preserves content but does not persist response-level finish reasons or diagnostics. Historical responses are not reclassified.

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsFinishReasonTests|FullyQualifiedName~GoogleInteractionsBlockedResponseTests|FullyQualifiedName~GoogleInteractionsStreamTerminationTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleFinishReasonTests'
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --filter 'FullyQualifiedName~GoogleFinishReasonPersistenceTests'

dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~Google|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests|FullyQualifiedName~StreamingFunctionCallAccumulatorTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogle|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests|FullyQualifiedName~ConversationToolLoopTests|FullyQualifiedName~StreamingFunctionCallAccumulatorCallerTests|FullyQualifiedName~ConversationStreamingTests'
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --filter 'FullyQualifiedName~GoogleFinishReasonPersistenceTests|FullyQualifiedName~GoogleCodeExecutionPersistenceTests|FullyQualifiedName~GoogleAttributionPersistenceTests|FullyQualifiedName~Journal'
```

Each run also used `--logger 'trx;LogFileName=<run>.trx' --results-directory artifacts/google-finish-reason-verification`. Verification uses the installed Google.GenAI 2.2.0 package, scripted HTTP handlers, fixed credentials, and local fixtures without live API calls.

References: [finish converter](../src/Clients/Google/Interactions/GoogleInteractionsConverter.cs), [response adapter](../src/Clients/Google/Interactions/GoogleInteractionsChatClient.cs), [Core regressions](../tests/Core.Tests/Converters/GoogleInteractionsFinishReasonTests.cs), [conversation regressions](../tests/AI.Tests/Chat/ConversationGoogleFinishReasonTests.cs), [persistence regressions](../tests/Storage.Sqlite.Tests/GoogleFinishReasonPersistenceTests.cs), and [explicit test expectations](../tests/Core.Tests/Utilities/GoogleFinishReasonTestSupport.cs).

Finding #9 is closed after all required verification passed.

## Boundaries and defaults

These implementations close findings #1 through #9. Public signatures, dependencies (Google.GenAI 2.2.0 and Microsoft.Extensions.AI 11.0.1), schemas, and conversation production code remain unchanged. Attribution, diagnostics, function-call provider IDs, and hosted code payloads use existing content types and extension properties. Exact streaming attribution association/replay uses `ToChatResponseWithRawRepresentation()` and `Conversation`; standard SDK aggregation supports display and attribution retention. Normalized output includes known candidate and thought counts for newly converted responses, preserving prompt-dependent defaults when both are missing and retaining native provider totals; historical usage, attribution, hosted code transcripts, and finish reasons are not backfilled or repaired. Streaming `FINISH_REASON_UNSPECIFIED` is rejected without later completion evidence, while its non-streaming `Stop` mapping remains unchanged. First-candidate selection is retained; finish reasons now follow the explicit mapping and precedence contract above.

Existing null/empty function arguments and signed function-call replay remain successful. Interactions API events and server tool transcripts, multiple requested candidates, and incremental function arguments remain capability boundaries: this adapter does not enable those protocols or options. Existing HTTP errors, malformed SSE segments, and SDK exception propagation are unchanged.
