# Local LLaMA chat

`GetResponseAsync` and `GetStreamingResponseAsync` accept a complete text conversation ending in a user message.
Per-request instructions and leading system messages are combined, in that order.
Each request has a fresh context and sampling pipeline; model weights are shared
by the client. Requests on one client are serialized.

Use `IAIProvider.GetChatClient(modelInfo, contextSize, gpuLayerCount)` to configure
offloading. `-1` offloads all layers, `0` keeps layers on the CPU, and a positive
value selects the number of layers. The existing overload defaults to `-1`.
Backend availability and available memory still determine whether loading works.
MTP layers are not loaded because this client does not use speculative decoding.

## Termination and usage

EOG tokens and configured stop sequences produce `Stop`. Reaching either
`MaxOutputTokens` or the remaining configured context budget produces `Length`.
A prompt exceeding the context capacity throws `ContextOverflowException`.
Cancellation throws `OperationCanceledException`; an in-progress native call is
allowed to finish before its context is disposed. A zero output budget evaluates
the prompt and returns an empty response with `Length`.

`InputTokenCount` counts the rendered prompt, including template and required BOS
tokens. `OutputTokenCount` counts every sampled token, including hidden tokens,
reasoning, matched stop sequences, and terminal EOG. It can exceed the token count
of the visible response. `TotalTokenCount` is their sum. Cached input is always
zero because contexts are not retained. Reasoning usage is left unset.

Streaming yields answer and reasoning deltas as tokens are generated, followed by
the finish reason, usage, and native timings. Stop sequences and recognized model
framing are excluded from content deltas, including when split across tokens.
Both response modes use the same parser. Completed non-streaming messages retain
one content entry per answer or nonblank reasoning section, including empty answers.
Cancelling or disposing a stream stops its worker and waits for pending native
work to finish. Disposing the client also cancels outstanding streams.

The terminal update carries completed model framing in `RawRepresentation` and
`AdditionalProperties["llama.raw_response"]`, along with usage, finish reason,
and native timings. There is no separate contentless update for raw data.

Use `ToChatResponseWithRawRepresentation()` from `Simulacrum.AI` to reconstruct
responses for history replay. It delegates aggregation to the SDK and restores
the completed raw string on the single assistant message's `RawRepresentation`
and `AdditionalProperties["llama.raw_response"]`. Native timings remain on the
response. `Conversation` uses this helper automatically, so streamed Qwen and
GPT-OSS messages can be continued like non-streaming responses. The SDK's plain
`ToChatResponse()` keeps the raw property on the response but does not restore
it on the message.

Native work counters are available in `Usage.AdditionalCounts`:

| Key | Meaning |
| --- | --- |
| `llama.prompt_eval_tokens` | Tokens evaluated in multi-token batches |
| `llama.eval_calls` | Single-token evaluation calls |

`AdditionalProperties` includes `TimeSpan` values under `llama.load_duration`,
`llama.prompt_eval_duration`, and `llama.eval_duration`, read from LLamaSharp's
context performance snapshot before disposal. These counters describe evaluation
work and are independent of input/output usage. Native loading duration is not
the wall-clock time of constructing the chat client.

Compute graph reuse is different from prompt cache reuse; the current LLamaSharp
binding does not expose its graph reuse field through a public getter. Session
cursor and matching-prefix fields also are not general cache-hit counters.

The client supports temperature, top-p, top-k, frequency/presence penalties, seed,
stop sequences, and an output budget. Tools, structured output, reasoning controls,
background responses, model switching, and additional/raw request options are
rejected explicitly.
