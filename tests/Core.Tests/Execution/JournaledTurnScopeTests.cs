using Microsoft.Extensions.AI;
using Moq;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Core.Tests.Execution;

[TestClass]
[TestCategory("Unit")]
public sealed class JournaledTurnScopeTests
{
    [TestMethod]
    [DataRow(ExecutionPersistenceMode.Raw)]
    [DataRow(ExecutionPersistenceMode.InMemory)]
    public async Task RawCapture_UsesOnlyCoreAndInternalTestJournal(ExecutionPersistenceMode mode)
    {
        MemoryJournal memory = new();
        object replay = new();
        ChatMessage history = new(ChatRole.Assistant, [new TextReasoningContent("reason") { RawRepresentation = replay }]);
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(memory.Journal,
            [new ChatMessage(ChatRole.User, "current")], [history], mode);
        Assert.HasCount(1, memory.Turns);
        Assert.AreEqual(ExecutionTurnStatus.Active, scope.Status);
        await using ModelRequestCapture capture = scope.BeginModelRequest();
        Assert.AreSame(replay, capture.RequestMessages[0].Contents.Single().RawRepresentation);
        ChatResponse response = new(new ChatMessage(ChatRole.Assistant, "complete"))
        {
            ResponseId = "r", ModelId = "m", Usage = new UsageDetails { InputTokenCount = 3, OutputTokenCount = 2 }
        };
        capture.AcceptResponse(response);
        response.Messages.Clear();
        response.ModelId = "mutated";
        response.Usage.InputTokenCount = 99;
        Assert.AreEqual("r", scope.Responses[0].ResponseId);
        Assert.AreEqual("m", scope.Responses[0].ModelId);
        Assert.AreEqual(3L, scope.Responses[0].Usage!.InputTokenCount);
        scope.Responses[0].Messages.Clear();
        Assert.HasCount(2, scope.Transcript);
        Assert.AreEqual(1, memory.Turns[scope.TurnId].Snapshots.Count, "Pure text remains buffered until completion.");
        await scope.CompleteAsync();
        Assert.AreEqual(ExecutionTurnStatus.Completed, memory.Turns[scope.TurnId].Status);
        Assert.HasCount(2, memory.Turns[scope.TurnId].Snapshots[^1].Messages);
        Assert.AreEqual("current", memory.Turns[scope.TurnId].Snapshots[^1].Messages[0].Text);
    }

    [TestMethod]
    public async Task InterleavedScopes_KeepIdentityAndCaptureIsolatedWithoutAmbientState()
    {
        MemoryJournal memory = new();
        await using JournaledTurnScope first = await JournaledTurnScope.BeginAsync(memory.Journal, [new ChatMessage(ChatRole.User, "one")]);
        await using JournaledTurnScope second = await JournaledTurnScope.BeginAsync(memory.Journal, [new ChatMessage(ChatRole.User, "two")]);
        await using ModelRequestCapture firstRequest = first.BeginModelRequest();
        await using ModelRequestCapture secondRequest = second.BeginModelRequest();
        secondRequest.AcceptResponse(new ChatResponse(new ChatMessage(ChatRole.Assistant, "second")));
        firstRequest.AcceptResponse(new ChatResponse(new ChatMessage(ChatRole.Assistant, "first")));
        await second.CompleteAsync();
        await first.AbortAsync();
        Assert.AreNotEqual(first.TurnId, second.TurnId);
        Assert.AreEqual("one", memory.Turns[first.TurnId].Snapshots[^1].Messages[0].Text);
        Assert.AreEqual("two", memory.Turns[second.TurnId].Snapshots[^1].Messages[0].Text);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, memory.Turns[first.TurnId].Status);
        Assert.AreEqual(ExecutionTurnStatus.Completed, memory.Turns[second.TurnId].Status);
    }

    // Orchestration model only. Durability and restart evidence live in JournalScopeTests on SQLite.
    private sealed class MemoryJournal
    {
        public MemoryJournal()
        {
            Mock<IToolExecutionJournalStore> store = new(MockBehavior.Strict);
            store.Setup(s => s.BeginTurnAsync(It.IsAny<BeginExecutionTurn>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((BeginExecutionTurn request, CancellationToken token) =>
                {
                    token.ThrowIfCancellationRequested();
                    ExecutionJournalInvariants.ValidateBegin(request);
                    TurnTranscriptSnapshot snapshot = JournalCodec.CaptureTranscript(request.InitialSnapshot).Value!;
                    ExecutionTurnRecord turn = new(request.Identity, request.PersistenceMode, ExecutionTurnStatus.Active,
                        0, request.BaseMessageCount, request.CreatedAt, request.CreatedAt, null, [snapshot]);
                    this.Turns.Add(turn.Identity.TurnId, turn);
                    return turn;
                });
            store.Setup(s => s.CompleteTurnAsync(It.IsAny<ExecutionWrite>(), true, It.IsAny<CancellationToken>()))
                .ReturnsAsync((ExecutionWrite write, bool complete, CancellationToken token) =>
                {
                    token.ThrowIfCancellationRequested();
                    ExecutionTurnRecord turn = this.Turns[write.TurnId];
                    ExecutionJournalInvariants.ValidateStandaloneCompletion(turn, write, complete, []);
                    return this.Turns[write.TurnId] = this.Apply(turn, write) with { Status = ExecutionTurnStatus.Completed, CompletedAt = write.UpdatedAt };
                });
            store.Setup(s => s.InterruptTurnAsync(It.IsAny<ExecutionWrite>(), It.IsAny<TurnInterruption>(),
                    It.IsAny<IReadOnlyList<ToolErrorDiagnostic>?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ExecutionWrite write, TurnInterruption interruption, IReadOnlyList<ToolErrorDiagnostic>? errors, CancellationToken token) =>
                {
                    token.ThrowIfCancellationRequested();
                    ExecutionTurnRecord turn = this.Turns[write.TurnId];
                    ExecutionJournalInvariants.ValidateInterruption(turn, write, interruption);
                    return this.Turns[write.TurnId] = this.Apply(turn, write) with { Status = ExecutionTurnStatus.Interrupted, Interruption = interruption };
                });
            this.Journal = new ToolExecutionJournal(store.Object);
        }

        public Dictionary<Guid, ExecutionTurnRecord> Turns { get; } = [];
        public ToolExecutionJournal Journal { get; }

        private ExecutionTurnRecord Apply(ExecutionTurnRecord turn, ExecutionWrite write)
            => turn with
            {
                Version = turn.Version + 1, UpdatedAt = write.UpdatedAt,
                Snapshots = [.. turn.Snapshots, JournalCodec.CaptureTranscript(write.Snapshot).Value!]
            };
    }
}