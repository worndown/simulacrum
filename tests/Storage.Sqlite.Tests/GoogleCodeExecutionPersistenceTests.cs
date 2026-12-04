using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Execution;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleCodeExecutionTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;
using static Simulacrum.AI.Core.Tests.Converters.GoogleInteractionsCodeExecutionTests;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class GoogleCodeExecutionPersistenceTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CrudAndJournal_ReopenAndReplayExactHostedPayloads(bool streaming, bool followUpStreaming)
    {
        string[] initial = streaming ? Transcript.Select((p, i) => Event([p], i == Transcript.Length - 1 ? "STOP" : null)).ToArray() : [Event(Transcript)];
        int request = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++request == 1
            ? streaming ? EventStream(initial) : ScriptedHttpHandler.JsonResponse(initial.Single())
            : followUpStreaming
                ? EventStream(Event([TextPart("ok")]))
                : ScriptedHttpHandler.JsonResponse(Event([TextPart("ok")]))));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        ChatResponse response = captured.Responses[^1];
        ChatMessage assistant = response.Messages.Single();
        Assert.HasCount(9, Hosted(assistant));
        await Send(assistant);
        JsonElement[] originalParts = ModelParts(handler.Requests[^1].Body!);
        string path = this.NewDbPath();
        Conversation conversation = this.NewConversation(messages: [Build.User("question"), assistant]);
        ExecutionTurnRecord turn;
        using (SqliteConversationStore store = await this.CreateStoreAsync(path))
        {
            await store.CreateAsync(conversation);
            await store.AppendMessagesAsync(conversation.Id, [assistant], 2);
            IToolExecutionJournalStore ledger = store;
            DateTimeOffset now = this.Time.GetUtcNow();
            IReadOnlyList<ChatResponseUpdate> updates = streaming ? captured.Updates : [new ChatResponseUpdate(ChatRole.Assistant, assistant.Contents) { FinishReason = response.FinishReason }];
            turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(new JournaledTurnIdentity(Guid.NewGuid(), null, "owner"), ExecutionPersistenceMode.Raw, null,
                new TurnTranscriptSnapshot(1, 0, now, [assistant], updates, []), now));
            turn = await ledger.SaveSnapshotAsync(new ExecutionWrite(turn.Identity.TurnId, "owner", turn.Version,
                new TurnTranscriptSnapshot(1, 1, now, [assistant], updates, []), now));
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        foreach (ChatMessage restored in (await reopened.GetConversationAsync(conversation.Id))!.Messages.Skip(1))
        {
            AssertSameTranscript(assistant, restored, restored: true);
            await Send(restored);
            AssertWireEqual(originalParts, ModelParts(handler.Requests[^1].Body!));
        }

        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.HasCount(2, review.Snapshots);
        foreach (ExecutionSnapshot snapshot in review.Snapshots)
        {
            AssertSameTranscript(assistant, snapshot.Messages.Single(), restored: true);
            await Send(snapshot.Messages.Single());
            AssertWireEqual(originalParts, ModelParts(handler.Requests[^1].Body!));
            foreach (ChatResponse restored in new[] { snapshot.PartialUpdates.ToChatResponse(), snapshot.PartialUpdates.ToChatResponseWithRawRepresentation() })
            {
                AssertSameTranscript(assistant, restored.Messages.Single(), restored: true);
                await Send(restored.Messages.Single());
                AssertWireEqual(originalParts, ModelParts(handler.Requests[^1].Body!));
            }
        }

        async Task Send(ChatMessage message)
        {
            ChatMessage[] messages = [new(ChatRole.User, "question"), message, new(ChatRole.User, "follow up")];
            if (followUpStreaming)
            {
                await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(messages))
                {
                }
            }
            else
            {
                await client.GetResponseAsync(messages);
            }
        }
    }
}