# Google response review findings

## Summary

This review covers the client's actual `generateContent` API, including streaming and response replay.

Reviewed revisions:

- Simulacrum: `815a64509941a5f79684055615d56dc2936e84c0`
- Google SDK: `d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb`, exactly matching the installed Google.GenAI 2.2.0 package.

Findings **#1 and #5 are closed** by the approved implementation, verified on December 2, 2026. The other seven findings remain open. The original evidence and remaining closure proposals are recorded below.

## Findings to document

1. **Blocked prompts and content-free completions lose their status.**  
   Before the fix, `PopulateResponseContents` read completion metadata only when the first candidate had a non-null `Content`. It also ignored `PromptFeedback`, which the SDK explicitly documents for blocked requests with no candidates. Local probes returned empty streaming responses marked `Stop` for both blocked prompts and candidates containing `SAFETY` without content; usage was also lost. An empty `Content` object already passed the guard—the omission/null case triggered this gap.  
   **Closed:** Candidate finish reasons and supplied diagnostics are now processed independently of content. Missing/null/empty candidate lists with native prompt feedback produce `ContentFilter`, including unknown, unspecified, null, and missing block reasons. Content-free candidates retain the existing finish-reason mapping and return empty assistant content. Supplied native diagnostics and usage survive both response paths and `Conversation.LastTurnResponses`. The regressions below pass.  
   **Worthwhile:** **Yes, high priority.** Small correction for documented response conditions.

2. **Premature stream exhaustion is reported as successful completion.**  
   When complete SSE events end before a terminal response, the SDK can exhaust normally if continuation cannot recover the stream. The adapter then emits its terminal update with a default `Stop`. A local HTTP/SSE probe containing only `"partial"` reproduced this behavior. `Conversation.CompleteStreamingAsync` accepts normal exhaustion and commits the response to history.  
   **Closure:** After SDK enumeration, require a native terminal finish reason or valid blocked-prompt completion. Otherwise throw `SimulacrumChatException` before synthesizing completion. Preserve delivered updates, SDK continuation, cancellation, and intentional early disposal behavior.  
   **Worthwhile:** **Yes, high priority.** Production frequency is unknown, but the guard is small and prevents incomplete conversation history.

3. **Multiple function calls without provider IDs can replay results under the wrong function name.**  
   Function-call IDs are optional in the SDK, and recorded Gemini calls omit them. The client represents every missing ID as `""`; request conversion stores function names in a dictionary keyed by that ID. For two different functions in one response, the second overwrites the first. A conversion-and-replay probe produced names `["second", "second"]` for results belonging to `first` and `second`.  
   **Closure:** Give ID-less calls distinct internal correlation identities while preserving their original native parts. Use those identities to recover each result's function name, and preserve the provider's original ID presence when constructing the outbound protocol.  
   **Worthwhile:** **Yes when multiple functions are available.** Moderate effort; incorrect result attribution can disrupt tool conversations. A single ID-less call works.

4. **Per-part trimming changes generated text and citation spans.**  
   Both response paths call `Trim()` on ordinary and reasoning text. SDK recordings contain meaningful spaces at chunk boundaries and a newline-only chunk. An actual streaming probe returned `"helloworld"` from `"hello "` followed by `"world\n"`. A citation probe returned `"answer"` from `"  answer  "` while retaining span `[2,8)`, whose end exceeds the returned text length.  
   **Closure:** Preserve text exactly during conversion and aggregation. Keep formatting in presentation code and associate citations with unchanged text.  
   **Worthwhile:** **Yes, high priority.** Very small correction affecting ordinary streams. Native parts currently retain the original text and signatures.

5. **Usage is gated by content and finish reason, then overwritten by absent usage.**  
   Before the fix, usage conversion occurred inside the content guard and required a mapped finish reason. Streaming then assigned the resulting nullable usage on every event. Consequently, content-free responses lost usage, and a later metadata-only event could erase counts already received. An actual SDK/adapter SSE probe with a finish-bearing response followed by usage-only metadata returned null input, output, and total counts.  
   **Closed:** Every non-null usage object is now converted independently of content and finish status. Streaming retains the latest supplied object, leaves it unchanged for absent/null usage, and emits one terminal `UsageContent` after SDK enumeration completes. SDK cumulative counts are used without summing events again. Existing missing-usage behavior and token-count conversion are preserved. The regressions below pass.  
   **Worthwhile:** **Yes.** Small correction to accounting and persisted usage. The trailing usage-only case was a local protocol fixture; its production frequency was not established.

