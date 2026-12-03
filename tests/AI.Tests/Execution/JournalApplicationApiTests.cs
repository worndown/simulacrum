using Microsoft.Extensions.AI;
using Moq;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Tests.Execution
{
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
                nameof(JournaledTurnScope), nameof(ModelRequestCapture),
            ];
            string[] actual = new[] { typeof(ToolExecutionJournal).Assembly, typeof(JournaledTurnScope).Assembly }
                .SelectMany(a => a.GetExportedTypes())
                .Where(t => t.Namespace == "Simulacrum.AI.Execution").Select(t => t.Name).Order().ToArray();
            CollectionAssert.AreEqual(expected.Order().ToArray(), actual);
            Assert.HasCount(20, actual);

            string[] expectedChat =
            [
                nameof(ConcurrencyConflictException), nameof(Conversation), nameof(ConversationData), nameof(ConversationMetadata),
                nameof(ConversationPath), nameof(ConversationRenamedEventArgs), nameof(ConversationService), nameof(ConversationStoreExtensions),
                nameof(UsageRecord), nameof(IConversationService), nameof(IConversationStore), nameof(IConversation), nameof(MutationResult),
                nameof(IConversationTurn), nameof(ConversationTurnRequest), nameof(ConversationTurnCommitResult), nameof(PostCommitDiagnostic),
                nameof(JournaledTurnIncompleteException), nameof(JournaledConversationCommitException), nameof(JournaledConversationPostCommitException),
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
                typeof(JournaledConversationCapabilities), typeof(IJournalOrphanMaintenanceStore),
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
            var turn = Turn();
            var store = new Mock<IToolExecutionJournalStore>(MockBehavior.Strict);
            using var cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            store.Setup(s => s.GetReviewAsync(turn.Identity.TurnId, token)).ReturnsAsync(new ExecutionReviewRecord(turn, []));
            store.Setup(s => s.QueryReviewsAsync(It.IsAny<ExecutionReviewQuery>(), token))
                .ReturnsAsync(new ExecutionReviewPage([new(turn, [])], "cursor"));
            store.Setup(s => s.AcknowledgeReviewAsync(turn.Identity.TurnId, 3, 2, "reviewer", "note", token)).Returns(Task.CompletedTask);
            store.Setup(s => s.PurgeAsync(turn.Identity.TurnId, 3, 2, true, token)).Returns(Task.CompletedTask);
            var journal = new ToolExecutionJournal(store.Object);
            var review = (await journal.GetReviewAsync(turn.Identity.TurnId, token))!;
            Assert.AreEqual(3L, review.ExecutionVersion);
            Assert.AreEqual(2L, review.ReviewVersion);
            Assert.IsTrue(review.IsAcknowledgementCurrent);
            await journal.AcknowledgeReviewAsync(review, "reviewer", "note", token);
            await journal.PurgeAsync(review, true, token);
            var page = await journal.QueryReviewsAsync(new(), token);
            Assert.AreEqual("cursor", page.NextCursor);
            await journal.AcknowledgeReviewAsync(page.Records.Single(), "reviewer", "note", token);

            var unrelated = new Mock<IToolExecutionJournalStore>(MockBehavior.Strict);
            var otherJournal = new ToolExecutionJournal(unrelated.Object);
            await Assert.ThrowsAsync<ArgumentException>(() => otherJournal.AcknowledgeReviewAsync(review, "reviewer"));
            Assert.Throws<ArgumentException>(() => otherJournal.PurgeAsync(review));
            unrelated.VerifyNoOtherCalls();
            store.VerifyAll();
        }

        [TestMethod]
        public async Task Facade_ValidatesQueriesAndPreservesBackendConflicts()
        {
            var store = new Mock<IToolExecutionJournalStore>(MockBehavior.Strict);
            var journal = new ToolExecutionJournal(store.Object);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => journal.QueryReviewsAsync(new(PageSize: 0)));
            await Assert.ThrowsAsync<ArgumentException>(() => journal.GetReviewAsync(Guid.Empty));
            store.VerifyNoOtherCalls();

            var turn = Turn();
            store.Setup(s => s.GetReviewAsync(turn.Identity.TurnId, default)).ReturnsAsync(new ExecutionReviewRecord(turn, []));
            var conflict = new JournalConcurrencyConflictException(turn.Identity.TurnId, "stale review");
            store.Setup(s => s.AcknowledgeReviewAsync(turn.Identity.TurnId, 3, 2, "reviewer", null, default)).ThrowsAsync(conflict);
            var review = (await journal.GetReviewAsync(turn.Identity.TurnId))!;
            var observed = await Assert.ThrowsAsync<JournalConcurrencyConflictException>(() => journal.AcknowledgeReviewAsync(review, "reviewer"));
            Assert.AreSame(conflict, observed);
        }

        [TestMethod]
        public async Task OrphanCleanup_UsesSameBackendAndExplicitFlags()
        {
            var store = new Mock<IToolExecutionJournalStore>(MockBehavior.Strict);
            var maintenance = store.As<IJournalOrphanMaintenanceStore>();
            using var cancellation = new CancellationTokenSource();
            var counts = new JournalPurgeResult(2, 5, 1);
            maintenance.Setup(m => m.PurgeOrphanedAsync(new(false, null), cancellation.Token)).ReturnsAsync(counts);
            maintenance.Setup(m => m.PurgeOrphanedAsync(new(true, Now), cancellation.Token)).ReturnsAsync(new JournalPurgeResult(3, 8, 0));
            var journal = new ToolExecutionJournal(store.Object);
            Assert.AreEqual(counts, await journal.PurgeOrphanedAsync(cancellationToken: cancellation.Token));
            Assert.AreEqual(3L, (await journal.PurgeOrphanedAsync(true, Now, cancellation.Token)).PurgedTurns);
            maintenance.VerifyAll();
        }

        [TestMethod]
        public void FlattenedReview_PreservesUnknownNullCaptureLossAndCheckpointEvidence()
        {
            var turn = Turn();
            var attempt = new ToolExecutionRecord(Guid.NewGuid(), turn.Identity, new(1, 2, 3, 4), "provider", "echo", null,
                ToolDispatchState.Checkpointed, Now, Now, 0);
            var unknown = ToolExecutionReview.FromRecord(attempt);
            Assert.AreEqual(ToolObservation.OutcomeUnknown, unknown.Observation);
            Assert.AreEqual(ToolExecutionReview.UnknownOutcomeAdvisory, unknown.Advisory);
            Assert.AreEqual(4, unknown.CallOccurrenceIndex);
            Assert.IsFalse(unknown.ResultCaptured);
            var returned = attempt with { Outcome = new(attempt.AttemptId, ToolObservation.Returned, null, Now, Now, ResultCaptured: true) };
            var review = ToolExecutionReview.FromRecord(returned);
            Assert.AreEqual(ToolObservation.Returned, review.Observation);
            Assert.IsTrue(review.ResultCaptured);
            Assert.IsNull(review.Result);
            var lost = returned with { Outcome = returned.Outcome! with { ResultCaptured = false, CaptureError = new("result", "Error", "lost") } };
            Assert.IsNotNull(ToolExecutionReview.FromRecord(lost).CaptureError);
            var notEntered = attempt with
            {
                DispatchState = ToolDispatchState.NotInvoked,
                Outcome = new(attempt.AttemptId, ToolObservation.NotInvoked, NotInvokedReason.CancelledBeforeDispatch, null, Now),
            };
            var rejection = ToolExecutionReview.FromRecord(notEntered);
            Assert.AreEqual(Now, rejection.CheckpointedAt);
            Assert.IsNull(rejection.InvocationStartedAt);
            Assert.AreEqual(NotInvokedReason.CancelledBeforeDispatch, rejection.NotInvokedReason);
        }

        [TestMethod]
        public void UnknownCannotBeWrittenAsTerminalOutcome()
        {
            var turn = Turn();
            var attempt = new ToolExecutionRecord(Guid.NewGuid(), turn.Identity, new(0, 0, 0, 0), "call", "echo", null,
                ToolDispatchState.Checkpointed, Now, Now, 0);
            var write = new ExecutionWrite(turn.Identity.TurnId, turn.Identity.OwnerId, 3, new(1, 1, Now, [], [], []), Now);
            Assert.Throws<ArgumentOutOfRangeException>(() => ExecutionJournalInvariants.ValidateOutcomeWrite(turn, write,
                new(attempt.AttemptId, ToolObservation.OutcomeUnknown, null, Now, Now), [attempt]));
        }

        [TestMethod]
        [DataRow(ToolObservation.Returned)]
        [DataRow(ToolObservation.Threw)]
        [DataRow(ToolObservation.Cancelled)]
        public void RecordedObservations_ExplainIncompleteTurnAndNeverGuaranteeEffects(ToolObservation observation)
        {
            var turn = Turn();
            var attempt = new ToolExecutionRecord(Guid.NewGuid(), turn.Identity, new(0, 0, 0, 0), "call", "echo", null,
                ToolDispatchState.Checkpointed, Now, Now, 0);
            var outcome = new ToolInvocationOutcome(attempt.AttemptId, observation, null, Now, Now,
                Result: observation == ToolObservation.Returned ? "observed value" : null,
                ResultCaptured: observation == ToolObservation.Returned,
                Error: observation == ToolObservation.Returned ? null : new("ToolFailure", "after effect"));
            var incomplete = ToolExecutionReview.FromRecord(attempt with { Outcome = outcome }, ExecutionTurnStatus.Interrupted);
            Assert.AreEqual(observation, incomplete.Observation);
            StringAssert.Contains(incomplete.Advisory!, "tool observation was recorded");
            StringAssert.Contains(incomplete.Advisory!, "interrupted");
            if (observation != ToolObservation.Returned)
            {
                StringAssert.Contains(incomplete.Advisory!, "External effects may still have occurred.");
                Assert.AreEqual("after effect", incomplete.Error!.Message);
            }
            var complete = ToolExecutionReview.FromRecord(attempt with { Outcome = outcome }, ExecutionTurnStatus.Completed);
            if (observation == ToolObservation.Returned) Assert.IsNull(complete.Advisory);
            else Assert.AreEqual("External effects may still have occurred.", complete.Advisory);
        }

        [TestMethod]
        [DataRow(NotInvokedReason.MissingTool, "not available")]
        [DataRow(NotInvokedReason.CancelledBeforeDispatch, "before dispatch")]
        [DataRow(NotInvokedReason.LocalPreflightFailed, "local preflight failed")]
        public void NonDispatchReview_ExplainsTheConfirmedReason(NotInvokedReason reason, string advisory)
        {
            var turn = Turn();
            var id = Guid.NewGuid();
            var attempt = new ToolExecutionRecord(id, turn.Identity, new(0, 0, 0, 0), "call", "echo", null,
                ToolDispatchState.NotInvoked, null, Now, 0,
                new(id, ToolObservation.NotInvoked, reason, null, Now, Error: new("Preflight", "detail")));
            var review = ToolExecutionReview.FromRecord(attempt);
            Assert.AreEqual(ToolObservation.NotInvoked, review.Observation);
            Assert.IsNull(review.InvocationStartedAt);
            Assert.AreEqual("detail", review.Error!.Message);
            StringAssert.Contains(review.Advisory!, advisory);
        }

        private static ExecutionTurnRecord Turn()
            => new(JournaledTurnIdentity.Create(Guid.NewGuid()), ExecutionPersistenceMode.Raw, ExecutionTurnStatus.Active,
                3, null, Now, Now, null, [new(1, 0, Now, [new(ChatRole.User, "hi")], [], [])],
                Acknowledgement: new("reviewer", Now, 3, null, 2));
    }
}
