using Microsoft.Extensions.AI;
using Moq;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Tests.Execution;

[TestClass]
public sealed class JournalApplicationApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void PublicSurface_IsLimitedToApplicationTypes()
    {
        string[] expected =
        [
            nameof(ToolExecutionJournal), nameof(ToolExecutionJournalOptions), nameof(ExecutionPersistenceMode),
            nameof(ExecutionTurnStatus), nameof(ToolObservation), nameof(NotInvokedReason), nameof(TurnInterruptionReason),
            nameof(ToolErrorDiagnostic), nameof(EvidenceCaptureError), nameof(ToolCallReference), nameof(ExecutionSnapshot),
            nameof(ToolExecutionReview), nameof(ExecutionReviewRecord), nameof(ExecutionReviewQuery), nameof(ExecutionReviewPage),
            nameof(JournalPurgeResult), nameof(JournalConcurrencyConflictException), nameof(ToolExecutionJournalException),
            nameof(JournaledTurnScope), nameof(ModelRequestCapture)
        ];
        string[] actual = new[] { typeof(ToolExecutionJournal).Assembly, typeof(JournaledTurnScope).Assembly }
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t.Namespace == "Simulacrum.AI.Execution" || t.Namespace == "Simulacrum.AI.Core.Execution").Select(t => t.Name).Order().ToArray();
        CollectionAssert.AreEqual(expected.Order().ToArray(), actual);
        Assert.HasCount(20, actual);

        string[] expectedChat =
        [
            nameof(ConcurrencyConflictException), nameof(Conversation), nameof(ConversationData), nameof(ConversationMetadata),
            nameof(ConversationPath), nameof(ConversationRenamedEventArgs), nameof(ConversationService), nameof(ConversationStoreExtensions),
            nameof(UsageRecord), nameof(IConversationService), nameof(IConversationStore), nameof(IConversation), nameof(MutationResult),
            nameof(IConversationTurn), nameof(ConversationTurnRequest), nameof(ConversationTurnCommitResult), nameof(PostCommitDiagnostic),
            nameof(JournaledTurnIncompleteException), nameof(JournaledConversationCommitException), nameof(JournaledConversationPostCommitException)
        ];

        // C# extension blocks also emit metadata-only support types with generated names.
        string[] actualChat = typeof(IConversationTurn).Assembly.GetExportedTypes()
            .Where(t => t.Namespace == "Simulacrum.AI.Chat" && !t.Name.StartsWith('<')).Select(t => t.Name).Order().ToArray();
        CollectionAssert.AreEqual(expectedChat.Order().ToArray(), actualChat, string.Join(", ", actualChat));

        Type[] implementationTypes =
        [
            typeof(IToolExecutionJournalStore), typeof(IToolExecutor), typeof(IToolExecutionContext),
            typeof(JournaledTurnIdentity), typeof(ToolCallPosition), typeof(ExecutionWrite),
            typeof(ToolInvocationCheckpoint), typeof(ToolInvocationOutcome), typeof(ToolExecutionRecord),
            typeof(ExecutionTurnRecord), typeof(ExecutionJournalInvariants), typeof(IJournaledConversationCommitStore),
            typeof(JournaledConversationCapabilities), typeof(IJournalOrphanMaintenanceStore)
        ];
        Assert.IsTrue(implementationTypes.All(t => !t.IsPublic));
        Assert.HasCount(0, typeof(ToolExecutionJournal).GetConstructors());
        Assert.HasCount(0, typeof(ExecutionReviewRecord).GetConstructors());
        Assert.HasCount(0, typeof(ToolCallReference).GetConstructors());
        Assert.HasCount(0, typeof(JournaledTurnScope).GetConstructors());
        Assert.HasCount(0, typeof(ModelRequestCapture).GetConstructors());
        Assert.HasCount(0, typeof(ConversationTurnCommitResult).GetConstructors());
    }

    [TestMethod]
    public async Task Facade_UsesIssuedReviewRevisions_AndRejectsOtherBackends()
    {
        ExecutionTurnRecord turn = Turn();
        Mock<IToolExecutionJournalStore> store = new(MockBehavior.Strict);
        using CancellationTokenSource cancellation = new();
        CancellationToken token = cancellation.Token;
        store.Setup(s => s.GetReviewAsync(turn.Identity.TurnId, token)).ReturnsAsync(new ExecutionReviewRecord(turn, []));
        store.Setup(s => s.QueryReviewsAsync(It.IsAny<ExecutionReviewQuery>(), token))
            .ReturnsAsync(new ExecutionReviewPage([new ExecutionReviewRecord(turn, [])], "cursor"));
        store.Setup(s => s.AcknowledgeReviewAsync(turn.Identity.TurnId, 3, 2, "reviewer", "note", token)).Returns(Task.CompletedTask);
        store.Setup(s => s.PurgeAsync(turn.Identity.TurnId, 3, 2, true, token)).Returns(Task.CompletedTask);
        ToolExecutionJournal journal = new(store.Object);
        ExecutionReviewRecord review = (await journal.GetReviewAsync(turn.Identity.TurnId, token))!;
        Assert.AreEqual(3L, review.ExecutionVersion);
        Assert.AreEqual(2L, review.ReviewVersion);
        Assert.IsTrue(review.IsAcknowledgementCurrent);
        await journal.AcknowledgeReviewAsync(review, "reviewer", "note", token);
        await journal.PurgeAsync(review, true, token);
        ExecutionReviewPage page = await journal.QueryReviewsAsync(new ExecutionReviewQuery(), token);
        Assert.AreEqual("cursor", page.NextCursor);
        await journal.AcknowledgeReviewAsync(page.Records.Single(), "reviewer", "note", token);

        Mock<IToolExecutionJournalStore> unrelated = new(MockBehavior.Strict);
        ToolExecutionJournal otherJournal = new(unrelated.Object);
        await Assert.ThrowsAsync<ArgumentException>(() => otherJournal.AcknowledgeReviewAsync(review, "reviewer"));
        Assert.Throws<ArgumentException>(() => otherJournal.PurgeAsync(review));
        unrelated.VerifyNoOtherCalls();
        store.VerifyAll();
    }

    [TestMethod]
    public async Task Facade_ValidatesQueriesAndPreservesBackendConflicts()
    {
        Mock<IToolExecutionJournalStore> store = new(MockBehavior.Strict);
        ToolExecutionJournal journal = new(store.Object);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => journal.QueryReviewsAsync(new ExecutionReviewQuery(PageSize: 0)));
        await Assert.ThrowsAsync<ArgumentException>(() => journal.GetReviewAsync(Guid.Empty));
        store.VerifyNoOtherCalls();

        ExecutionTurnRecord turn = Turn();
        store.Setup(s => s.GetReviewAsync(turn.Identity.TurnId, default)).ReturnsAsync(new ExecutionReviewRecord(turn, []));
        JournalConcurrencyConflictException conflict = new(turn.Identity.TurnId, "stale review");
        store.Setup(s => s.AcknowledgeReviewAsync(turn.Identity.TurnId, 3, 2, "reviewer", null, default)).ThrowsAsync(conflict);
        ExecutionReviewRecord review = (await journal.GetReviewAsync(turn.Identity.TurnId))!;
        JournalConcurrencyConflictException observed = await Assert.ThrowsAsync<JournalConcurrencyConflictException>(() => journal.AcknowledgeReviewAsync(review, "reviewer"));
        Assert.AreSame(conflict, observed);
    }

    [TestMethod]
    public async Task OrphanCleanup_UsesSameBackendAndExplicitFlags()
    {
        Mock<IToolExecutionJournalStore> store = new(MockBehavior.Strict);
        Mock<IJournalOrphanMaintenanceStore> maintenance = store.As<IJournalOrphanMaintenanceStore>();
        using CancellationTokenSource cancellation = new();
        JournalPurgeResult counts = new(2, 5, 1);
        maintenance.Setup(m => m.PurgeOrphanedAsync(new OrphanedJournalPurgeRequest(false, null), cancellation.Token)).ReturnsAsync(counts);
        maintenance.Setup(m => m.PurgeOrphanedAsync(new OrphanedJournalPurgeRequest(true, Now), cancellation.Token)).ReturnsAsync(new JournalPurgeResult(3, 8, 0));
        ToolExecutionJournal journal = new(store.Object);
        Assert.AreEqual(counts, await journal.PurgeOrphanedAsync(cancellationToken: cancellation.Token));
        Assert.AreEqual(3L, (await journal.PurgeOrphanedAsync(true, Now, cancellation.Token)).PurgedTurns);
        maintenance.VerifyAll();
    }

    [TestMethod]
    public void FlattenedReview_PreservesUnknownNullCaptureLossAndCheckpointEvidence()
    {
        ExecutionTurnRecord turn = Turn();
        ToolExecutionRecord attempt = new(Guid.NewGuid(), turn.Identity, new ToolCallPosition(1, 2, 3, 4), "provider", "echo", null,
            ToolDispatchState.Checkpointed, Now, Now, 0);
        ToolExecutionReview unknown = ToolExecutionReview.FromRecord(attempt);
        Assert.AreEqual(ToolObservation.OutcomeUnknown, unknown.Observation);
        Assert.AreEqual(ToolExecutionReview.UnknownOutcomeAdvisory, unknown.Advisory);
        Assert.AreEqual(4, unknown.CallOccurrenceIndex);
        Assert.IsFalse(unknown.ResultCaptured);
        ToolExecutionRecord returned = attempt with { Outcome = new ToolInvocationOutcome(attempt.AttemptId, ToolObservation.Returned, null, Now, Now, ResultCaptured: true) };
        ToolExecutionReview review = ToolExecutionReview.FromRecord(returned);
        Assert.AreEqual(ToolObservation.Returned, review.Observation);
        Assert.IsTrue(review.ResultCaptured);
        Assert.IsNull(review.Result);
        ToolExecutionRecord lost = returned with { Outcome = returned.Outcome! with { ResultCaptured = false, CaptureError = new EvidenceCaptureError("result", "Error", "lost") } };
        Assert.IsNotNull(ToolExecutionReview.FromRecord(lost).CaptureError);
        ToolExecutionRecord notEntered = attempt with
        {
            DispatchState = ToolDispatchState.NotInvoked,
            Outcome = new ToolInvocationOutcome(attempt.AttemptId, ToolObservation.NotInvoked, NotInvokedReason.CancelledBeforeDispatch, null, Now)
        };
        ToolExecutionReview rejection = ToolExecutionReview.FromRecord(notEntered);
        Assert.AreEqual(Now, rejection.CheckpointedAt);
        Assert.IsNull(rejection.InvocationStartedAt);
        Assert.AreEqual(NotInvokedReason.CancelledBeforeDispatch, rejection.NotInvokedReason);
    }

    [TestMethod]
    public void UnknownCannotBeWrittenAsTerminalOutcome()
    {
        ExecutionTurnRecord turn = Turn();
        ToolExecutionRecord attempt = new(Guid.NewGuid(), turn.Identity, new ToolCallPosition(0, 0, 0, 0), "call", "echo", null,
            ToolDispatchState.Checkpointed, Now, Now, 0);
        ExecutionWrite write = new(turn.Identity.TurnId, turn.Identity.OwnerId, 3, new TurnTranscriptSnapshot(1, 1, Now, [], [], []), Now);
        Assert.Throws<ArgumentOutOfRangeException>(() => ExecutionJournalInvariants.ValidateOutcomeWrite(turn, write,
            new ToolInvocationOutcome(attempt.AttemptId, ToolObservation.OutcomeUnknown, null, Now, Now), [attempt]));
    }

    [TestMethod]
    [DataRow(ToolObservation.Returned)]
    [DataRow(ToolObservation.Threw)]
    [DataRow(ToolObservation.Cancelled)]
    public void RecordedObservations_ExplainIncompleteTurnAndNeverGuaranteeEffects(ToolObservation observation)
    {
        ExecutionTurnRecord turn = Turn();
        ToolExecutionRecord attempt = new(Guid.NewGuid(), turn.Identity, new ToolCallPosition(0, 0, 0, 0), "call", "echo", null,
            ToolDispatchState.Checkpointed, Now, Now, 0);
        ToolInvocationOutcome outcome = new(attempt.AttemptId, observation, null, Now, Now,
            Result: observation == ToolObservation.Returned ? "observed value" : null,
            ResultCaptured: observation == ToolObservation.Returned,
            Error: observation == ToolObservation.Returned ? null : new ToolErrorDiagnostic("ToolFailure", "after effect"));
        ToolExecutionReview incomplete = ToolExecutionReview.FromRecord(attempt with { Outcome = outcome }, ExecutionTurnStatus.Interrupted);
        Assert.AreEqual(observation, incomplete.Observation);
        StringAssert.Contains(incomplete.Advisory!, "tool observation was recorded");
        StringAssert.Contains(incomplete.Advisory!, "interrupted");
        if (observation != ToolObservation.Returned)
        {
            StringAssert.Contains(incomplete.Advisory!, "External effects may still have occurred.");
            Assert.AreEqual("after effect", incomplete.Error!.Message);
        }

        ToolExecutionReview complete = ToolExecutionReview.FromRecord(attempt with { Outcome = outcome }, ExecutionTurnStatus.Completed);
        if (observation == ToolObservation.Returned)
        {
            Assert.IsNull(complete.Advisory);
        }
        else
        {
            Assert.AreEqual("External effects may still have occurred.", complete.Advisory);
        }
    }

    [TestMethod]
    [DataRow(NotInvokedReason.MissingTool, "not available")]
    [DataRow(NotInvokedReason.CancelledBeforeDispatch, "before dispatch")]
    [DataRow(NotInvokedReason.LocalPreflightFailed, "local preflight failed")]
    public void NonDispatchReview_ExplainsTheConfirmedReason(NotInvokedReason reason, string advisory)
    {
        ExecutionTurnRecord turn = Turn();
        Guid id = Guid.NewGuid();
        ToolExecutionRecord attempt = new(id, turn.Identity, new ToolCallPosition(0, 0, 0, 0), "call", "echo", null,
            ToolDispatchState.NotInvoked, null, Now, 0,
            new ToolInvocationOutcome(id, ToolObservation.NotInvoked, reason, null, Now, Error: new ToolErrorDiagnostic("Preflight", "detail")));
        ToolExecutionReview review = ToolExecutionReview.FromRecord(attempt);
        Assert.AreEqual(ToolObservation.NotInvoked, review.Observation);
        Assert.IsNull(review.InvocationStartedAt);
        Assert.AreEqual("detail", review.Error!.Message);
        StringAssert.Contains(review.Advisory!, advisory);
    }

    private static ExecutionTurnRecord Turn()
        => new(JournaledTurnIdentity.Create(Guid.NewGuid()), ExecutionPersistenceMode.Raw, ExecutionTurnStatus.Active,
            3, null, Now, Now, null, [new TurnTranscriptSnapshot(1, 0, Now, [new ChatMessage(ChatRole.User, "hi")], [], [])],
            Acknowledgement: new ExecutionReviewAcknowledgement("reviewer", Now, 3, null, 2));
}