6. **Normalized output counts exclude reasoning tokens.**  
   Google reports candidate and thought tokens separately. Microsoft's `UsageDetails` contract requires reasoning tokens to be included in `OutputTokenCount`. The converter copies only `CandidatesTokenCount`. A recorded Gemini response contains input `8`, candidate tokens `8`, thoughts `24`, and total `40`; conversion reports output `8` instead of `32`.  
   **Closure:** Include known thought tokens in normalized output counts while retaining the reasoning breakdown and provider total. Handle thinking-only responses consistently.  
   **Worthwhile:** **Yes.** Small correction affecting thinking models and downstream usage reporting.

7. **Attribution handling omits Google Search grounding and some citation responses.**  
   Hosted web search is already enabled by request conversion. Recorded Google Search responses contain sources, queries, supporting spans, and a search entry point in `GroundingMetadata`; the adapter ignores all of it. Existing citation conversion additionally requires text in the same response event and attaches every citation to its first text part. A metadata-only citation probe emitted no attribution content.  
   **Closure:** Preserve grounding metadata and expose source annotations and search information through existing AI content types. Associate spans with the correct text and part; grounding segments explicitly use byte offsets and provide `PartIndex`. Accumulate citation metadata independently of whether its event contains text.  
   **Worthwhile:** **Yes for Google Search usage.** Moderate effort with recorded evidence. Metadata-only and multipart citation handling has lower demonstrated exposure and should accompany attribution work.

8. **Hosted code execution loses identifiers and output-free results.**  
   The SDK supports matching IDs on `ExecutableCode` and `CodeExecutionResult`, but the adapter replaces them with `"wants_call_id_here"`. It also drops a result unless `Output` is non-null, although output is optional. A probe containing two identified executions returned the same placeholder for every retained item and omitted the output-free result.  
   **Closure:** Preserve native IDs, correlate ID-less executions within each response/stream, and retain results and outcomes even when stdout is absent.  
   **Worthwhile:** **Yes when hosted code execution is used; otherwise lower priority.** Small-to-moderate effort. The demonstrated impact is transcript and correlation loss.

9. **Some finish reasons are classified inaccurately.**  
   `MALFORMED_FUNCTION_CALL` and `UNEXPECTED_TOOL_CALL` become `ToolCalls`, including a reproduced response containing no executable call. Every remaining reason becomes `ContentFilter`, including SDK-defined outcomes such as `OTHER` and `TOO_MANY_TOOL_CALLS`. This obscures the provider's actual cause. Existing conversation tool execution checks returned calls, so this classification alone does not establish accidental execution.  
   **Closure:** Map genuine filtering outcomes explicitly and preserve other native outcomes through custom finish reasons or retained diagnostics. Keep successful tool-call handling intact.  
   **Worthwhile:** **Lower priority.** Small effort, mainly benefiting diagnostics and caller retry decisions.

## Documentation and verification

The original review evidence distinguishes SDK recordings, SDK-documented response shapes, and synthetic local probes. The original probes used loaded production assemblies and local HTTP/SSE fixtures without source changes or live API calls. No production frequency was measured.

Implementation references:

