using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalConversationCommitTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow("owner")]
    [DataRow("version")]
    [DataRow("conversation")]
    [DataRow("base")]
    [DataRow("raw")]
    [DataRow("incomplete")]
    [DataRow("unresolved")]
    [DataRow("missing evidence")]
    [DataRow("missing ID")]
    [DataRow("duplicate ID")]
    [DataRow("different messages")]
    [DataRow("serialization")]
    public async Task InvalidAtomicCommit_ChangesNeitherHistoryNorJournal(string fault)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        IJournaledConversationCommitStore commits = store;
        Guid id = Guid.NewGuid();
        JournaledTurnIdentity identity = new(Guid.NewGuid(), id, "owner");
        ChatMessage user = Build.User("question").WithId(Guid.NewGuid());
        ChatMessage assistant = Build.Assistant("finished").WithId(Guid.NewGuid());
        ExecutionTurnRecord turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(identity,
            fault == "raw" ? ExecutionPersistenceMode.Raw : ExecutionPersistenceMode.ConversationStore,
            fault == "raw" ? null : 0, new TurnTranscriptSnapshot(1, 0, this.Time.GetUtcNow(), [user], [], []), this.Time.GetUtcNow()));
        TurnTranscriptSnapshot final = new(1, 1, this.Time.GetUtcNow(), [user, assistant], [], []);
        if (fault == "unresolved")
        {
            FunctionCallContent call = new("call", "echo");
            TurnTranscriptSnapshot checkpoint = final with { Messages = [user, new ChatMessage(ChatRole.Assistant, [call])] };
            turn = await ledger.CheckpointInvocationAsync(new ExecutionWrite(identity.TurnId, identity.OwnerId, turn.Version, checkpoint, this.Time.GetUtcNow()),
                ToolInvocationCheckpoint.Create(identity, new ToolCallPosition(0, 0, 0, 0), call, this.Time.GetUtcNow()));
            final = final with { Sequence = 2 };
        }

        if (fault is "incomplete" or "missing evidence")
        {
            ChatMessage call = new(ChatRole.Assistant, [new FunctionCallContent("call", "echo")]) { MessageId = Guid.NewGuid().ToString() };
            final = final with
            {
                Messages = fault == "incomplete"
                    ? [user, call]
                    : [user, call, new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call", "value")]) { MessageId = Guid.NewGuid().ToString() }, assistant]
            };
        }

        if (fault == "missing ID")
        {
            assistant.MessageId = null;
        }

        if (fault == "duplicate ID")
        {
            assistant.MessageId = user.MessageId;
        }

        if (fault == "serialization")
        {
            assistant.AdditionalProperties = new AdditionalPropertiesDictionary { ["poison"] = new Poison() };
        }

        IReadOnlyList<ChatMessage> messages = fault == "different messages"
            ? [user, Build.Assistant("different").WithId(Guid.NewGuid())]
            : final.Messages;
        ConversationData data = new(fault == "conversation" ? Guid.NewGuid() : id, null, "/new/ancestors",
            this.Time.GetUtcNow(), this.Time.GetUtcNow(), false, false, messages);
        long version = turn.Version + (fault == "version" ? 1 : 0);
        if (fault == "owner")
        {
            identity = new JournaledTurnIdentity(identity.TurnId, identity.ConversationId, "different");
        }

        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path);

        Task Act() => fault == "base"
            ? commits.CommitAppendAsync(new JournaledConversationAppend(id, messages, 1, identity, version, final))
            : commits.CommitCreateAsync(new JournaledConversationCreate(data, identity, version, final));

        await Assert.ThrowsAsync<Exception>(Act);
        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], table);
        }

        Assert.AreEqual(ExecutionTurnStatus.Active, (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!.Status);
        Assert.AreSame(ledger, commits.JournalStore);
    }

    private sealed class Poison
    {
        public string Value => throw new InvalidOperationException("cannot serialize");
    }
}