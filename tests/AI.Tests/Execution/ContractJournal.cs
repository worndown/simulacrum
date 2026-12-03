using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Tests.Execution
{
    /// <summary>
    /// Contract state model only: applies production invariants before publishing a replacement record.
    /// Does not claim serialization, isolation, or restart durability (phase 02 verification).
    /// </summary>
    internal sealed class ContractJournal
    {
        private readonly Dictionary<Guid, ExecutionTurnRecord> turns = [];
        private readonly Dictionary<Guid, List<ToolExecutionRecord>> attempts = [];

        public ExecutionTurnRecord Begin(BeginExecutionTurn request)
        {
            ExecutionJournalInvariants.ValidateBegin(request);
            if (this.turns.ContainsKey(request.Identity.TurnId))
            {
                throw new JournalInvalidTransitionException(request.Identity.TurnId, "Turn ID already exists.");
            }

            var turn = new ExecutionTurnRecord(request.Identity, request.PersistenceMode, ExecutionTurnStatus.Active,
                0, request.BaseMessageCount, request.CreatedAt,
                request.CreatedAt > request.InitialSnapshot.CapturedAt ? request.CreatedAt : request.InitialSnapshot.CapturedAt,
                null, [request.InitialSnapshot]);
            this.turns.Add(turn.Identity.TurnId, turn);
            this.attempts.Add(turn.Identity.TurnId, []);
            return turn;
        }

        public ExecutionTurnRecord Read(Guid id) => this.turns[id];
        public IReadOnlyList<ToolExecutionRecord> Attempts(Guid id) => this.attempts[id].ToArray();

        public ExecutionTurnRecord Apply(ExecutionTurnMutation request)
        {
            ExecutionTurnRecord turn = this.Read(request.TurnId);
            List<ToolExecutionRecord> executions = this.attempts[request.TurnId];
            switch (request)
            {
                case SaveTurnSnapshot:
                    ExecutionJournalInvariants.ValidateSnapshotWrite(turn, request.Write, executions);
                    break;
                case CheckpointToolInvocation checkpoint:
                    ExecutionJournalInvariants.ValidateCheckpoint(turn, request.Write, checkpoint.Checkpoint, executions);
                    break;
                case RecordNotInvokedTool rejected:
                    ExecutionJournalInvariants.ValidateNotInvoked(turn, request.Write,
                        new(rejected.CallId!, rejected.ToolName, rejected.Arguments?.ToDictionary(p => p.Key, p => p.Value)),
                        rejected.Position, rejected.Outcome, executions);
                    break;
                case RecordToolOutcome observed:
                    ExecutionJournalInvariants.ValidateOutcomeWrite(turn, request.Write, observed.Outcome, executions);
                    break;
                case InterruptExecutionTurn interruptionRequest:
                    ExecutionJournalInvariants.ValidateInterruption(turn, request.Write, interruptionRequest.Interruption);
                    break;
                case CompleteExecutionTurn complete:
                    ExecutionJournalInvariants.ValidateStandaloneCompletion(turn, request.Write, complete.ExchangeComplete, executions);
                    break;
            }
            Guid? newId = request switch
            {
                CheckpointToolInvocation c => c.Checkpoint.AttemptId,
                RecordNotInvokedTool n => n.AttemptId,
                _ => null,
            };
            if (newId is { } id && this.attempts.Values.SelectMany(a => a).Any(a => a.AttemptId == id))
            {
                throw new JournalInvalidTransitionException(request.TurnId, "Globally duplicate attempt ID.");
            }

            switch (request)
            {
                case CheckpointToolInvocation c:
                    executions.Add(new(c.Checkpoint.AttemptId, turn.Identity, c.Checkpoint.Position,
                        c.Checkpoint.CallId, c.Checkpoint.ToolName, c.Checkpoint.Arguments,
                        ToolDispatchState.Checkpointed, c.Checkpoint.CheckpointedAt, c.UpdatedAt, executions.Count));
                    break;
                case RecordNotInvokedTool n:
                    executions.Add(new(n.AttemptId, turn.Identity, n.Position, n.CallId, n.ToolName, n.Arguments,
                        ToolDispatchState.NotInvoked, null, n.UpdatedAt, executions.Count,
                        new(n.AttemptId, ToolObservation.NotInvoked, n.Reason, null, n.UpdatedAt,
                            n.Result, n.ResultCaptured, n.Error, n.CaptureError)));
                    break;
                case RecordToolOutcome o:
                    int index = executions.FindIndex(a => a.AttemptId == o.Outcome.AttemptId);
                    executions[index] = executions[index] with
                    {
                        Outcome = o.Outcome,
                        DispatchState = o.Outcome.Observation == ToolObservation.NotInvoked
                            ? ToolDispatchState.NotInvoked : ToolDispatchState.Checkpointed,
                    };
                    break;
            }

            ExecutionTurnRecord updated = turn with
            {
                Version = checked(turn.Version + 1), UpdatedAt = request.UpdatedAt,
                Snapshots = [.. turn.Snapshots, request.Snapshot],
                Status = request switch
                {
                    InterruptExecutionTurn => ExecutionTurnStatus.Interrupted,
                    CompleteExecutionTurn => ExecutionTurnStatus.Completed,
                    _ => turn.Status,
                },
                Interruption = request is InterruptExecutionTurn interrupted ? interrupted.Interruption : turn.Interruption,
                CleanupErrors = request is InterruptExecutionTurn cleanup ? cleanup.CleanupErrors : turn.CleanupErrors,
                CompletedAt = request is CompleteExecutionTurn ? request.UpdatedAt : null,
            };
            this.turns[request.TurnId] = updated;
            return updated;
        }

        public ExecutionTurnRecord Acknowledge(AcknowledgeExecutionReview request, DateTimeOffset reviewedAt)
        {
            ExecutionTurnRecord turn = this.Read(request.TurnId);
            ExecutionJournalInvariants.ValidateAcknowledgement(turn, request.TurnId,
                request.ExpectedExecutionVersion, request.ExpectedReviewVersion, request.ReviewerId);
            ExecutionTurnRecord reviewed = turn with
            {
                Acknowledgement = new(request.ReviewerId, reviewedAt, turn.Version, request.Note, turn.ReviewVersion + 1),
            };
            this.turns[request.TurnId] = reviewed;
            return reviewed;
        }
    }
}