- [Response adapter](../src/Clients/Google/Interactions/GoogleInteractionsChatClient.cs) and [unchanged finish/usage conversion](../src/Clients/Google/Interactions/GoogleInteractionsConverter.cs).
- SDK [prompt-feedback contract](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/types/GenerateContentResponse.cs), [candidate diagnostics](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/types/Candidate.cs), [response conversion and enumeration](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/Models.cs), and [continuation usage accumulation](https://github.com/googleapis/dotnet-genai/blob/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI/ContinuationHelper.cs).
- [Blocked/content-free regressions](../tests/Core.Tests/Converters/GoogleInteractionsBlockedResponseTests.cs), [usage regressions](../tests/Core.Tests/Converters/GoogleInteractionsUsageTests.cs), [conversation regressions](../tests/AI.Tests/Chat/ConversationGoogleBlockedResponseTests.cs), and [shared JSON/SSE fixtures](../tests/Core.Tests/Utilities/GoogleInteractionsTestSupport.cs).

Supplied diagnostics use existing response-level `AdditionalProperties`:

| Key | Value |
|---|---|
| `google.finish_reason` | Exact SDK wire string, including unknown values |
| `google.finish_message` | Original candidate message |
| `google.safety_ratings` | Native candidate `List<SafetyRating>` |
| `google.prompt_feedback` | Native `GenerateContentResponsePromptFeedback`, including reason, message, and ratings |

Only non-null SDK values are added; supplied empty strings and empty lists are retained. Streaming merges supplied diagnostic properties across events and attaches them to the terminal update. Later absent/null values leave earlier diagnostics unchanged. Native feedback and rating objects retain their references through both `ToChatResponse()` and `ToChatResponseWithRawRepresentation()`.

Google.GenAI 2.2.0's Gemini response conversion omits candidate `finishMessage` and response `createTime`; the adapter exposes metadata supplied by the SDK. Gemini fixtures verify status, finish strings, native feedback/ratings, and usage. Injected Vertex SDK fixtures additionally verify original and empty finish messages. Both use `ScriptedHttpHandler` and fixed test credentials; no live API or credential-service calls occur.

The initial new regressions were run before production edits: Core had **16 passed / 71 failed** and AI had **76 passed / 26 failed**. After correcting SDK-specific fixture expectations and adding the remaining cases, the complete final test set was also run against the unchanged reviewed revision and then against the implementation:

| Test group | Baseline passed / failed | Implemented passed / failed |
|---|---:|---:|
| `GoogleInteractionsBlockedResponseTests` | 7 / 88 | 95 / 0 |
| `GoogleInteractionsUsageTests` | 9 / 10 | 19 / 0 |
| Existing Core mapping, cloud tool-result, JSON, and streaming aggregation tests | 153 / 0 | 153 / 0 |
| `ConversationGoogleBlockedResponseTests` | 0 / 26 | 26 / 0 |
| Existing conversation usage and streaming disposal tests | 76 / 0 | 76 / 0 |

The existing response-mapping, cloud tool-result, and JSON selection accounts for **136 passed**; streaming aggregation adds **17 passed**. The approved focused commands finish with **267 Core tests passed** and **102 AI tests passed**, with zero failures or skips:

```powershell
dotnet test tests/Core.Tests/Core.Tests.csproj --filter 'FullyQualifiedName~GoogleInteractionsBlockedResponseTests|FullyQualifiedName~GoogleInteractionsUsageTests|FullyQualifiedName~ChatClientResponseMappingTests|FullyQualifiedName~CloudToolResultTests|FullyQualifiedName~JsonUtilTests|FullyQualifiedName~StreamingResponseExtensionsTests'
dotnet test tests/AI.Tests/AI.Tests.csproj --filter 'FullyQualifiedName~ConversationGoogleBlockedResponseTests|FullyQualifiedName~ConversationUsageTests|FullyQualifiedName~ConversationStreamingDisposalTests'
```

Verified scenarios include omitted/null/empty candidates; known/unknown/unspecified/missing block reasons; omitted/null/empty content; `SAFETY`, `STOP`, and `MAX_TOKENS`; absent finish status without filtering; complete native diagnostics and retention across metadata-free events; usage before finish status and in trailing usage-only events; replacement by the latest whole usage object; zero and missing counts; and partial text followed by content-free filtering with exactly one terminal finish update and one `UsageContent`.

Two actual SDK continuation requests forward the continuation token and retain final cumulative input/output/total counts of **15 / 5 / 20**, without adding per-event totals again. Both streaming aggregation helpers and conversation persistence retain the completed metadata. Ordinary text, null/empty function arguments, and signed function-call replay pass. Transport errors, mid-stream read failures, cancellation, and early disposal propagate without a synthesized terminal update.

Future regressions for the open findings remain premature EOF, ID-less multi-call replay, whitespace preservation, thinking-token normalization, attribution, code-result correlation, and finish classification.

## Boundaries and defaults

This implementation closes only findings #1 and #5. Public signatures and dependencies remain unchanged; diagnostics use existing extension properties. Premature stream exhaustion, finish-reason reclassification, reasoning-token normalization, text whitespace, and attribution remain separate findings.

Existing null/empty function arguments and signed function-call replay remain successful. Interactions API events, multiple requested candidates, incremental function arguments, and server tool transcripts remain capability boundaries: this adapter does not enable those protocols or options. Existing HTTP errors, malformed SSE segments, and SDK exception propagation are unchanged.
