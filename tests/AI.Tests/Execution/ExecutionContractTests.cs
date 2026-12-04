using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Tests.Execution;

[TestClass]
public sealed class ExecutionContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly ToolCallPosition Position = new(0, 0, 0, 0);

    [TestMethod]
    public void Identities_RejectEmptyIdsAndOwners_AndUseOneProcessDefault()
    {
        Assert.Throws<ArgumentException>(() => new JournaledTurnIdentity(Guid.Empty, null, "owner"));
        Assert.Throws<ArgumentException>(() => new JournaledTurnIdentity(Guid.NewGuid(), Guid.Empty, "owner"));
        Assert.Throws<ArgumentException>(() => new JournaledTurnIdentity(Guid.NewGuid(), null, " "));
        JournaledTurnIdentity first = JournaledTurnIdentity.Create();
        JournaledTurnIdentity second = JournaledTurnIdentity.Create();
        Assert.AreNotEqual(first.TurnId, second.TurnId);
        Assert.AreEqual(first.OwnerId, second.OwnerId);
        Assert.AreEqual(first.OwnerId, new ToolExecutionJournalOptions().ResolveOwnerId());
    }

    [TestMethod]
    public void RepeatedSubmissions_ReusedProviderIdsAndResponsePositions_AllocateFreshAttempts()
    {
        FunctionCallContent call = new("provider-id", "echo", new Dictionary<string, object?> { ["value"] = 7 });
        JournaledTurnIdentity identity = JournaledTurnIdentity.Create();
        List<ToolInvocationCheckpoint> repeated = Enumerable.Range(0, 3).Select(_ => ToolInvocationCheckpoint.Create(identity, Position, call, Now)).ToList();
        repeated.Add(ToolInvocationCheckpoint.Create(identity, new ToolCallPosition(1, 0, 0, 0), call, Now));
        repeated.Add(ToolInvocationCheckpoint.Create(JournaledTurnIdentity.Create(), Position, call, Now));
        Assert.AreEqual(repeated.Count, repeated.Select(c => c.AttemptId).Distinct().Count());
        Assert.IsTrue(repeated.All(c => c.CallId == "provider-id" && (int)c.Arguments!["value"]! == 7));
        call.Arguments!["value"] = 99;
        Assert.AreEqual(7, repeated[0].Arguments!["value"]);
    }

    [TestMethod]
    [DataRow(-1, 0, 0, 0)]
    [DataRow(0, -1, 0, 0)]
    [DataRow(0, 0, -1, 0)]
    [DataRow(0, 0, 0, -1)]
    public void Positions_RejectNegativeIndices(int request, int message, int content, int occurrence)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new ToolCallPosition(request, message, content, occurrence));

    [TestMethod]
    public void Begin_RequiresConversationStoreIdentityAndBaseCount_RejectsTurnReuse()
    {
        ContractJournal journal = new();
        JournaledTurnIdentity identity = JournaledTurnIdentity.Create();
        BeginExecutionTurn begin = new(identity, ExecutionPersistenceMode.ConversationStore, null, Snapshot(0), Now);
        Assert.Throws<ArgumentException>(() => journal.Begin(begin));
        Assert.Throws<ArgumentException>(() => journal.Begin(begin with { BaseMessageCount = 0 }));
        BeginExecutionTurn valid = begin with { Identity = JournaledTurnIdentity.Create(Guid.NewGuid()), BaseMessageCount = 0 };
        ExecutionTurnRecord turn = journal.Begin(valid);
        Assert.AreEqual(0L, turn.Version);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Begin(valid));
        Assert.AreSame(turn, journal.Read(turn.Identity.TurnId));

        // An informational conversation ID does not make a raw scope store-backed.
        journal.Begin(valid with { Identity = JournaledTurnIdentity.Create(Guid.NewGuid()), PersistenceMode = ExecutionPersistenceMode.Raw, BaseMessageCount = null });
    }

    [TestMethod]
    public void UnknownCheckpoint_BlocksLaterCallsContinuationAndCompletion_ButAllowsInterruption()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        CheckpointToolInvocation checkpoint = Checkpoint(turn);
        turn = journal.Apply(checkpoint);
        ToolExecutionRecord attempt = journal.Attempts(turn.Identity.TurnId).Single();
        ToolExecutionReview review = ToolExecutionReview.FromRecord(attempt);
        Assert.AreEqual(ToolObservation.OutcomeUnknown, review.Observation);
        Assert.AreEqual("A tool may already have run; check its outcome before requesting another execution.", review.Advisory);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Save(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(NotInvoked(turn)));
        Assert.AreSame(turn, journal.Read(turn.Identity.TurnId));
        ExecutionTurnRecord interrupted = journal.Apply(Interrupt(turn));
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, interrupted.Status);
        Assert.IsNull(journal.Attempts(turn.Identity.TurnId).Single().Outcome);
        Assert.AreEqual(ToolObservation.OutcomeUnknown, ToolExecutionReview.FromRecord(attempt).Observation);
    }

    [TestMethod]
    [DataRow(ExecutionTurnStatus.Interrupted)]
    [DataRow(ExecutionTurnStatus.Completed)]
    public void TerminalTurns_CannotResumeOrRewriteExecution(ExecutionTurnStatus status)
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        turn = journal.Apply(status == ExecutionTurnStatus.Interrupted ? Interrupt(turn) : Complete(turn));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Save(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Interrupt(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(NotInvoked(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Outcome(turn, Guid.NewGuid())));
        Assert.AreSame(turn, journal.Read(turn.Identity.TurnId));
        ExecutionTurnRecord reviewed = journal.Acknowledge(new AcknowledgeExecutionReview(turn.Identity.TurnId, turn.Version, 0, "reviewer"), Now);
        Assert.AreEqual(status, reviewed.Status);
    }

    [TestMethod]
    public void StaleOwnerVersionAndSnapshotSequence_FailWithoutChangingEvidence()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        Assert.Throws<JournalConcurrencyConflictException>(() => journal.Apply(Save(turn) with { OwnerId = "other" }));
        Assert.Throws<JournalConcurrencyConflictException>(() => journal.Apply(Save(turn) with { ExpectedVersion = 1 }));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Save(turn) with { Snapshot = Snapshot(3) }));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Save(turn) with { UpdatedAt = Now.AddSeconds(-1) }));
        Assert.AreSame(turn, journal.Read(turn.Identity.TurnId));
        Assert.HasCount(1, turn.Snapshots);
        Assert.HasCount(0, journal.Attempts(turn.Identity.TurnId));
    }

    [TestMethod]
    public void Outcome_IsTerminalAndReturnedNullIsCaptured()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        CheckpointToolInvocation checkpoint = Checkpoint(turn);
        turn = journal.Apply(checkpoint);
        RecordToolOutcome outcome = Outcome(turn, checkpoint.Checkpoint.AttemptId);
        turn = journal.Apply(outcome);
        ToolExecutionRecord attempt = journal.Attempts(turn.Identity.TurnId).Single();
        Assert.AreEqual(ToolObservation.Returned, ToolExecutionReview.FromRecord(attempt).Observation);
        Assert.IsTrue(attempt.Outcome!.ResultCaptured);
        Assert.IsNull(attempt.Outcome.Result);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(outcome with
        {
            ExpectedVersion = turn.Version, Snapshot = Snapshot(turn.Snapshots.Count)
        }));
        Assert.AreSame(turn, journal.Read(turn.Identity.TurnId));
        turn = journal.Apply(Checkpoint(turn));
        Assert.AreEqual(1L, journal.Attempts(turn.Identity.TurnId)[1].AttemptSequence);
    }

    [TestMethod]
    public void AttemptIds_CannotBeReusedAcrossTurns_ProviderIdsCan()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        CheckpointToolInvocation checkpoint = Checkpoint(turn);
        turn = journal.Apply(checkpoint);
        turn = journal.Apply(Outcome(turn, checkpoint.Checkpoint.AttemptId));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn) with
        {
            Checkpoint = checkpoint.Checkpoint
        }));
        ExecutionTurnRecord other = journal.Begin(new BeginExecutionTurn(JournaledTurnIdentity.Create(), ExecutionPersistenceMode.Raw, null, Snapshot(0), Now));
        CheckpointToolInvocation newSubmission = Checkpoint(other);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(newSubmission with
        {
            Checkpoint = newSubmission.Checkpoint with { AttemptId = checkpoint.Checkpoint.AttemptId }
        }));
        Assert.AreSame(other, journal.Read(other.Identity.TurnId));
        journal.Apply(newSubmission);
    }

    [TestMethod]
    [DataRow(NotInvokedReason.MissingTool)]
    [DataRow(NotInvokedReason.CancelledBeforeDispatch)]
    [DataRow(NotInvokedReason.LocalPreflightFailed)]
    public void KnownPreflightRejection_HasTerminalNonDispatchWithoutCheckpoint(NotInvokedReason reason)
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        turn = journal.Apply(NotInvoked(turn) with { Reason = reason });
        ToolExecutionRecord attempt = journal.Attempts(turn.Identity.TurnId).Single();
        Assert.AreEqual(ToolDispatchState.NotInvoked, attempt.DispatchState);
        Assert.IsNull(attempt.CheckpointedAt);
        Assert.IsNull(attempt.Outcome!.InvocationStartedAt);
        Assert.AreEqual(reason, attempt.Outcome.NotInvokedReason);
        Assert.AreEqual(ToolObservation.NotInvoked, ToolExecutionReview.FromRecord(attempt).Observation);
    }

    [TestMethod]
    public void CancellationAfterCheckpoint_IsSameAttemptWithRetainedCheckpoint_RequiresConfirmedNonEntry()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        CheckpointToolInvocation checkpoint = Checkpoint(turn);
        turn = journal.Apply(checkpoint);
        ToolInvocationOutcome notEntered = new(checkpoint.Checkpoint.AttemptId, ToolObservation.NotInvoked,
            NotInvokedReason.CancelledBeforeDispatch, null, Now);
        RecordToolOutcome request = Outcome(turn, notEntered.AttemptId) with { Outcome = notEntered };
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(request with { Outcome = notEntered with { InvocationStartedAt = Now } }));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(request with { Outcome = notEntered with { NotInvokedReason = NotInvokedReason.MissingTool } }));
        journal.Apply(request);
        ToolExecutionRecord attempt = journal.Attempts(turn.Identity.TurnId).Single();
        Assert.AreEqual(checkpoint.Checkpoint.AttemptId, attempt.AttemptId);
        Assert.AreEqual(Now, attempt.CheckpointedAt);
        Assert.AreEqual(ToolDispatchState.NotInvoked, attempt.DispatchState);
        turn = journal.Read(turn.Identity.TurnId);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn)));
        journal.Apply(Interrupt(turn));
    }

    [TestMethod]
    [DataRow(ToolObservation.Threw)]
    [DataRow(ToolObservation.Cancelled)]
    public void PostEntryErrors_RequireStartAndDiagnostic_AndRemainObservations(ToolObservation observation)
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        CheckpointToolInvocation checkpoint = Checkpoint(turn);
        turn = journal.Apply(checkpoint);
        RecordToolOutcome request = Outcome(turn, checkpoint.Checkpoint.AttemptId);
        ToolInvocationOutcome error = request.Outcome with { Observation = observation, ResultCaptured = false };
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(request with { Outcome = error }));
        error = error with { Error = new ToolErrorDiagnostic("Error", "observed failure") };
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(request with { Outcome = error with { InvocationStartedAt = null } }));
        journal.Apply(request with { Outcome = error });
        Assert.AreEqual(observation, ToolExecutionReview.FromRecord(journal.Attempts(turn.Identity.TurnId).Single()).Observation);
    }

    [TestMethod]
    public void ObservedCancellation_CannotContinueOrComplete_ButThrownToolErrorsCan()
    {
        foreach (ToolObservation observation in new[] { ToolObservation.Cancelled, ToolObservation.Threw })
        {
            (ContractJournal journal, ExecutionTurnRecord turn) = Start();
            CheckpointToolInvocation checkpoint = Checkpoint(turn);
            turn = journal.Apply(checkpoint);
            RecordToolOutcome outcome = Outcome(turn, checkpoint.Checkpoint.AttemptId);
            turn = journal.Apply(outcome with
            {
                Outcome = outcome.Outcome with
                {
                    Observation = observation, ResultCaptured = false, Error = new ToolErrorDiagnostic("Error", "observed failure")
                }
            });
            if (observation == ToolObservation.Cancelled)
            {
                Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn)));
                Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Save(turn)));
                Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn)));
                journal.Apply(Interrupt(turn));
            }
            else
            {
                Assert.AreEqual(ExecutionTurnStatus.Completed, journal.Apply(Complete(turn)).Status);
            }
        }
    }

    [TestMethod]
    public void FirstInterruptionAndCleanupDiagnostics_RemainSeparateAndTerminal()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        TurnInterruption cause = new(TurnInterruptionReason.ModelFailure, Now, new ToolErrorDiagnostic("ModelError", "model failed"));
        ToolErrorDiagnostic cleanup = new("StorageError", "cleanup failed");
        turn = journal.Apply(Interrupt(turn) with { Interruption = cause, CleanupErrors = [cleanup] });
        Assert.AreSame(cause, turn.Interruption);
        Assert.AreSame(cleanup, turn.CleanupErrors!.Single());
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Interrupt(turn) with
        {
            Interruption = new TurnInterruption(TurnInterruptionReason.JournalFailure, Now)
        }));
        Assert.AreSame(cause, journal.Read(turn.Identity.TurnId).Interruption);
    }

    [TestMethod]
    public void CaptureErrorMarker_PreservesObservationAndBlocksEveryLaterOperationExceptInterruption()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        CheckpointToolInvocation checkpoint = Checkpoint(turn);
        turn = journal.Apply(checkpoint);
        RecordToolOutcome outcome = Outcome(turn, checkpoint.Checkpoint.AttemptId);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(outcome with { Outcome = outcome.Outcome with { ResultCaptured = false } }));
        turn = journal.Apply(outcome with
        {
            Outcome = outcome.Outcome with
            {
                ResultCaptured = false, CaptureError = new EvidenceCaptureError("result", "SerializationError", "unsupported result")
            }
        });
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Save(turn)));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn)));
        turn = journal.Apply(Interrupt(turn) with { Interruption = new TurnInterruption(TurnInterruptionReason.JournalFailure, Now) });
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, turn.Status);
        Assert.AreEqual(ToolObservation.Returned, journal.Attempts(turn.Identity.TurnId).Single().Outcome!.Observation);
    }

    [TestMethod]
    public void Completion_RequiresEveryDuplicateOccurrenceAndSuccessfulFinalGeneration()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        ChatMessage calls = new(ChatRole.Assistant, [new FunctionCallContent("same", "echo"), new FunctionCallContent("same", "echo")]);
        ChatMessage oneResult = new(ChatRole.Tool, [new FunctionResultContent("same", 1)]);
        TurnTranscriptSnapshot incomplete = Snapshot(1, [new ChatMessage(ChatRole.User, "hi"), calls, oneResult, new ChatMessage(ChatRole.Assistant, "done")]);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn) with { Snapshot = incomplete }));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn) with { ExchangeComplete = false }));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn) with { Snapshot = Snapshot(1, [new ChatMessage(ChatRole.User, "hi")]) }));
        TurnTranscriptSnapshot complete = incomplete with { Messages = [.. incomplete.Messages.Take(3), oneResult, incomplete.Messages[^1]] };
        TurnTranscriptSnapshot extraResult = complete with { Messages = [.. complete.Messages.Take(4), oneResult, complete.Messages[^1]] };
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn) with { Snapshot = extraResult }));
        turn = journal.Apply(Complete(turn) with { Snapshot = complete });
        Assert.AreEqual(ExecutionTurnStatus.Completed, turn.Status);
    }

    [TestMethod]
    public void OpenOrFailedStreams_CannotDispatchOrComplete_ButCanRetainPartialInterruption()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        TurnTranscriptSnapshot partial = Snapshot(1) with { PartialUpdates = [new ChatResponseUpdate(ChatRole.Assistant, "partial")], ActiveModelRequestIndex = 0 };
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn) with { Snapshot = partial }));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn) with { Snapshot = partial }));
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Checkpoint(turn) with { Snapshot = partial with { ActiveModelRequestIndex = null } }));
        ExecutionTurnRecord interrupted = journal.Apply(Interrupt(turn) with { Snapshot = partial, Interruption = new TurnInterruption(TurnInterruptionReason.StreamDisposed, Now) });
        Assert.HasCount(1, interrupted.Snapshots[^1].PartialUpdates);
        Assert.IsFalse(interrupted.Snapshots[^1].StreamCompleted);
        Assert.HasCount(0, journal.Attempts(turn.Identity.TurnId));
    }

    [TestMethod]
    public void StoreBackedCompletion_RequiresAtomicCapability_RegardlessOfConversationIdAlone()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start(ExecutionPersistenceMode.ConversationStore);
        Assert.Throws<JournalInvalidTransitionException>(() => journal.Apply(Complete(turn)));
        ExecutionJournalInvariants.ValidateAtomicCompletion(turn, turn.Identity, turn.Version, Snapshot(1), Now, true, []);
        Assert.Throws<JournalConcurrencyConflictException>(() => ExecutionJournalInvariants.ValidateAtomicCompletion(turn, turn.Identity, 1, Snapshot(1), Now, true, []));
        Assert.Throws<JournalConcurrencyConflictException>(() => ExecutionJournalInvariants.ValidateAtomicCompletion(turn,
            new JournaledTurnIdentity(turn.Identity.TurnId, turn.Identity.ConversationId, "other-owner"), 0, Snapshot(1), Now, true, []));
        Assert.Throws<JournalInvalidTransitionException>(() => ExecutionJournalInvariants.ValidateAtomicCompletion(turn,
            new JournaledTurnIdentity(turn.Identity.TurnId, Guid.NewGuid(), turn.Identity.OwnerId), 0, Snapshot(1), Now, true, []));
        (_, ExecutionTurnRecord raw) = Start();
        Assert.Throws<JournalInvalidTransitionException>(() => ExecutionJournalInvariants.ValidateAtomicCompletion(raw, raw.Identity, 0, Snapshot(1), Now, true, []));
        Assert.AreSame(turn, journal.Read(turn.Identity.TurnId));
    }

    [TestMethod]
    public void ReviewRevisions_DoNotInvalidateLiveExecution_ButBecomeStaleWhenEvidenceAdvances()
    {
        (ContractJournal journal, ExecutionTurnRecord turn) = Start();
        ExecutionTurnRecord reviewed = journal.Acknowledge(new AcknowledgeExecutionReview(turn.Identity.TurnId, 0, 0, "reviewer", "checked"), Now);
        Assert.AreEqual(0L, reviewed.Version);
        Assert.AreEqual(1L, reviewed.ReviewVersion);
        Assert.IsTrue(reviewed.IsReviewCurrent);
        Assert.Throws<JournalConcurrencyConflictException>(() => journal.Acknowledge(new AcknowledgeExecutionReview(turn.Identity.TurnId, 0, 0, "another"), Now));
        ExecutionTurnRecord advanced = journal.Apply(Save(turn));
        Assert.AreEqual(1L, advanced.Version);
        Assert.AreEqual(1L, advanced.ReviewVersion);
        Assert.IsFalse(advanced.IsReviewCurrent);
        Assert.Throws<JournalConcurrencyConflictException>(() => journal.Acknowledge(new AcknowledgeExecutionReview(turn.Identity.TurnId, 0, 1, "reviewer"), Now));
        Assert.Throws<JournalConcurrencyConflictException>(() => ExecutionJournalInvariants.ValidatePurge(advanced, turn.Identity.TurnId, 0, 1, true));
        Assert.Throws<JournalInvalidTransitionException>(() => ExecutionJournalInvariants.ValidatePurge(advanced, turn.Identity.TurnId, 1, 1, false));
        ExecutionJournalInvariants.ValidatePurge(advanced, turn.Identity.TurnId, 1, 1, true);
    }

    [TestMethod]
    public void JournalFailures_PreservePrimaryAndExecutionErrors_WithoutDefaultPayloadText()
    {
        (_, ExecutionTurnRecord turn) = Start();
        InvalidOperationException storage = new("secret journal payload");
        OperationCanceledException cancellation = new("secret execution payload");
        ToolExecutionJournalException failure = new(turn.Identity, Guid.NewGuid(), "outcome", "capture", storage,
            true, cancellation, result: new FunctionResultContent("call", "secret result"), durableTurn: turn);
        Assert.AreSame(storage, failure.JournalError);
        Assert.AreSame(storage, failure.InnerException);
        Assert.AreSame(cancellation, failure.ExecutionError);
        Assert.AreSame(turn, failure.DurableTurn);
        Assert.IsTrue(failure.InvocationMayHaveStarted);
        Assert.IsFalse(failure.ToString().Contains("secret", StringComparison.Ordinal));
    }

    [TestMethod]
    public void OptionsAndQueries_HaveBoundedValidatedDefaults()
    {
        ToolExecutionJournalOptions options = new();
        Assert.IsFalse(options.Enabled);
        Assert.AreEqual(TimeSpan.FromSeconds(5), options.CleanupTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => (options with { CleanupTimeout = TimeSpan.Zero }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (options with { CleanupTimeout = Timeout.InfiniteTimeSpan }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (options with { CleanupTimeout = TimeSpan.MaxValue }).Validate());
        Assert.Throws<ArgumentException>(() => (options with { OwnerId = " " }).Validate());
        ExecutionReviewQuery query = new();
        query.Validate();
        Assert.AreEqual(50, query.PageSize);
        Assert.IsFalse(query.IncludeReviewed);
        Assert.IsNull(query.Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => (query with { PageSize = 0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (query with { PageSize = 501 }).Validate());
        Assert.Throws<ArgumentException>(() => (query with { OwnerId = " " }).Validate());
    }

    private static (ContractJournal Journal, ExecutionTurnRecord Turn) Start(ExecutionPersistenceMode mode = ExecutionPersistenceMode.Raw)
    {
        ContractJournal journal = new();
        return (journal, journal.Begin(new BeginExecutionTurn(JournaledTurnIdentity.Create(Guid.NewGuid(), "owner"), mode,
            mode == ExecutionPersistenceMode.ConversationStore ? 0 : null, Snapshot(0), Now)));
    }

    private static TurnTranscriptSnapshot Snapshot(long sequence, IReadOnlyList<ChatMessage>? messages = null)
        => new(1, sequence, Now, messages ?? [new ChatMessage(ChatRole.User, "hi"), new ChatMessage(ChatRole.Assistant, "done")], [], []);

    private static SaveTurnSnapshot Save(ExecutionTurnRecord turn)
        => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version, Snapshot(turn.Snapshots.Count), Now);

    private static CompleteExecutionTurn Complete(ExecutionTurnRecord turn)
        => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version, Snapshot(turn.Snapshots.Count), Now, true);

    private static InterruptExecutionTurn Interrupt(ExecutionTurnRecord turn)
        => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version, Snapshot(turn.Snapshots.Count), Now, new TurnInterruption(TurnInterruptionReason.ExplicitAbort, Now));

    private static CheckpointToolInvocation Checkpoint(ExecutionTurnRecord turn)
        => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version, Snapshot(turn.Snapshots.Count), Now,
            ToolInvocationCheckpoint.Create(turn.Identity, Position, new FunctionCallContent("same", "echo"), Now));

    private static RecordNotInvokedTool NotInvoked(ExecutionTurnRecord turn)
        => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version, Snapshot(turn.Snapshots.Count), Now,
            Guid.NewGuid(), Position, "same", "echo", null, NotInvokedReason.MissingTool);

    private static RecordToolOutcome Outcome(ExecutionTurnRecord turn, Guid attemptId)
        => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version, Snapshot(turn.Snapshots.Count), Now,
            new ToolInvocationOutcome(attemptId, ToolObservation.Returned, null, Now, Now, ResultCaptured: true));
}