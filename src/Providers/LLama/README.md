# Local LLaMA chat

`GetResponseAsync` accepts a complete text conversation ending in a user message.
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
rejected explicitly. Streaming is a separate implementation.
