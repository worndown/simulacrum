using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Core.Tests.Execution;

[TestClass]
[TestCategory("Unit")]
public sealed class ToolExecutorTests
{
    private static readonly ToolCallPosition Position = new(2, 3, 4, 5);
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));
    private ToolExecutor Executor => new(this.time, new ToolExecutionJournalOptions());

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Return_PreservesOriginalCallArgumentsValueAndNull(bool journaled, bool returnsNull)
    {
        using SpyContext context = new(this.time);
        object nested = new[] { "日本語🙂", "second" };
        Dictionary<string, object?> args = new() { ["count"] = 7, ["nested"] = nested };
        object? value = returnsNull ? null : JsonSerializer.SerializeToElement(new { isError = true, content = new[] { new { type = "text", text = "domain failure" } } });
        FunctionCallContent call = new("provider-id", "lookup", args);
        StubFunction tool = new("lookup", (arguments, token) =>
        {
            Assert.AreEqual(7, arguments["count"]);
            Assert.AreSame(nested, arguments["nested"]);
            Assert.AreSame(args["nested"], arguments["nested"]);
            context.Events.Add("entry");
            this.time.Advance(TimeSpan.FromSeconds(1));
            return ValueTask.FromResult(value);
        });
        FunctionResultContent result = await this.Executor.InvokeAsync(call, Options(tool), Position, journaled ? context : null);
        Assert.AreEqual("provider-id", result.CallId);
        Assert.AreSame(value, result.Result);
        Assert.IsNull(result.Exception);
        if (journaled)
        {
            CollectionAssert.AreEqual(new[] { "checkpoint", "entry", "outcome" }, context.Events);
            ToolInvocationCheckpoint checkpoint = context.Checkpoints.Single();
            Assert.AreEqual("provider-id", checkpoint.CallId);
            Assert.AreEqual(Position, checkpoint.Position);
            Assert.AreSame(nested, checkpoint.Arguments!["nested"]);
            ToolInvocationOutcome outcome = context.Outcomes.Single();
            Assert.AreEqual(ToolObservation.Returned, outcome.Observation);
            Assert.IsTrue(outcome.ResultCaptured);
            Assert.AreSame(value, outcome.Result);
            Assert.AreEqual(checkpoint.CheckpointedAt, outcome.InvocationStartedAt);
            Assert.AreEqual(this.time.GetUtcNow(), outcome.ObservedAt);
            Assert.AreSame(result, context.Results.Single());
        }
        else
        {
            Assert.IsEmpty(context.Checkpoints);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SideEffectThenThrow_PreservesExceptionAndErrorResult(bool journaled)
    {
        using SpyContext context = new(this.time);
        InvalidOperationException original = new("effect may already exist");
        int effects = 0;
        StubFunction tool = new("lookup", (_, _) =>
        {
            effects++;
            throw original;
        });
        FunctionResultContent result = await this.Executor.InvokeAsync(Call(), Options(tool), Position, journaled ? context : null);
        Assert.AreEqual(1, effects);
        Assert.AreEqual("original", result.CallId);
        Assert.AreEqual(original.Message, result.Result);
        Assert.AreSame(original, result.Exception);
        if (journaled)
        {
            ToolInvocationOutcome outcome = context.Outcomes.Single();
            Assert.AreEqual(ToolObservation.Threw, outcome.Observation);
            Assert.AreEqual(typeof(InvalidOperationException).FullName, outcome.Error!.Type);
            Assert.AreEqual(original.Message, outcome.Error.Message);
            Assert.AreEqual(result.Result, outcome.Result);
            Assert.IsNotNull(outcome.InvocationStartedAt);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SideEffectThenCancellation_PersistsAndRethrowsOriginal(bool journaled)
    {
        using SpyContext context = new(this.time);
        using CancellationTokenSource request = new();
        OperationCanceledException original = new("tool cancelled", request.Token);
        int effects = 0;
        StubFunction tool = new("lookup", (_, token) =>
        {
            Assert.AreEqual(request.Token, token);
            effects++;
            request.Cancel();
            throw original;
        });
        OperationCanceledException error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => this.Executor.InvokeAsync(Call(), Options(tool), Position, journaled ? context : null, request.Token));
        Assert.AreSame(original, error);
        Assert.AreEqual(1, effects);
        if (journaled)
        {
            Assert.AreEqual(ToolObservation.Cancelled, context.Outcomes.Single().Observation);
            Assert.IsNull(context.Results.Single());
            Assert.IsFalse(context.Outcomes.Single().ResultCaptured);
            Assert.IsFalse(context.OutcomeTokenWasCancelled);
            Assert.AreEqual(request.Token, context.CheckpointToken);
            Assert.AreNotEqual(request.Token, context.OutcomeToken);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MissingTool_PreservesExactResultAndRecordsNonDispatch(bool journaled)
    {
        using SpyContext context = new(this.time);
        FunctionResultContent result = await this.Executor.InvokeAsync(Call(), null, Position, journaled ? context : null);
        Assert.AreEqual("original", result.CallId);
        Assert.AreEqual("Tool not found: lookup", result.Result);
        Assert.IsNull(result.Exception);
        Assert.IsEmpty(context.Checkpoints);
        if (journaled)
        {
            Assert.AreEqual(NotInvokedReason.MissingTool, context.Rejections.Single());
            Assert.AreSame(result, context.Results.Single());
        }
    }

    [TestMethod]
    public async Task Resolution_UsesFirstOrdinalMatchAndPreservesProviderId()
    {
        int calls = 0;
        StubFunction wrongCase = new("LOOKUP", (_, _) => throw new AssertFailedException("Name matching must be ordinal."));
        StubFunction first = new("lookup", (_, _) =>
        {
            calls++;
            return ValueTask.FromResult<object?>("first");
        });
        StubFunction duplicate = new("lookup", (_, _) => throw new AssertFailedException("Only the first match may run."));
        FunctionResultContent result = await this.Executor.InvokeAsync(Call(), Options(wrongCase, first, duplicate), Position);
        Assert.AreEqual("first", result.Result);
        Assert.AreEqual(1, calls);
        Assert.AreEqual("original", result.CallId);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreCancelledRequest_RecordsKnownNonDispatchWithIndependentBudget(bool failWrite)
    {
        using SpyContext context = new(this.time);
        using CancellationTokenSource request = new();
        request.Cancel();
        IOException failure = new("disk unavailable");
        context.OnNotInvoked = _ => failWrite ? Task.FromException(failure) : Task.CompletedTask;
        int entries = 0;
        StubFunction tool = new("lookup", (_, _) =>
        {
            entries++;
            return ValueTask.FromResult<object?>(null);
        });
        if (failWrite)
        {
            ToolExecutionJournalException error = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => this.Executor.InvokeAsync(Call(), Options(tool), Position, context, request.Token));
            Assert.AreSame(failure, error.JournalError);
            Assert.IsInstanceOfType<OperationCanceledException>(error.ExecutionError);
            Assert.IsFalse(error.InvocationMayHaveStarted);
            Assert.AreEqual("RecordNotInvoked", error.Operation);
        }
        else
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => this.Executor.InvokeAsync(Call(), Options(tool), Position, context, request.Token));
            Assert.AreEqual(NotInvokedReason.CancelledBeforeDispatch, context.Rejections.Single());
        }

        Assert.AreEqual(0, entries);
        Assert.IsEmpty(context.Checkpoints);
        Assert.IsFalse(context.NonDispatchTokenWasCancelled);
        Assert.AreEqual(1, context.BudgetStarts);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancellationAfterCheckpoint_TerminatesSameAttemptOrLeavesItUnknown(bool failOutcome)
    {
        using SpyContext context = new(this.time);
        using CancellationTokenSource request = new();
        context.OnCheckpoint = _ =>
        {
            request.Cancel();
            return Task.CompletedTask;
        };
        context.OnOutcome = _ => failOutcome ? Task.FromException(new IOException("write failed")) : Task.CompletedTask;
        int entries = 0;
        StubFunction tool = new("lookup", (_, _) =>
        {
            entries++;
            return ValueTask.FromResult<object?>(null);
        });
        if (failOutcome)
        {
            ToolExecutionJournalException error = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => this.Executor.InvokeAsync(Call(), Options(tool), Position, context, request.Token));
            Assert.AreEqual(context.Checkpoints.Single().AttemptId, error.AttemptId);
            Assert.AreEqual(ToolObservation.NotInvoked, error.ObservedOutcome);
            Assert.IsFalse(error.InvocationMayHaveStarted);
            Assert.IsInstanceOfType<OperationCanceledException>(error.ExecutionError);
            Assert.IsEmpty(context.Outcomes);
        }
        else
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => this.Executor.InvokeAsync(Call(), Options(tool), Position, context, request.Token));
            ToolInvocationOutcome outcome = context.Outcomes.Single();
            Assert.AreEqual(context.Checkpoints.Single().AttemptId, outcome.AttemptId);
            Assert.AreEqual(ToolObservation.NotInvoked, outcome.Observation);
            Assert.AreEqual(NotInvokedReason.CancelledBeforeDispatch, outcome.NotInvokedReason);
            Assert.IsNull(outcome.InvocationStartedAt);
        }

        Assert.AreEqual(0, entries);
        Assert.HasCount(1, context.Checkpoints);
        Assert.IsEmpty(context.Rejections);
    }

    [TestMethod]
    [DataRow("checkpoint", false)]
    [DataRow("outcome", false)]
    [DataRow("outcome", true)]
    public async Task RequiredWriteFailure_StopsSecondToolAndContinuationAndRetainsObservation(string stage, bool toolThrows)
    {
        using SpyContext context = new(this.time);
        IOException failure = new("payload-free test failure");
        InvalidOperationException original = new("tool error");
        if (stage == "checkpoint")
        {
            context.OnCheckpoint = _ => Task.FromException(failure);
        }
        else
        {
            context.OnOutcome = _ => Task.FromException(failure);
        }

        int entries = 0, continuations = 0;
        StubFunction tool = new("lookup", (_, _) =>
        {
            entries++;
            if (toolThrows)
            {
                throw original;
            }

            return ValueTask.FromResult<object?>("value");
        });

        async Task Exchange()
        {
            await this.Executor.InvokeAsync(Call(), Options(tool), Position, context);
            await this.Executor.InvokeAsync(Call(), Options(tool), Position, context);
            continuations++;
        }

        ToolExecutionJournalException error = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(Exchange);
        Assert.AreSame(failure, error.JournalError);
        Assert.AreEqual(stage == "checkpoint" ? "CheckpointInvocation" : "RecordOutcome", error.Operation);
        Assert.AreEqual("Write", error.Stage);
        Assert.AreEqual(stage == "checkpoint" ? 0 : 1, entries);
        Assert.AreEqual(0, continuations);
        Assert.IsEmpty(context.Outcomes);
        Assert.AreEqual(stage == "outcome", error.InvocationMayHaveStarted);
        if (stage == "outcome")
        {
            Assert.AreEqual(toolThrows ? ToolObservation.Threw : ToolObservation.Returned, error.ObservedOutcome);
            Assert.AreEqual(toolThrows ? original.Message : "value", error.Result!.Result);
            Assert.AreSame(toolThrows ? original : null, error.ExecutionError);
        }
    }

    [TestMethod]
    public async Task JournalCaptureFailure_PreservesCommittedRevisionAndProvisionalResult()
    {
        using SpyContext context = new(this.time);
        ExecutionTurnRecord durable = new(context.Identity, ExecutionPersistenceMode.Raw, ExecutionTurnStatus.Active, 2, null,
            this.time.GetUtcNow(), this.time.GetUtcNow(), null, []);
        object value = new();
        context.OnOutcome = _ => throw new ToolExecutionJournalException(context.Identity, context.Checkpoints.Single().AttemptId,
            "RecordOutcome", "Capture", new IOException("capture failed"), true, durableTurn: durable);
        ToolExecutionJournalException error = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => this.Executor.InvokeAsync(Call(), Options(new StubFunction("lookup", (_, _) => ValueTask.FromResult<object?>(value))), Position, context));
        Assert.AreEqual("Capture", error.Stage);
        Assert.IsTrue(error.EvidencePersisted);
        Assert.AreSame(durable, error.DurableTurn);
        Assert.AreSame(value, error.Result!.Result);
        Assert.AreEqual(ToolObservation.Returned, error.ObservedOutcome);
    }

    [TestMethod]
    public async Task SerialCallsAndDeliberateRepeats_RequireDurableOutcomeBeforeNextCheckpoint()
    {
        using SpyContext context = new(this.time);
        TaskCompletionSource writing = Gate(), commit = Gate();
        context.OnOutcome = async _ =>
        {
            writing.TrySetResult();
            await commit.Task;
        };
        StubFunction tool = new("lookup", (_, _) =>
        {
            context.Events.Add("entry");
            return ValueTask.FromResult<object?>("value");
        });
        Task<FunctionResultContent[]> Exchange() => Run();

        async Task<FunctionResultContent[]> Run()
        {
            FunctionResultContent a = await this.Executor.InvokeAsync(Call(), Options(tool), Position, context);
            FunctionResultContent b = await this.Executor.InvokeAsync(Call(), Options(tool), Position, context);
            return [a, b];
        }

        Task<FunctionResultContent[]> exchange = Exchange();
        try
        {
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.HasCount(1, context.Checkpoints);
            Assert.IsEmpty(context.Outcomes);
            Assert.IsFalse(exchange.IsCompleted);
        }
        finally
        {
            commit.TrySetResult();
        }

        FunctionResultContent[] results = await exchange.WaitAsync(TimeSpan.FromSeconds(10));
        CollectionAssert.AreEqual(new[] { "checkpoint", "entry", "outcome", "checkpoint", "entry", "outcome" }, context.Events);
        Assert.HasCount(2, context.Checkpoints.Select(c => c.AttemptId).Distinct().ToArray());
        Assert.IsTrue(context.Checkpoints.All(c => c.CallId == "original" && c.Position == Position));
        Assert.IsTrue(results.All(r => r.CallId == "original"));
    }

    [TestMethod]
    public async Task RequestCancelledDuringCleanup_UsesIndependentTokenAndOneBudgetForUnwinding()
    {
        using SpyContext context = new(this.time);
        using CancellationTokenSource request = new();
        TaskCompletionSource writing = Gate(), commit = Gate();
        context.OnOutcome = async token =>
        {
            writing.TrySetResult();
            await commit.Task.WaitAsync(token);
        };
        Task<FunctionResultContent> invocation = this.Executor.InvokeAsync(Call(), Options(new StubFunction("lookup", (_, _) => ValueTask.FromResult<object?>("done"))), Position, context, request.Token);
        try
        {
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(10));
            request.Cancel();
            Assert.IsFalse(context.OutcomeToken.IsCancellationRequested);
            this.time.Advance(TimeSpan.FromSeconds(4));
        }
        finally
        {
            commit.TrySetResult();
        }

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => invocation);
        Assert.AreEqual(ToolObservation.Returned, context.Outcomes.Single().Observation);
        CancellationToken unwinding = context.GetCleanupToken(TimeSpan.FromSeconds(5), this.time);
        Assert.AreEqual(context.OutcomeToken, unwinding);
        this.time.Advance(TimeSpan.FromSeconds(1));
        Assert.IsTrue(unwinding.IsCancellationRequested);
        Assert.AreEqual(1, context.BudgetStarts);
    }

    [TestMethod]
    public async Task CleanupTimeout_IsJournalFailureAndRetainsActualReturn()
    {
        using SpyContext context = new(this.time);
        TaskCompletionSource writing = Gate();
        context.OnOutcome = async token =>
        {
            writing.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        Task<FunctionResultContent> invocation = new ToolExecutor(this.time, new ToolExecutionJournalOptions { CleanupTimeout = TimeSpan.FromMilliseconds(20) })
            .InvokeAsync(Call(), Options(new StubFunction("lookup", (_, _) => ValueTask.FromResult<object?>(null))), Position, context);
        await writing.Task.WaitAsync(TimeSpan.FromSeconds(10));
        this.time.Advance(TimeSpan.FromMilliseconds(20));
        ToolExecutionJournalException error = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => invocation.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual("RecordOutcome", error.Operation);
        Assert.AreEqual("CleanupTimeout", error.Stage);
        Assert.IsInstanceOfType<OperationCanceledException>(error.JournalError);
        Assert.IsNull(error.ExecutionError, "Cleanup expiry is not an execution error.");
        Assert.AreEqual(ToolObservation.Returned, error.ObservedOutcome);
        Assert.IsTrue(error.Observation!.ResultCaptured);
        Assert.IsEmpty(context.Outcomes);
        Assert.AreEqual(1, context.BudgetStarts);
    }

    [TestMethod]
    public async Task FunctionIgnoresCancellation_AwaitsActualCompletionAndCapturesReturned()
    {
        using SpyContext context = new(this.time);
        using CancellationTokenSource request = new();
        TaskCompletionSource entered = Gate(), finish = Gate();
        StubFunction tool = new("lookup", async (_, _) =>
        {
            entered.TrySetResult();
            await finish.Task;
            return "late return";
        });
        Task<FunctionResultContent> invocation = this.Executor.InvokeAsync(Call(), Options(tool), Position, context, request.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            request.Cancel();
            this.time.Advance(TimeSpan.FromHours(1));
            Assert.IsFalse(invocation.IsCompleted);
            Assert.IsEmpty(context.Outcomes);
            Assert.AreEqual(0, context.BudgetStarts, "The cleanup timeout cannot limit the actual function await.");
        }
        finally
        {
            finish.TrySetResult();
        }

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => invocation.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(ToolObservation.Returned, context.Outcomes.Single().Observation);
        Assert.AreEqual("late return", context.Outcomes.Single().Result);
        Assert.IsFalse(context.OutcomeTokenWasCancelled);
    }

    [TestMethod]
    public async Task PreflightFailure_IsCorrelatedNonDispatchBeforeCheckpoint()
    {
        using SpyContext context = new(this.time);
        IOException original = new("cannot enumerate arguments");
        Mock<IDictionary<string, object?>> args = new(MockBehavior.Loose);
        args.SetupGet(a => a.Count).Returns(1);
        args.Setup(a => a.GetEnumerator()).Throws(original);
        int entries = 0;
        StubFunction tool = new("lookup", (_, _) =>
        {
            entries++;
            return ValueTask.FromResult<object?>(null);
        });
        FunctionResultContent result = await this.Executor.InvokeAsync(new FunctionCallContent("original", "lookup", args.Object), Options(tool), Position, context);
        Assert.AreSame(original, result.Exception);
        Assert.AreEqual(original.Message, result.Result);
        Assert.AreEqual("original", result.CallId);
        Assert.AreEqual(NotInvokedReason.LocalPreflightFailed, context.Rejections.Single());
        Assert.AreEqual(0, entries);
        Assert.IsEmpty(context.Checkpoints);
    }

    [TestMethod]
    public async Task CancellationImmediatelyBeforeEntry_UsesExistingCheckpointWithoutEnteringFunction()
    {
        using CancellationTokenSource request = new();
        CancelOnReadTimeProvider clock = new(this.time, request);
        using SpyContext context = new(clock);
        int entries = 0;
        StubFunction tool = new("lookup", (_, _) =>
        {
            entries++;
            return ValueTask.FromResult<object?>(null);
        });
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => new ToolExecutor(clock, new ToolExecutionJournalOptions())
            .InvokeAsync(Call(), Options(tool), Position, context, request.Token));
        Assert.AreEqual(0, entries);
        Assert.AreEqual(context.Checkpoints.Single().AttemptId, context.Outcomes.Single().AttemptId);
        Assert.AreEqual(NotInvokedReason.CancelledBeforeDispatch, context.Outcomes.Single().NotInvokedReason);
        Assert.IsNull(context.Outcomes.Single().InvocationStartedAt);
    }

    [TestMethod]
    public async Task CancellationObservationWriteFails_RetainsOriginalToolCancellationSeparately()
    {
        using SpyContext context = new(this.time);
        OperationCanceledException original = new("function's own cancellation");
        context.OnOutcome = _ => throw new IOException("journal failure");
        ToolExecutionJournalException error = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => this.Executor.InvokeAsync(Call(),
            Options(new StubFunction("lookup", (_, _) => throw original)), Position, context));
        Assert.AreEqual(ToolObservation.Cancelled, error.ObservedOutcome);
        Assert.AreSame(original, error.ExecutionError);
        Assert.IsNull(error.Result);
        Assert.IsInstanceOfType<IOException>(error.JournalError);
    }

    [TestMethod]
    public async Task DisabledContext_PreCancelledRequestNeverEntersFunction()
    {
        using CancellationTokenSource request = new();
        request.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => this.Executor.InvokeAsync(Call(),
            Options(new StubFunction("lookup", (_, _) => throw new AssertFailedException("No entry"))), Position, cancellationToken: request.Token));
    }

    [TestMethod]
    public void ExecutorAndTelemetry_RemainInternalAlongsideApplicationScopes()
    {
        Assert.IsFalse(typeof(ToolExecutor).IsPublic);
        Assert.IsFalse(typeof(ToolExecutionTelemetry).IsPublic);
        Assert.AreSame(ToolExecutionTelemetry.ActivitySource, Telemetry.ActivitySource);
        Assert.AreSame(ToolExecutionTelemetry.Meter, Telemetry.Meter);
        Assert.AreSame(ToolExecutionTelemetry.ToolCalls, Telemetry.ToolCalls);
        CollectionAssert.AreEquivalent(new[] { typeof(JournaledTurnScope), typeof(ModelRequestCapture) },
            typeof(ToolExecutor).Assembly.GetExportedTypes().Where(t => t.Namespace == "Simulacrum.AI.Core.Execution").ToArray());
    }

    [TestMethod]
    public async Task InvalidArgumentsAndScopeUsageErrors_AreNeverModelFacingResults()
    {
        using SpyContext context = new(this.time);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => this.Executor.InvokeAsync(null!, null, Position, context));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => this.Executor.InvokeAsync(Call(), null, null!, context));
        JournalInvalidTransitionException usage = new(context.Identity.TurnId, "scope is interrupted");
        context.OnCheckpoint = _ => throw usage;
        JournalInvalidTransitionException error = await Assert.ThrowsExactlyAsync<JournalInvalidTransitionException>(() => this.Executor.InvokeAsync(Call(), Options(new StubFunction("lookup", (_, _) => throw new AssertFailedException("No entry"))), Position, context));
        Assert.AreSame(usage, error);
        Assert.IsEmpty(context.Outcomes);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(long.MaxValue)]
    public void InvalidCleanupConfiguration_IsRejectedBeforeExecution(long ticks)
        => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ToolExecutor(this.time, new ToolExecutionJournalOptions { CleanupTimeout = TimeSpan.FromTicks(ticks) }));

    [TestMethod]
    public async Task Telemetry_NameBasedSubscriptionCountsOnlyDispatchAndRecordsOutcomes()
    {
        using SpyContext context = new(this.time);
        using Activity test = new Activity(nameof(this.Telemetry_NameBasedSubscriptionCountsOnlyDispatchAndRecordsOutcomes))
            .SetIdFormat(ActivityIdFormat.W3C).Start();
        Dictionary<string, Activity> activities = [];
        List<(long Count, KeyValuePair<string, object?>[] Tags)> measurements = [];
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == Telemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == test.TraceId && activity.OperationName == "Conversation.ToolCall")
                {
                    activities.Add((string)activity.GetTagItem("tool.call.id")!, activity);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        using MeterListener meter = new();
        meter.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == Telemetry.Name && instrument.Name == "tool.calls")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        meter.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            if (Activity.Current?.TraceId == test.TraceId)
            {
                measurements.Add((measurement, tags.ToArray()));
            }
        });
        meter.Start();
        const string name = "registered";
        StubFunction returns = new(name, (_, _) => ValueTask.FromResult<object?>("secret-result"));
        StubFunction throws = new(name, (_, _) => throw new InvalidOperationException("secret-error"));
        await this.Executor.InvokeAsync(Call(name, "missing"), null, Position, context);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            this.Executor.InvokeAsync(Call(name, "pre-cancelled"), Options(returns), Position, context, cancelled.Token));
        using CancellationTokenSource cancelledAtCheckpoint = new();
        context.OnCheckpoint = _ =>
        {
            cancelledAtCheckpoint.Cancel();
            return Task.CompletedTask;
        };
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            this.Executor.InvokeAsync(Call(name, "checkpoint-cancelled"), Options(returns), Position, context, cancelledAtCheckpoint.Token));
        Assert.IsEmpty(measurements);

        context.OnCheckpoint = _ => throw new IOException("secret-checkpoint");
        await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() =>
            this.Executor.InvokeAsync(Call(name, "checkpoint-failed"), Options(returns), Position, context));
        Assert.IsEmpty(measurements);
        context.OnCheckpoint = null;
        await this.Executor.InvokeAsync(new FunctionCallContent("returned", name, new Dictionary<string, object?> { ["secret-argument"] = "hidden" }),
            Options(returns), Position, context);
        Assert.HasCount(1, measurements);
        context.OnOutcome = _ => throw new IOException("secret-journal");
        await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() =>
            this.Executor.InvokeAsync(Call(name, "outcome-failed"), Options(throws), Position, context));
        Assert.HasCount(2, measurements);
        context.OnOutcome = null;
        StubFunction cancels = new(name, (_, _) => throw new OperationCanceledException("secret-cancellation"));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            this.Executor.InvokeAsync(Call(name, "cancelled-in-function"), Options(cancels), Position, context));
        Assert.HasCount(3, measurements);

        using SequenceClient client = new(new ChatResponse(new ChatMessage(ChatRole.Assistant, [Call(name, "standalone")])),
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "finished")));
        Conversation conversation = new(client);
        await conversation.CompleteAsync(new ChatMessage(ChatRole.User, "question"), Options(throws));
        Assert.HasCount(4, measurements);
        foreach ((long count, KeyValuePair<string, object?>[] tags) in measurements)
        {
            Assert.AreEqual(1L, count);
            Assert.AreEqual(new KeyValuePair<string, object?>(Telemetry.TagToolName, name), tags.Single());
        }

        (string Id, string Outcome, ActivityStatusCode Status, string? FailedStage)[] expected =
        [
            ("missing", "missing_tool", ActivityStatusCode.Error, null),
            ("pre-cancelled", "cancelled_before_dispatch", ActivityStatusCode.Unset, null),
            ("checkpoint-cancelled", "cancelled_before_dispatch", ActivityStatusCode.Unset, null),
            ("checkpoint-failed", "not_dispatched", ActivityStatusCode.Error, "CheckpointInvocation"),
            ("returned", "returned", ActivityStatusCode.Ok, null),
            ("outcome-failed", "threw", ActivityStatusCode.Error, "RecordOutcome"),
            ("cancelled-in-function", "cancelled", ActivityStatusCode.Unset, null),
            ("standalone", "threw", ActivityStatusCode.Error, null)
        ];
        Assert.HasCount(expected.Length, activities);
        foreach ((string id, string outcome, ActivityStatusCode status, string? failedStage) in expected)
        {
            Activity activity = activities[id];
            Assert.AreEqual(outcome, activity.GetTagItem("tool.outcome"));
            Assert.AreEqual(id == "missing" ? null : name, activity.GetTagItem(Telemetry.TagToolName));
            Assert.AreEqual(status, activity.Status);
            Assert.AreEqual(failedStage is null ? null : "failed", activity.GetTagItem("journal.outcome"));
            if (failedStage is not null)
            {
                Assert.AreEqual(failedStage, activity.GetTagItem("journal.stage"));
            }

            Assert.IsNull(activity.StatusDescription);
            Assert.IsEmpty(activity.Events.ToArray());
            Assert.IsFalse(activity.TagObjects.Any(tag => $"{tag.Key} {tag.Value}".Contains("secret", StringComparison.Ordinal)));
        }

        Assert.AreEqual(context.Identity.TurnId, activities["returned"].GetTagItem("turn.id"));
        Assert.AreEqual(context.Checkpoints.Single(checkpoint => checkpoint.CallId == "returned").AttemptId,
            activities["returned"].GetTagItem("attempt.id"));
    }

    private static FunctionCallContent Call(string name = "lookup", string id = "original") => new(id, name);
    private static ChatOptions Options(params AIFunction[] tools) => new() { Tools = tools.Cast<AITool>().ToList() };
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class StubFunction(string name, Func<AIFunctionArguments, CancellationToken, ValueTask<object?>> invoke) : AIFunction
    {
        public override string Name => name;
        public override JsonElement JsonSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => invoke(arguments, cancellationToken);
    }

    private sealed class SpyContext(TimeProvider time) : IToolExecutionContext, IDisposable
    {
        private CancellationTokenSource? cleanup;
        public List<string> Events { get; } = [];
        public List<ToolInvocationCheckpoint> Checkpoints { get; } = [];
        public List<ToolInvocationOutcome> Outcomes { get; } = [];
        public List<NotInvokedReason> Rejections { get; } = [];
        public List<FunctionResultContent?> Results { get; } = [];
        public Func<CancellationToken, Task>? OnCheckpoint { get; set; }
        public Func<CancellationToken, Task>? OnOutcome { get; set; }
        public Func<CancellationToken, Task>? OnNotInvoked { get; set; }
        public CancellationToken CheckpointToken { get; private set; }
        public CancellationToken OutcomeToken { get; private set; }
        public bool OutcomeTokenWasCancelled { get; private set; }
        public bool NonDispatchTokenWasCancelled { get; private set; }
        public int BudgetStarts { get; private set; }
        public void Dispose() => this.cleanup?.Dispose();
        public JournaledTurnIdentity Identity { get; } = JournaledTurnIdentity.Create();

        public CancellationToken GetCleanupToken(TimeSpan timeout, TimeProvider timeProvider)
        {
            if (this.cleanup is null)
            {
                this.cleanup = new CancellationTokenSource(timeout, timeProvider);
                this.BudgetStarts++;
            }

            return this.cleanup.Token;
        }

        public async Task<ToolInvocationCheckpoint> CheckpointInvocationAsync(FunctionCallContent call, ToolCallPosition position, CancellationToken cancellationToken)
        {
            this.CheckpointToken = cancellationToken;
            ToolInvocationCheckpoint checkpoint = ToolInvocationCheckpoint.Create(this.Identity, position, call, time.GetUtcNow());
            if (this.OnCheckpoint is not null)
            {
                await this.OnCheckpoint(cancellationToken);
            }

            this.Checkpoints.Add(checkpoint);
            this.Events.Add("checkpoint");
            return checkpoint;
        }

        public async Task RecordNotInvokedAsync(FunctionCallContent call, ToolCallPosition position, NotInvokedReason reason, FunctionResultContent? result, CancellationToken cancellationToken)
        {
            this.NonDispatchTokenWasCancelled = cancellationToken.IsCancellationRequested;
            if (this.OnNotInvoked is not null)
            {
                await this.OnNotInvoked(cancellationToken);
            }

            this.Rejections.Add(reason);
            this.Results.Add(result);
            this.Events.Add("not-invoked");
        }

        public async Task RecordOutcomeAsync(ToolInvocationOutcome outcome, FunctionResultContent? result, CancellationToken cancellationToken)
        {
            this.OutcomeToken = cancellationToken;
            this.OutcomeTokenWasCancelled = cancellationToken.IsCancellationRequested;
            if (this.OnOutcome is not null)
            {
                await this.OnOutcome(cancellationToken);
            }

            this.Outcomes.Add(outcome);
            this.Results.Add(result);
            this.Events.Add("outcome");
        }
    }

    private sealed class SequenceClient(params ChatResponse[] responses) : IChatClient
    {
        private readonly Queue<ChatResponse> responses = new(responses);
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(this.responses.Dequeue());
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class CancelOnReadTimeProvider(TimeProvider inner, CancellationTokenSource request) : TimeProvider
    {
        private int reads;

        public override DateTimeOffset GetUtcNow()
        {
            // First read checkpoints; the second reads the provisional start immediately before entry.
            if (++this.reads == 2)
            {
                request.Cancel();
            }

            return inner.GetUtcNow();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => inner.CreateTimer(callback, state, dueTime, period);
    }
}
