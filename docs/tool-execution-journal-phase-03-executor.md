# Phase 03: Shared journal-aware tool executor

Prerequisites: [contracts](tool-execution-journal-phase-01-contracts.md), [durable ledger](tool-execution-journal-phase-02-sqlite.md). Next: [turn scope](tool-execution-journal-phase-04-turn-scope.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Objective and implementation surface

Add internal `src/Core/Execution/ToolExecutor.cs` implementing internal `IToolExecutor`. It is the shared boundary around `AIFunction.InvokeAsync`; MCP-backed tools already presented as `AIFunction` use the same path. Do not add a second MCP execution/journaling mechanism or change provider adapters.

The internal signature is `Task<FunctionResultContent> InvokeAsync(FunctionCallContent call, ChatOptions? options, ToolCallPosition position, IToolExecutionContext? context = null, CancellationToken cancellationToken = default)`. Constructor dependencies are `TimeProvider` and `ToolExecutionJournalOptions` (cleanup timeout); it owns no conversation store or ambient current turn. Logging/telemetry use safe identity/stage fields only.

This phase adds no public types or executor replacement API. Applications invoke through turn scopes and register ordinary `AIFunction` tools in `ChatOptions`; explicit executor/context access is only for the bundled coordinator and test spies. Preserve [phase 01's API allowlist](tool-execution-journal-phase-01-contracts.md#design-boundary-and-implementation-status).

In this phase verify the executor independently with an explicit fake context; automatic conversation routing is changed in phase 05. The scope will implement the context in phase 04.

## Resolution and dispatch sequence

1. Validate local arguments, then resolve the first `AIFunction` in `options.Tools` whose name equals `call.Name` with `StringComparison.Ordinal`, matching the existing conversation loop. Preserve original provider call ID and argument types. Do not generate provider correlation IDs, normalize identities, deduplicate calls, or reinterpret provider flags as a new global execution policy.
2. Check request cancellation before dispatch. With journaling enabled, record an attempted completed call as `NotInvoked/CancelledBeforeDispatch`, using bounded interruption cleanup if the request token is already cancelled, then propagate cancellation. If that evidence write fails, expose journal failure with the original cancellation separately; never dispatch.
3. For a missing tool, create the existing `FunctionResultContent(call.CallId, "Tool not found: {name}")`, record `NotInvoked/MissingTool` and its correlated-result snapshot, then return it. For local preflight failure constructing `AIFunctionArguments`, record non-dispatch and map ordinary errors as correlated error results. Configuration/scope/stream eligibility errors are usage errors, not model-facing tool errors.
4. Construct invocation arguments before the checkpoint. With a context, await `CheckpointInvocationAsync` with the request token. It must persist a fresh attempt ID, tool metadata, arguments, and available current-turn transcript. On any required write/capture failure, stop before entering the function.
5. Recheck cancellation immediately after the checkpoint and immediately before entering the function. If cancelled at this boundary, record terminal `NotInvoked/CancelledBeforeDispatch` on the existing checkpoint via `RecordOutcomeAsync` (rather than insert a second attempt), with `InvocationStartedAt = null`, then propagate. The phase 01/02 contracts permit this narrowly defined checkpoint-to-confirmed-non-dispatch transition; a crash before that observation still leaves unknown evidence.
6. Record the observed in-memory start time and enter `AIFunction.InvokeAsync`. Await the function's actual completion. A cooperative `OperationCanceledException` is `Cancelled`; another exception is `Threw`; normal completion is `Returned`, including null or a domain-level failure value.
7. Build the corresponding `FunctionResultContent` in memory and call `RecordOutcomeAsync` using an independent bounded cleanup token. Capture the result and append its correlated transcript snapshot atomically. No later execution/model request can start until this returns successfully.
8. Return the correlated result for normal return or non-cancellation exception. After durable cancellation observation, rethrow the original `OperationCanceledException`. Any journal failure supersedes the normal result/throw at the turn boundary, while retaining original observation/error for inspection.

The step-5 storage command represents confirmed non-dispatch after a checkpoint without rewriting prior evidence: retain the checkpoint timestamp, change `DispatchState` to `NotInvoked`, and attach reason and terminal observation. Initial non-dispatch rows have no checkpoint timestamp. Both indicate definitely not entered; unresolved rows always remain conservative. Do not create another attempt to report this observation.

Do not time out the actual function await just because cleanup has a timeout. If a tool ignores cancellation and later returns, capture `Returned` when it finishes; prevent the cancelled turn from continuing afterward. Abandoning an in-flight function while concurrently marking its outcome cancelled would misrepresent observation and permit writes after scope shutdown.

## Result and exception compatibility

| Event | Existing/model-facing behavior | Journal behavior |
| --- | --- | --- |
| Function returns a value | `FunctionResultContent` with unchanged call ID and result object | `Returned` plus captured structured value; return does not prove action success |
| Function returns null | Result object is null | `Returned`, `ResultCaptured = true`, explicit JSON null |
| Function throws non-cancellation error | Result text is `exception.Message`, with original exception in `FunctionResultContent.Exception` | `Threw`, flattened diagnostic; external effects remain possible |
| Function throws `OperationCanceledException` | Propagates as turn cancellation | Persist `Cancelled` using cleanup token; do not create a model-facing success result |
| Tool is missing | Existing missing-tool result text | Terminal `NotInvoked`, no dispatch checkpoint required |
| Request is cancelled before entry | Cancellation propagates and no invocation occurs | Terminal known non-dispatch if cleanup is possible; unresolved checkpoint stays unknown if recording fails |
| Checkpoint write fails | Journal-specific exception | Invocation count remains zero |
| Outcome/capture write fails | Journal-specific exception, never converted to ordinary tool-result error text | Stop; retain durable minimal observation on capture error or unresolved checkpoint on write failure |

Do not enclose journal operations in the catch that maps tool exceptions to `FunctionResultContent`. Keep dispatch observation and persistence errors in separate control-flow regions. The scope stores the provisional observation/result for cleanup even when outcome persistence fails; no successful cleanup permits the interrupted turn to continue.

## Cancellation budget and failure reporting

Define `ToolExecutionJournalOptions.CleanupTimeout` as a positive finite `TimeSpan`, default five seconds, validated during scope/service initialization. Once invocation begins, allocate one cleanup budget for outcome capture/write; interruption cleanup consumes its remaining budget if part of the same unwinding sequence. Do not reset five seconds for each nested `finally` or link cleanup cancellation to an already-cancelled request token.

If there is no active invocation, interruption/pre-dispatch non-dispatch cleanup gets a fresh bounded budget. Checkpoint writes and model calls always use request cancellation. Cleanup timeouts are journal failures with operation/stage diagnostics, not evidence that the function was cancelled. Tests should use `FakeTimeProvider` or deterministic gates rather than real five-second waits.

Telemetry: keep existing tool-name/call-count instrumentation at the shared invocation boundary with compatibility tests. Retain the existing AI conversation activity in its layer if Core cannot reuse `Telemetry` without a dependency cycle; use explicit activity metadata for journal stages and avoid counting the same call twice. Never tag payloads or exception data containing tool arguments/results.

## Deliberate repeat and MCP behavior

Allocate a new attempt every time a caller explicitly submits a call to the executor, even when the tool name, arguments, provider call ID, and response position match earlier evidence. This is not a deduplication or retry guard. An interrupted scope itself is terminal, so a caller starts a new scope for an intentional recovery attempt; no store query triggers invocation.

MCP transport retries, business success fields, and idempotency keys remain tool/application responsibilities. Use an MCP-shaped fake `AIFunction` in unit tests and a loopback MCP fixture only if needed to verify SDK invocation adaptation; no production MCP server, credentials, or state-changing network calls are required.

## Success verification criteria

| Scenario | Required assertions |
| --- | --- |
| Normal return/null/throw/cancellation | Exact call ID/result/exception compatibility; correct scalar observation persisted |
| Side effect then throw/cancel | External test counter changes, record says `Threw`/`Cancelled`, review never claims no effect |
| Checkpoint failure | Function entry signal never fires, no subsequent model request, journal stage exposed |
| Cancellation after checkpoint but before entry | No side effect, same attempt becomes known non-dispatch if recorded; failed recording leaves unknown |
| Outcome write failure or capture failure | Function entered once; next tool and continuation counts stay zero; failure differs from tool error |
| Serial two-call execution | Events order checkpoint A, entry A, outcome A, checkpoint B; B cannot start before A's durable outcome |
| Reused IDs and deliberate repeat | Fresh attempt per submission and unchanged provider call IDs; no suppression or replay |
| Caller cancellation during cleanup | Observation write receives a non-cancelled independent token and stops within configured budget |
| Tool ignores cancellation | Await actual completion, capture actual observation, never manufacture a cancellation outcome |
| Disabled context | Existing missing/throw/cancellation semantics preserved and no journal operation attempted |

Exit gate: the executor's event ordering and failure behavior are proven by gates/spies, and real SQLite integration demonstrates checkpoint/outcome persistence without transactions held while the function runs.

## Implementation evidence and exit gate

Phase 03 is implemented in [ToolExecutor.cs](../src/Core/Execution/ToolExecutor.cs).
Resolution uses the first ordinal name match and preserves provider IDs, argument types, result
objects, nulls, and original tool exceptions. Every explicit submission calls the context's fresh
checkpoint allocator. Journal operations are outside the function-error catch; failures retain the
provisional observation/result and SQLite's authoritative revision when a minimal capture marker
committed. Request cancellation is checked after checkpointing and again immediately before entry.

The internal context now supplies `GetCleanupToken(TimeSpan timeout, TimeProvider timeProvider)`.
Its owner keeps that independent token alive through outcome persistence and interruption cleanup,
then disposes it after unwinding or successful operation completion. The budget starts when cleanup
is needed, so it never times out the actual function await. Cleanup expiry has a distinct
`CleanupTimeout` stage and cannot manufacture a tool cancellation observation.

[ToolExecutionTelemetry.cs](../src/Core/Execution/ToolExecutionTelemetry.cs) owns the existing
activity source, meter, and tool counter; AI's public `Telemetry` fields alias those same instances.
Both the unchanged conversation path and the executor emit the existing activity/counter names
once per submission. Executor tags contain only tool name, turn/attempt identity, and journal stage.
There is no dependency from Core to AI and no added public execution type.

Verification on 2026-11-19:

- [Executor tests](../tests/Core.Tests/Execution/ToolExecutorTests.cs): **33 passed**. Explicit
  context spies and deterministic gates prove checkpoint/entry/outcome ordering, serial outcome
  gating, fresh attempts for reused IDs/positions, disabled behavior, original results/exceptions,
  side effects followed by throw/cancellation, checkpoint and outcome failures, confirmed
  cancellation on the same checkpoint, independent cleanup, shared remaining budget, timeout,
  actual late return, non-dispatch, usage errors, safe telemetry, and the public API boundary.
- [SQLite executor tests](../tests/Storage.Sqlite.Tests/JournalExecutorTests.cs): **15 passed**.
  File-backed reopen checks preserve checkpoint/outcome/correlated snapshots, returned null,
  structured SDK `CallToolResult` values (including `IsError = true`), throw/cancellation, confirmed
  non-dispatch, and deliberate repeats. An independent connection commits another turn while the
  function is paused, proving no SQLite write transaction spans its await. Faults injected after
  actual writes roll back checkpoint/outcome evidence; result/transcript capture faults retain a
  durable minimal observation. The explicit test coordinator retains provisional evidence and
  latches failure through successful interruption cleanup.
- `dotnet build Simulacrum.slnx --no-restore -v minimal`: all projects built with **zero warnings/errors**.
- `dotnet test tests/Core.Tests/Core.Tests.csproj --no-build --no-restore --filter 'TestCategory=Unit|FullyQualifiedName~StreamingResponseExtensionsTests' -v minimal`: **380 passed**.
- `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj --no-build --no-restore -v minimal`: **196 passed**.
- `dotnet test tests/AI.Tests/AI.Tests.csproj --no-build --no-restore -v minimal`: **131 passed**, including the existing application API allowlist and conversation/tool suites.
- Modified documentation links and `git diff --check` passed.

Exit gate is satisfied for Phase 03: explicit-context ordering/failure tests and real SQLite
persistence prove the invocation boundary. Operational scopes, automatic conversation routing,
and model/history commit orchestration remain the gates of Phases 04-06.
