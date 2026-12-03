using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Protocol;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite.Entities;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalExecutorTests : SqliteStoreTestBase
{
    private static readonly ToolCallPosition Position = new(0, 1, 0, 0);
    private ToolExecutor Executor => new(this.Time, new ToolExecutionJournalOptions());

    [TestMethod]
    public async Task CheckpointAndOutcome_AreDurableAndNoWriteTransactionIsHeldDuringFunctionAwait()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        using SqliteConversationStore other = await this.CreateStoreAsync(path);
        FunctionCallContent call = Call();
        using LedgerContext context = await LedgerContext.BeginAsync(store, this.Time, call);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubFunction tool = new(async (arguments, _) =>
        {
            Assert.AreEqual(7, arguments["count"]);
            Assert.AreEqual("日本語🙂", arguments["text"]);
            entered.TrySetResult();
            await finish.Task;
            return "observed";
        });
        Task<FunctionResultContent> invocation = this.Executor.InvokeAsync(call, Options(tool), Position, context);
        Task<ExecutionTurnRecord>? independentWrite = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            ExecutionReviewRecord checkpoint = (await other.Journal.GetReviewAsync(context.Identity.TurnId))!;
            Assert.AreEqual(ToolObservation.OutcomeUnknown, checkpoint.Attempts.Single().Observation);
            Assert.AreEqual("reused-provider-id", checkpoint.Attempts.Single().CallId);
            Assert.AreEqual(1L, checkpoint.ExecutionVersion);
            Assert.HasCount(2, checkpoint.Snapshots);
            Assert.HasCount(1, checkpoint.Snapshots[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToArray());

            // An independent writer on another connection must commit while the function is still blocked.
            independentWrite = Task.Run(() => ((IToolExecutionJournalStore)other).BeginTurnAsync(new BeginExecutionTurn(JournaledTurnIdentity.Create(), ExecutionPersistenceMode.Raw, null,
                new TurnTranscriptSnapshot(1, 0, this.Time.GetUtcNow(), [Build.User("independent")], [], []), this.Time.GetUtcNow())));
            await independentWrite.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(invocation.IsCompleted, "The external write must commit before the function finishes.");
        }
        finally
        {
            finish.TrySetResult();
            await invocation.WaitAsync(TimeSpan.FromSeconds(10));
            if (independentWrite is not null)
            {
                await independentWrite.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord outcome = (await reopened.Journal.GetReviewAsync(context.Identity.TurnId))!;
        Assert.AreEqual(ToolObservation.Returned, outcome.Attempts.Single().Observation);
        Assert.AreEqual("observed", ((JsonElement)outcome.Attempts.Single().Result!).GetString());
        Assert.AreEqual(2L, outcome.ExecutionVersion);
        FunctionResultContent captured = outcome.Snapshots[^1].Messages[^1].Contents.OfType<FunctionResultContent>().Single();
        Assert.AreEqual(call.CallId, captured.CallId);
        Assert.AreEqual("observed", ((JsonElement)captured.Result!).GetString());
    }

    [TestMethod]
    [DataRow("return")]
    [DataRow("null")]
    [DataRow("throw")]
    [DataRow("cancel")]
    [DataRow("late-return")]
    public async Task ObservationsAndStructuredMcpValues_SurviveReopening(string behavior)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        FunctionCallContent call = Call();
        using LedgerContext context = await LedgerContext.BeginAsync(store, this.Time, call);
        using CancellationTokenSource request = new();
        Exception? original = behavior == "cancel" ? new OperationCanceledException("side effect then cancelled", request.Token)
            : behavior == "throw" ? new InvalidOperationException("side effect then threw") : null;
        CallToolResult mcp = new()
        {
            IsError = true,
            Content = [new TextContentBlock { Text = "domain-level failure" }],
            StructuredContent = JsonSerializer.SerializeToElement(new { success = false, count = 7 })
        };
        int effects = 0, continuation = 0;
        StubFunction tool = new((_, _) =>
        {
            effects++;
            if (behavior is "cancel" or "late-return")
            {
                request.Cancel();
            }

            if (original is not null)
            {
                throw original;
            }

            return ValueTask.FromResult<object?>(behavior == "null" ? null : mcp);
        });
        if (behavior is "cancel" or "late-return")
        {
            OperationCanceledException error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            {
                await this.Executor.InvokeAsync(call, Options(tool), Position, context, request.Token);
                continuation++;
            });
            if (original is not null)
            {
                Assert.AreSame(original, error);
            }

            await context.InterruptAsync(TurnInterruptionReason.RequestCancellation);
        }
        else
        {
            FunctionResultContent result = await this.Executor.InvokeAsync(call, Options(tool), Position, context, request.Token);
            Assert.AreEqual(call.CallId, result.CallId);
            Assert.AreSame(original, result.Exception);
            if (behavior == "return")
            {
                Assert.AreSame(mcp, result.Result);
            }

            if (behavior == "throw")
            {
                Assert.AreEqual(original!.Message, result.Result);
            }

            if (behavior == "null")
            {
                Assert.IsNull(result.Result);
            }
        }

        Assert.AreEqual(1, effects);
        Assert.AreEqual(0, continuation);
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ToolExecutionReview attempt = (await reopened.Journal.GetReviewAsync(context.Identity.TurnId))!.Attempts.Single();
        Assert.AreEqual(behavior == "cancel" ? ToolObservation.Cancelled : behavior == "throw" ? ToolObservation.Threw : ToolObservation.Returned, attempt.Observation);
        Assert.AreEqual(call.CallId, attempt.CallId);
        Assert.AreEqual(7, ((JsonElement)attempt.Arguments!["count"]!).GetInt32());
        Assert.AreEqual("日本語🙂", ((JsonElement)attempt.Arguments["text"]!).GetString());
        Assert.IsNotNull(attempt.InvocationStartedAt);
        Assert.AreEqual(behavior != "cancel", attempt.ResultCaptured);
        if (behavior is "return" or "late-return")
        {
            JsonElement result = (JsonElement)attempt.Result!;
            Assert.IsTrue(result.GetProperty("isError").GetBoolean());
            Assert.IsFalse(result.GetProperty("structuredContent").GetProperty("success").GetBoolean());
        }

        if (behavior == "null")
        {
            Assert.IsNull(attempt.Result);
        }

        if (original is not null)
        {
            Assert.AreEqual(original.Message, attempt.Error!.Message);
        }
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("before")]
    [DataRow("checkpoint")]
    public async Task NonDispatch_KeepsOriginalCallAndOnlyOneAttempt(string boundary)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        FunctionCallContent call = Call();
        using LedgerContext context = await LedgerContext.BeginAsync(store, this.Time, call);
        using CancellationTokenSource request = new();
        if (boundary == "before")
        {
            request.Cancel();
        }

        if (boundary == "checkpoint")
        {
            context.AfterCheckpoint = () => request.Cancel();
        }

        int entries = 0;
        StubFunction tool = new((_, _) =>
        {
            entries++;
            return ValueTask.FromResult<object?>(null);
        });
        if (boundary == "missing")
        {
            Assert.AreEqual("Tool not found: lookup", (await this.Executor.InvokeAsync(call, null, Position, context)).Result);
        }
        else
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => this.Executor.InvokeAsync(call, Options(tool), Position, context, request.Token));
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ToolExecutionReview attempt = (await reopened.Journal.GetReviewAsync(context.Identity.TurnId))!.Attempts.Single();
        Assert.AreEqual(0, entries);
        Assert.AreEqual(ToolObservation.NotInvoked, attempt.Observation);
        Assert.AreEqual(boundary == "missing" ? NotInvokedReason.MissingTool : NotInvokedReason.CancelledBeforeDispatch, attempt.NotInvokedReason);
        Assert.AreEqual(boundary == "checkpoint", attempt.CheckpointedAt is not null);
        Assert.IsNull(attempt.InvocationStartedAt);
        Assert.AreEqual(call.CallId, attempt.CallId);
        if (boundary == "checkpoint")
        {
            Assert.AreEqual(context.LastCheckpoint!.AttemptId, attempt.AttemptId);
        }
    }

    [TestMethod]
    public async Task DeliberateRepeat_AllocatesNewAttemptsWithReusedProviderIdAndPosition()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        FunctionCallContent call = Call();
        using LedgerContext context = await LedgerContext.BeginAsync(store, this.Time, call);
        int entries = 0;
        StubFunction tool = new((_, _) => ValueTask.FromResult<object?>(++entries));
        for (int i = 0; i < 3; i++)
        {
            if (i > 0)
            {
                context.Messages.Add(new ChatMessage(ChatRole.Assistant, [call]));
            }

            await this.Executor.InvokeAsync(call, Options(tool), Position, context);
            context.FinishSuccessfulOperation();
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(context.Identity.TurnId))!;
        Assert.AreEqual(3, entries);
        Assert.HasCount(3, review.Attempts.Select(a => a.AttemptId).Distinct().ToArray());
        CollectionAssert.AreEqual(new long[] { 0, 1, 2 }, review.Attempts.Select(a => a.AttemptSequence).ToArray());
        Assert.IsTrue(review.Attempts.All(a => a.CallId == call.CallId && a.ContentIndex == Position.ContentIndex));
    }

    [TestMethod]
    [DataRow("checkpoint")]
    [DataRow("outcome")]
    [DataRow("cancel-after-checkpoint")]
    [DataRow("capture-result")]
    [DataRow("capture-transcript")]
    public async Task PersistenceFailure_StopsExchangeAndKeepsUnknownOrMinimalObservationReviewable(string boundary)
    {
        string path = this.NewDbPath();
        AfterWriteFault fault = new(boundary == "checkpoint");
        using SqliteConversationStore store = await StoreTransactionTestSupport.CreateAsync(path, this.Time, fault);
        FunctionCallContent call = Call();
        using LedgerContext context = await LedgerContext.BeginAsync(store, this.Time, call);
        using CancellationTokenSource request = new();
        if (boundary == "cancel-after-checkpoint")
        {
            context.AfterCheckpoint = () => request.Cancel();
        }

        fault.Armed = boundary is "checkpoint" or "outcome" or "cancel-after-checkpoint";
        int entries = 0, continuations = 0;
        object value = boundary == "capture-result" ? new UncapturableResult() : "observed";
        StubFunction tool = new((_, _) =>
        {
            entries++;
            if (boundary == "capture-transcript")
            {
                context.Messages.Add(new ChatMessage(ChatRole.Assistant, [new FunctionResultContent("unsupported", new UncapturableResult())]));
            }

            return ValueTask.FromResult<object?>(value);
        });
        ToolExecutionJournalException failure = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(async () =>
        {
            await this.Executor.InvokeAsync(call, Options(tool), Position, context, request.Token);
            await this.Executor.InvokeAsync(call, Options(tool), Position, context, request.Token);
            continuations++;
        });
        bool capturedMinimum = boundary.StartsWith("capture", StringComparison.Ordinal);
        bool entered = boundary is not "checkpoint" and not "cancel-after-checkpoint";
        Assert.AreEqual(entered ? 1 : 0, entries);
        Assert.AreEqual(0, continuations);
        Assert.AreEqual(capturedMinimum, failure.EvidencePersisted);
        Assert.AreEqual(capturedMinimum ? "Capture" : "Write", failure.Stage);
        Assert.AreEqual(entered, failure.InvocationMayHaveStarted);
        if (entered)
        {
            Assert.AreEqual(ToolObservation.Returned, failure.ObservedOutcome);
            Assert.AreSame(value, failure.Result!.Result);
            Assert.AreSame(context.ProvisionalOutcome, failure.Observation);
        }

        if (boundary == "cancel-after-checkpoint")
        {
            Assert.IsInstanceOfType<OperationCanceledException>(failure.ExecutionError);
        }

        await context.InterruptAsync(TurnInterruptionReason.JournalFailure);

        // The explicit test context models the next phase's failure latch: even successful cleanup cannot release work.
        await Assert.ThrowsExactlyAsync<JournalInvalidTransitionException>(() => this.Executor.InvokeAsync(call, Options(tool), Position, context));
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(context.Identity.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual(TurnInterruptionReason.JournalFailure, review.InterruptionReason);
        if (boundary == "checkpoint")
        {
            Assert.IsEmpty(review.Attempts);
        }
        else
        {
            ToolExecutionReview attempt = review.Attempts.Single();
            Assert.AreEqual(capturedMinimum ? ToolObservation.Returned : ToolObservation.OutcomeUnknown, attempt.Observation);
            if (capturedMinimum)
            {
                Assert.IsFalse(attempt.ResultCaptured);
                Assert.IsNotNull(attempt.CaptureError);
                Assert.IsNull(attempt.Result);
            }
            else
            {
                Assert.IsNull(attempt.InvocationStartedAt);
            }
        }

        Assert.AreEqual(entered ? 1 : 0, entries);
        await AssertForeignKeysAsync(path);
    }

    private static FunctionCallContent Call() => new("reused-provider-id", "lookup", new Dictionary<string, object?> { ["count"] = 7, ["text"] = "日本語🙂" });
    private static ChatOptions Options(AIFunction tool) => new() { Tools = [tool] };

    private sealed class StubFunction(Func<AIFunctionArguments, CancellationToken, ValueTask<object?>> invoke) : AIFunction
    {
        public override string Name => "lookup";
        public override JsonElement JsonSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => invoke(arguments, cancellationToken);
    }

    private sealed class UncapturableResult
    {
        public Action Callback => () => { };
        public override string ToString() => throw new AssertFailedException("Journal capture cannot fall back to ToString.");
    }

    private sealed class AfterWriteFault(bool checkpoint) : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (this.Armed && eventData.Context!.ChangeTracker.Entries<ToolExecutionEntity>().Any(e => (e.Entity.Observation is null) == checkpoint))
            {
                this.Armed = false;
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(eventData.Context.Database.CurrentTransaction);
                throw new DbUpdateException("Injected after actual journal writes.");
            }

            return ValueTask.FromResult(result);
        }
    }

    // Explicit test coordinator only. Operational scopes and conversation routing remain Phases 04/05.
    private sealed class LedgerContext(IToolExecutionJournalStore ledger, TimeProvider time, ExecutionTurnRecord turn, List<ChatMessage> messages) : IToolExecutionContext, IDisposable
    {
        private CancellationTokenSource? cleanup;
        private Exception? failure;
        private ExecutionTurnRecord turn = turn;
        public List<ChatMessage> Messages { get; } = messages;
        public ToolInvocationCheckpoint? LastCheckpoint { get; private set; }
        public ToolInvocationOutcome? ProvisionalOutcome { get; private set; }
        public FunctionResultContent? ProvisionalResult { get; private set; }
        public Action? AfterCheckpoint { get; set; }
        public void Dispose() => this.cleanup?.Dispose();
        public JournaledTurnIdentity Identity => this.turn.Identity;

        public CancellationToken GetCleanupToken(TimeSpan timeout, TimeProvider timeProvider)
            => (this.cleanup ??= new CancellationTokenSource(timeout, timeProvider)).Token;

        public async Task<ToolInvocationCheckpoint> CheckpointInvocationAsync(FunctionCallContent call, ToolCallPosition position, CancellationToken cancellationToken)
        {
            if (this.failure is not null)
            {
                throw new JournalInvalidTransitionException(this.Identity.TurnId, "Required evidence failed; this scope cannot continue.");
            }

            ToolInvocationCheckpoint checkpoint = ToolInvocationCheckpoint.Create(this.Identity, position, call, time.GetUtcNow());
            await this.WriteAsync(() => ledger.CheckpointInvocationAsync(this.Write(), checkpoint, cancellationToken));
            this.LastCheckpoint = checkpoint;
            this.AfterCheckpoint?.Invoke();
            return checkpoint;
        }

        public async Task RecordNotInvokedAsync(FunctionCallContent call, ToolCallPosition position, NotInvokedReason reason, FunctionResultContent? result, CancellationToken cancellationToken)
        {
            ToolInvocationOutcome outcome = new(Guid.NewGuid(), ToolObservation.NotInvoked, reason, null, time.GetUtcNow(), result?.Result, result is not null,
                result?.Exception is { } error ? new ToolErrorDiagnostic(error.GetType().FullName!, error.Message, error.StackTrace) : null);
            this.ProvisionalOutcome = outcome;
            this.ProvisionalResult = result;
            await this.WriteAsync(() => ledger.RecordNotInvokedAsync(this.Write(result), call, position, outcome, cancellationToken));
            if (result is not null)
            {
                this.Messages.Add(new ChatMessage(ChatRole.Tool, [result]));
            }
        }

        public async Task RecordOutcomeAsync(ToolInvocationOutcome outcome, FunctionResultContent? result, CancellationToken cancellationToken)
        {
            this.ProvisionalOutcome = outcome;
            this.ProvisionalResult = result;
            await this.WriteAsync(() => ledger.RecordOutcomeAsync(this.Write(result), outcome, cancellationToken));
            if (result is not null)
            {
                this.Messages.Add(new ChatMessage(ChatRole.Tool, [result]));
            }
        }

        public static async Task<LedgerContext> BeginAsync(IToolExecutionJournalStore ledger, TimeProvider time, FunctionCallContent call)
        {
            List<ChatMessage> messages = [Build.User("question"), new(ChatRole.Assistant, [call])];
            ExecutionTurnRecord turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(JournaledTurnIdentity.Create(), ExecutionPersistenceMode.Raw, null,
                new TurnTranscriptSnapshot(1, 0, time.GetUtcNow(), messages, [], []), time.GetUtcNow()));
            return new LedgerContext(ledger, time, turn, messages);
        }

        public Task InterruptAsync(TurnInterruptionReason reason)
            => this.WriteAsync(() => ledger.InterruptTurnAsync(this.Write(this.failure is null ? null : this.ProvisionalResult),
                new TurnInterruption(reason, time.GetUtcNow()), cancellationToken: this.GetCleanupToken(TimeSpan.FromSeconds(5), time)));

        public void FinishSuccessfulOperation()
        {
            this.cleanup?.Dispose();
            this.cleanup = null;
        }

        private ExecutionWrite Write(FunctionResultContent? result = null)
            => new(this.Identity.TurnId, this.Identity.OwnerId, this.turn.Version,
                new TurnTranscriptSnapshot(1, this.turn.Snapshots[^1].Sequence + 1, time.GetUtcNow(), result is null ? this.Messages : [.. this.Messages, new ChatMessage(ChatRole.Tool, [result])], [], []), time.GetUtcNow());

        private async Task WriteAsync(Func<Task<ExecutionTurnRecord>> write)
        {
            try
            {
                this.turn = await write();
            }
            catch (Exception error)
            {
                this.failure = error;
                if (error is ToolExecutionJournalException { DurableTurn: { } durable })
                {
                    this.turn = durable;
                }

                throw;
            }
        }
    }
}