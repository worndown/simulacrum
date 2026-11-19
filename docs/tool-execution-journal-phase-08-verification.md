# Phase 08: Failure matrix, process recovery, and release verification

Prerequisites: [phases 01-07](tool-execution-journal-implementation-plan.md). Parent: [roadmap](tool-execution-journal-implementation-plan.md).

## Objective and implementation surface

Prove the feature's externally meaningful guarantees with deterministic unit tests, real file-backed SQLite integration, and controlled child-process termination. Build/release checks verify opt-in compatibility and package boundaries. Tests should assert observed side effects, durable evidence, history visibility, and execution counts rather than mirror private implementation details.

Implemented and verified on 2026-11-19. The original acceptance matrix remains below; actual fixtures, commands and results are recorded in [implementation evidence](#implementation-evidence-and-exit-gate).

## Test organization and fixtures

| Project/location | Planned coverage and reusable fixtures |
| --- | --- |
| `tests/Core.Tests/Execution/` | Shared executor, raw scopes, result/cancellation compatibility, capture lifecycle; explicit journal-context spy and deterministic function gates |
| `tests/AI.Tests/Chat/` | Automatic/manual service scope orchestration, shaping, roundtrip limits, early disposal and rollback; extend `FakeChatClient`/service harness |
| `tests/Storage.Sqlite.Tests/` | Migration, serialization, retention, atomic commit, concurrency and reopen; extend existing store transaction gates/interceptors |
| Proposed test-only child-process harness | Kill at invocation/commit boundaries against a temporary SQLite file and independent durable effect log |
| Consumer/sample fixture | Existing API implementation compatibility, raw/manual/automatic usage examples, package dependency/DI construction |

Use `TaskCompletionSource` with asynchronous continuations, existing `WriteGate`/`ConnectionSignal` transaction support, and bounded waits. Do not rely on sleeps, machine timing, production network credentials, real external writes, or LLama model downloads. Use `FakeTimeProvider` to verify timeout/cancellation policies where possible.

A journal spy exposes ordered events and injection points for begin/checkpoint/outcome/snapshot/interrupt/commit failure. Tool fakes maintain an independent effect counter/log and can return, throw after changing state, cancel before/after changing state, or ignore request cancellation until a gate releases. Model fakes track requests and inspect exact messages/correlated results.

## Mandatory behavior matrix

| ID | Trigger | Evidence/history/execution assertions |
| --- | --- | --- |
| V01 | Automatic tool return followed by successful final response | One attempt, `Returned`, original structured result, all messages committed, completed journal |
| V02 | Tool returns then final model call throws | Returned observation/result survives; no messages from logical turn in ordinary history; no automatic repeat |
| V03 | Tool returns then final model call/request is cancelled | Outcome cleanup uses independent token; interrupted journal; baseline history unchanged |
| V04 | Tool changes effect counter then throws | Counter proves effect, `Threw` recorded; error result preserves call ID/exception; never assert effect rollback |
| V05 | Cancellation thrown inside tool after effect | `Cancelled` observation, interrupted scope, effect retained; no continuation |
| V06 | Missing tool | Terminal `NotInvoked/MissingTool`, existing result text and call correlation, no tool entry |
| V07 | Request cancelled before dispatch | No function entry; non-dispatch evidence where cleanup succeeds; original cancellation remains inspectable |
| V08 | Cancellation after checkpoint but before entry | Same attempt becomes confirmed non-dispatch if terminal write succeeds; if write fails, checkpoint remains unknown |
| V09 | Checkpoint database/capture failure | Zero tool invocations, journal-specific failure, no continuation or history commit |
| V10 | Outcome database write failure after return | Exactly one entry/effect; unresolved checkpoint; no second tool/model request; in-memory observation exposed separately |
| V11 | Outcome result serialization failure | Minimal durable observation/capture-error marker; turn stops; reopen retains marker and explicit missing result |
| V12 | Two calls in a single model response | Invocation order serial; B starts only after A's durable outcome; transcript retains both original positions/results |
| V13 | Reused provider call ID in one/later responses/turns | No uniqueness failure/deduplication; distinct attempt IDs/occurrences and retained provider IDs |
| V14 | Deliberate repeated executor submission | Fresh attempt on each explicit submission; no automatic replay/retry from stored evidence |
| V15 | Local argument/preflight construction error | Confirmed non-dispatch, compatible model-facing failure if applicable, no function entry |
| V16 | Tool ignores request cancellation and later returns | Await actual completion; record actual `Returned`; cancelled logical turn never continues |
| V17 | Caller token already cancelled during outcome/cleanup | Required cleanup receives independent bounded token, not request-linked cancellation |
| V18 | Cleanup timeout/outcome failure plus original tool/model error | Stage-specific journal failure and original error both inspectable; no invented invocation outcome |
| V19 | Successful raw-client response/tool/continuation | No conversation store required; one scope and ordered correlation; standalone journal completes |
| V20 | Abandoned raw/in-memory scope | One interruption snapshot, no completion, reopen exposes evidence without invoking |
| V21 | Successful grouped manual streamed exchange | Calls eligible only after full successful stream; one turn across invocation/continuation/commit; history saved once |
| V22 | Stream yields calls then throws/cancels | Every call from failed stream ineligible, invocation count zero, partial updates captured on cleanup |
| V23 | Early stream break/explicit enumerator disposal | `finally` captures partial data and marks interruption; no collected tool execution or history commit |
| V24 | Provider enumerator disposal/aggregation throws | Stream is not declared successful; raw updates available as partial evidence; calls ineligible |
| V25 | Tool returns then manual continuation stream fails/disposes | Earlier outcome survives; whole grouped turn excluded from history |
| V26 | Mixed streamed/non-streamed manual responses | Monotonic request indices, exact message order, no duplicate result append, runtime provider metadata preserved |
| V27 | Commit with outstanding call/open stream/roundtrip exhaustion | No commit; typed incomplete reason; enabled automatic path interrupts, disabled path retains old roundtrip behavior |
| V28 | Foreign call reference/concurrent scope operations | Reject before dispatch; no journal/result corruption or deadlock |
| V29 | SQLite atomic append/create fault before commit | History/FTS and journal completion both absent; earlier invocation evidence retained |
| V30 | Two journal mutations share expected version | Exactly one succeeds, the other conflicts; snapshots/observations never overwrite each other |
| V31 | Two completed turns append from same baseline | One succeeds; other history append conflicts while its attempt evidence remains reviewable |
| V32 | Conversation renamed/moved/flagged during execution | Preserve current metadata/path; append uses message-count token; no false timestamp-based conflict |
| V33 | Conversation deleted during execution | Commit fails missing-conversation; journal remains; no recreate/re-execution |
| V34 | Initial conversation generation/creation fails | No ordinary conversation/messages/folders from failed create; journal retains allocated conversation ID |
| V35 | Usage recording fails after atomic commit | Journal/history remain complete; typed post-commit diagnostics; no duplicate messages/tools on handling |
| V36 | Lost acknowledgement after atomic commit | Read-only reconciliation finds completion where possible; otherwise accurate may-have-committed error; no replay or status regression |
| V37 | SQLite migration/reopen | Current supported schema upgrades additively; prior rows/FTS identical; new evidence survives reopening |
| V38 | Single/bulk/recursive history deletion | Journal survives all history deletion paths; no automatic expiry; explicit purge removes only requested evidence |
| V39 | Unsupported/corrupt journal payload | Scalar evidence/classification available with read diagnostics; list continues for other records |
| V40 | Review acknowledgement/version races | Exactly reviewed revision marked; execution version unchanged by review; newer evidence becomes unreviewed |
| V41 | Old active record belonging to another owner | Query/startup does not infer cancellation, steal owner, run tools, or mutate status |
| V42 | Explicit active/completed purge | Revision checks enforced; active flag required; history/usage unaffected; no background purge |
| V43 | Disabled journaling/custom store | Existing tool/result/stream/persistence tests pass; no journal writes/capability requirement |
| V44 | Options/DI backend mismatch | Defaults disabled; explicit begin opt-in works; invalid automatic configuration fails before tool entry |
| V45 | Context shaping and history reload after interruption | Shape completed baseline once; current turn verbatim; incomplete journal never enters later model history |
| V46 | Repeated successful commit/dispose | Cached successful result, no second history/usage write, completed status never becomes abandoned |
| V47 | Explicit orphan sweep after single/bulk/recursive conversation deletion | All eligible conversation-backed orphan turns/attempts removed with exact counts; journals for surviving conversations, history/FTS, and usage unaffected |
| V48 | Failed creation versus raw/in-memory/unassociated evidence | Interrupted failed-create conversation-backed turn qualifies; raw/in-memory modes and null-ID journals are retained even without conversation rows |
| V49 | Active orphan first turn/live owner/crash remnant | Default sweep skips active status regardless of age and returns skipped count; after execution is quiesced, explicit active override removes eligible remnants without executing/cancelling tools |
| V50 | Orphan sweep races with creation or state changes | Existence/status predicates are evaluated under the immediate transaction, not a stale client scan; a conversation present at selection protects its journal; active first-turn default exclusion prevents premature purge |
| V51 | Orphan cutoff, cancellation, and repeated sweep | Strict creation cutoff respected; cancellation before commit rolls back parent/attempt deletion together; successful repeat returns zero when no new eligible orphans exist |

Parameterize meaningful cases across automatic non-streaming, manual non-streaming, manual streaming, and raw-client paths. Do not run every permutation mechanically when it asserts the same boundary; make the coverage map explicit for shared executor versus distinct lifecycle/stream behavior.

## Real process termination matrix

Use a test-only child process coordinated by named pipes or explicit gate files. A parent supervisor waits for a precise signal and force-terminates the child, then reopens SQLite in a separate fresh process/store. The tool writes and flushes a separate durable effect log before signalling an external-effect boundary. The log is test evidence independent of the journal/history transaction.

Proposed harness contracts: `Task<CrashScenarioResult> RunAsync(CrashScenario scenario, CancellationToken cancellationToken)` and `Task SignalAndWaitAsync(CrashBoundary boundary, CancellationToken cancellationToken)`. `CrashScenarioResult` includes process exit, effect-log entries, journal review, ordinary messages/FTS, and supervisor observations. Failpoints are test-only gates/interceptors; no production kill/debug API is added.

| Termination boundary | Expected durable state after restart |
| --- | --- |
| Before checkpoint commit | No invocation/effect; no committed attempt or only initial active turn; no history |
| After checkpoint commit, before tool entry | Unknown checkpoint; effect log empty; review still uses conservative may-have-run advisory |
| After external effect, before function returns | Unknown checkpoint; effect log present; no history; no restart replay |
| After return, before outcome commit | Unknown checkpoint; effect log present; normal return cannot be inferred durably |
| After outcome commit, before model continuation/final completion | Recorded observation/result; incomplete active turn; no ordinary turn history |
| During atomic history/journal transaction before commit | SQLite rolls back history/FTS/completion together; earlier tool evidence survives |
| After atomic commit, before service receives acknowledgement/records usage | History and completed journal both present; usage may be absent; restart never re-executes |
| During stream after last durable boundary | Only boundary snapshot is guaranteed; later partial output may be lost; calls are not replayed |

For each case query evidence twice and confirm queries cause zero effect-log additions. Add a live-owner test: one process holds a function gate while a second queries old active evidence; no cancellation/status change/ownership takeover occurs. Close child connections and test-owned files cleanly; use unique temporary paths and bounded supervisor waits.

## Serialization and data isolation checks

Use representative arguments/results: nested arrays/objects, Unicode, numbers/booleans, cloned `JsonElement`, returned null, `TextContent`/function content, serializable MCP structured content, safe provider additional-property strings, unsupported SDK object, and a deliberately unserializable value. Confirm original in-memory provider replay objects survive live continuation while persisted captures omit runtime objects.

Snapshot/evidence text must not appear in normal `SearchAsync`, `SearchRawAsync`, conversation listings, or model requests after interruption. Verify with a distinctive journal-only string and subsequent conversation completion. Explicit journal purge must not alter completed ordinary history or usage records.

Orphan cleanup tests must distinguish real conversation-backed orphans from legitimate raw/in-memory/unassociated journals and from an active first turn awaiting conversation creation. Verify deletion does not itself trigger cleanup; only the explicit maintenance call does. Use transaction gates to prove cancellation and concurrent writes cannot split parent/attempt deletion or act on stale orphan eligibility.

## Build, compatibility, and documentation gates

Run from repository root:

- `dotnet build Simulacrum.slnx -c Release`.
- `dotnet test tests/Core.Tests/Core.Tests.csproj -c Release`.
- `dotnet test tests/AI.Tests/AI.Tests.csproj -c Release`.
- `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj -c Release`.
- `dotnet test tests/Chat.Tests/Chat.Tests.csproj -c Release` if sample/legacy streaming integration changes affect that application.

Add public API boundary checks: the 18 phase 01 execution types plus only `JournaledTurnScope`/`ModelRequestCapture` from phase 04, and the 7 conversation types. Consumer fixtures must obtain `store.Journal`, use journal-issued reviews for acknowledgement/purge, and use scopes for invocation; no public backend/executor/context, command hierarchy or writable ledger record may be required. Internal failpoint/spy fixtures use friend-assembly access. Keep unknown projection separate from terminal database observations and verify wrong-backend review rejection before writes.

The complete offline target suites are the release gate; focused filters may speed phase development. Native LLama acceptance and credentialed provider integration run only if implementation touches those paths or shared verification reveals an adapter concern. Do not require external state-changing tools to validate journaling.

Check package assembly/dependency layout: Core/Abstractions changes remain bundled in `Simulacrum.AI`, SQLite uses the new core contracts and updates its minimum dependency deliberately at release, and EF design/runtimeconfig/native assets do not leak unexpectedly. Compile consumer fixtures using existing constructor/method signatures and a custom store/service implementation. Compile future guide examples for raw, automatic, manual streaming, query/acknowledge, and explicit purge.

Verify the additive migration/model snapshot is clean (`HasPendingModelChanges` false), fresh databases apply exactly two migrations, and the current supported database upgrade retains exact existing rows/search results. Historical incompatible database rejection remains unchanged and preserves data.

## Success verification criteria and release acceptance

All mandatory matrix items must have a named passing test or an explicit mapped shared-boundary assertion. Every process-termination boundary must pass against a file-backed SQLite database. No unresolved failure may be explained as exactly-once execution, assumed cancellation, or successful rollback of external effects.

The final implementation review records the actual test commands/results, migration upgrade/reopen evidence, compatibility consumer results, and any documented limitation in capture fidelity or ancillary usage reconciliation. Do not substitute the source assessment's old test counts for fresh results.

Exit gate: invocation ordering, durable observations, atomic history completion, manual streaming eligibility, retention/review semantics, and disabled-mode compatibility all pass. No automatic tool replay, deduplication, expiry, or effects rollback is introduced.

## Implementation evidence and exit gate

[Test-ToolExecutionJournal.ps1](../scripts/Test-ToolExecutionJournal.ps1) is the reproducible release gate, also run by the [offline verification workflow](../.github/workflows/verify-tool-execution-journal.yml). It builds the complete solution, runs all four offline suites, verifies every V01-V51 mapping against passing TRX method definitions, packs both packages under unique local versions, validates assemblies/dependencies/symbols/native boundaries, and compiles/runs a consumer with package references only. It saves packages and TRX reports under `artifacts/phase08/<run-id>/`. NuGet dependency restore can use the network; test execution uses only deterministic local fakes and temporary SQLite files.

The authoritative per-ID coverage map is [journal-verification-map.json](../tests/journal-verification-map.json). Each listed method must pass, including all its parameterized cases; missing IDs, renamed/unexecuted methods, failures or skips fail the gate. Shared executor assertions cover invocation semantics across every caller. SQLite scope tests cover raw/in-memory capture; automatic conversation tests cover shaping, rollback and commit; manual-turn tests cover grouped streamed/non-streamed lifecycles. This avoids mechanical permutations while testing each distinct boundary.

| Boundary group | Named passing assertions |
| --- | --- |
| V01-V18: invocation observations, ordering, cancellation and required writes | `ToolExecutorTests`, `JournalExecutorTests`, `JournalLedgerTests`, `JournalConversationTests` and `JournalScopeTests`; independent counters prove effects after exceptions/cancellation and unresolved outcomes remain unknown. `JournalReleaseTests.ReusedProviderId_AcrossResponsesAndTurnsExecutesEveryOccurrenceWithFreshAttempts` adds reused IDs across same/later responses and separate turns. |
| V19-V28, V46: scopes, manual streams and repeated completion | `JournalScopeTests`, `JournalManualTurnTests`; failed/disposed/invalid streams dispatch no collected calls, earlier results survive continuation failure, repeated commit/dispose retains completion and writes history/usage once. |
| V29-V36: atomic completion, metadata/concurrency and ancillary errors | `JournalConversationTests`, `JournalConversationCommitTests`, `JournalTransactionTests`; faults occur after actual SQL writes, concurrent appends preserve losing evidence, commit acknowledgement reconciliation is read-only, and usage failures preserve committed history. |
| V37-V42: additive schema, read diagnostics, review and purge | `JournalSchemaTests.UpgradeFromInitialMigration_PreservesEveryHistoryFolderContentUsageAndSearchRow`, `FreshSchemaTests`, `JournalLedgerTests`, `JournalMaintenanceTests`, `JournalTransactionTests`; all old rows/FTS are compared exactly, model drift is absent, fresh databases apply two migrations, and corrupt evidence remains classifiable. |
| V43-V45: disabled defaults, custom ports and history isolation | `ConversationExecutionContractTests`, `JournalConfigurationTests`, legacy conversation/streaming suites, and `JournalReleaseTests.InterruptedEvidence_StaysOutOfReloadedModelHistoryListingsAndSearchAndPurgePreservesUsage`; a distinctive evidence string stays out of both search APIs, listings and subsequent model requests, and review/purge preserves every non-journal row. |
| V47-V51: explicit orphan maintenance | `JournalMaintenanceTests`, `JournalTransactionTests`; exact counts, active/raw/in-memory exclusions, strict cutoff, repeated sweeps and immediate-transaction races/cancellation are verified. |

[JournalCrashHarness](../tests/JournalCrashHarness/Program.cs) is a test-only console application with friend access to internal gates. [JournalCrashTests](../tests/Storage.Sqlite.Tests/JournalCrashTests.cs) starts the child, waits for an exact named-pipe boundary, forcibly kills it, then inspects SQLite in two independently started processes. Its separate effect log is flushed to disk and closed before signalling. Gates use real uncommitted SQLite writes or the existing test ledger/commit wrappers; production exposes no kill/failpoint API. Supervisor waits are bounded, process output is drained, and children/pipes/logs are cleaned up on failure.

| Crash boundary | Verified restart evidence |
| --- | --- |
| Before checkpoint commit | Active initial turn, zero attempts/effects/history; uncommitted checkpoint/snapshot roll back. |
| After checkpoint commit, before function entry | One unknown checkpoint, empty effect log, conservative advisory; no history. |
| After external effect, before function return | One unknown checkpoint, one durable effect, no history. |
| After return, before outcome commit | One unknown checkpoint, one durable effect; return cannot be inferred from persisted data. |
| After outcome commit, before continuation | Returned/result present; active incomplete turn and no history. |
| Before atomic history/journal commit | Both append and creation roll back history/FTS/completion (and creation folders); earlier returned evidence survives. |
| After atomic commit, before acknowledgement/usage | Both append and creation retain four ordinary messages, FTS and completed journal; usage is absent. |
| During continuation stream after durable outcome | Earlier return survives; later partial text/calls are absent from snapshots/history and are never replayed. |
| Old live owner queried from separate processes | Status/version/owner and every durable row remain identical while the function stays gated; releasing the original owner completes with no additional effect. |

These are **11 passing process tests**: eight termination boundaries, separate append/create cases at both atomic boundaries, and one live-owner case. Both restart inspections compare every durable table and the independent effect log to verify no query/startup replay or status/ownership mutation.

`JournalReleaseTests.RepresentativeValues_PreserveLiveResultAndReopenDetachedEvidence` adds six null/nested/Unicode/number/boolean/array/JSON/AI-content/MCP cases against real SQLite. Live continuation keeps the original result; reopening retains detached arguments/results after the original JSON document is disposed. Existing codec/stream tests verify runtime provider objects survive live use and are omitted from durable capture, while unsupported/unserializable values produce explicit capture diagnostics/minimal outcomes.

[JournalPackageConsumer](../tests/JournalPackageConsumer/Program.cs) shares the actual guide methods and public custom-store fixture without friend access or project references. It executes automatic, manual streaming, raw capture, application-owned streaming, review, acknowledgement, single-turn/orphan purge, the original public service constructor and an external service that omits the new default interface member. Four deliberate invocations produce exactly four effects; review/purge adds none. `JournalApplicationApiTests.PublicSurface_IsLimitedToApplicationTypes` verifies the 18 execution application types plus two scope/capture types and seven conversation types; internal protocol/record/executor types remain hidden.

The SQLite default minimum `SimulacrumAiVersion` is deliberately raised to **1.5.0** for the journal-bearing release. Local gate packages use unique `1.5.0-phase08-*`/`1.3.0-phase08-*` versions and explicitly align SQLite's dependency with that AI package. Package validation checks the exact lower-bound dependency, six bundled AI assemblies, the single SQLite assembly, symbols, no internal-package dependencies/EF Design/runtimeconfig/test/native-content leaks, and restored transitive PDFium/SkiaSharp/CUDA/MTMD assets. No packages are published.

Final verification on 2026-11-19:

| Command (Release) | Result |
| --- | --- |
| `dotnet build Simulacrum.slnx -c Release` | 0 warnings, 0 errors |
| `dotnet test tests/Core.Tests/Core.Tests.csproj -c Release --no-build` | 617 passed, 0 failed/skipped |
| `dotnet test tests/AI.Tests/AI.Tests.csproj -c Release --no-build` | 145 passed, 0 failed/skipped |
| `dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj -c Release --no-build` | 349 passed, 0 failed/skipped, including 11 process tests and 8 release tests |
| `dotnet test tests/Chat.Tests/Chat.Tests.csproj -c Release --no-build` | 56 passed, 0 failed/skipped |
| `./scripts/Test-ToolExecutionJournal.ps1` | V01-V51 mapped and passing; both package validators and packed public consumer passed |

Total: **1,167 offline tests passed**. Evidence for the final complete run is in `artifacts/phase08/3952b0c9043140b0a1402983eaee15d1/` (TRX reports and packages). The SQLite packer emits its existing informational missing-README notice; assembly/dependency/package checks pass. Native LLama/provider integration is unnecessary because this phase changes verification/package metadata and exposes no adapter concern.

The tested limits remain intentional: output since the last durable boundary can be lost on termination; a checkpoint alone cannot establish external effects; usage may be absent or partial after a completed atomic commit, and ambiguous commit acknowledgement never triggers replay. **Phase 08's exit gate is satisfied.**
