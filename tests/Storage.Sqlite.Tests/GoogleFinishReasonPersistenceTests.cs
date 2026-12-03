using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Execution;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleFinishReasonTestSupport;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class GoogleFinishReasonPersistenceTests : SqliteStoreTestBase
{
    public static IEnumerable<object[]> PersistenceCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach ((string Native, ChatFinishReason Expected) pair in RepresentableReasons)
        {
            if (!streaming || pair.Native is not ("FINISH_REASON_UNSPECIFIED" or "CONTINUATION"))
            {
                yield return [streaming, pair.Native, pair.Expected.Value];
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(PersistenceCases))]
    public async Task JsonResponseAndUpdates_RoundTripExactReasonsAndDiagnostics(bool streaming, string native, string expected)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(WithContent(native, "text"), Feedback("SAFETY"), Usage()));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, streaming);
        ChatResponse original = captured.Responses[^1];
        ChatResponse restored = JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(original))!;
        AssertResponse(restored, native, expected);
        Assert.IsNull(restored.Messages.Single().Contents.Single().RawRepresentation);
        List<ChatResponseUpdate> updates = Updates(captured, streaming);
        List<ChatResponseUpdate> restoredUpdates = JsonSerializer.Deserialize<List<ChatResponseUpdate>>(JsonSerializer.Serialize(updates))!;
        Assert.HasCount(1, restoredUpdates.SelectMany(update => update.Contents).OfType<UsageContent>().ToArray());
        AssertReason(restoredUpdates[^1].FinishReason, new ChatFinishReason(expected));
        foreach (ChatResponse aggregated in new[] { restoredUpdates.ToChatResponse(), restoredUpdates.ToChatResponseWithRawRepresentation() })
        {
            AssertResponse(aggregated, native, expected);
        }
    }

    [TestMethod]
    [DynamicData(nameof(PersistenceCases))]
    public async Task JournalBeginSaveAndReopen_PreserveResponseMetadataInBothAggregations(bool streaming, string native, string expected)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(WithContent(native, "text"), Feedback("SAFETY"), Usage()));
        using GoogleInteractionsChatClient client = ChatClient(handler, vertexAI: true);
        CapturedResponses captured = await Capture(client, streaming);
        ChatMessage assistant = captured.Responses[^1].Messages.Single();
        List<ChatResponseUpdate> updates = Updates(captured, streaming);
        string path = this.NewDbPath();
        Conversation conversation = this.NewConversation(messages: [Build.User("question"), assistant]);
        ExecutionTurnRecord turn;
        using (SqliteConversationStore store = await this.CreateStoreAsync(path))
        {
            await store.CreateAsync(conversation);
            await store.AppendMessagesAsync(conversation.Id, [assistant], 2);
            IToolExecutionJournalStore ledger = store;
            DateTimeOffset now = this.Time.GetUtcNow();
            turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(new JournaledTurnIdentity(Guid.NewGuid(), null, "owner"), ExecutionPersistenceMode.Raw, null,
                new TurnTranscriptSnapshot(1, 0, now, [assistant], updates, []), now));
            turn = await ledger.SaveSnapshotAsync(new ExecutionWrite(turn.Identity.TurnId, "owner", turn.Version,
                new TurnTranscriptSnapshot(1, 1, now, [assistant], updates, []), now));
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ChatMessage[] crudMessages = (await reopened.GetConversationAsync(conversation.Id))!.Messages.Skip(1).ToArray();
        Assert.HasCount(2, crudMessages);
        foreach (ChatMessage restored in crudMessages)
        {
            Assert.AreEqual("  answer\n", restored.Text);

            // Message CRUD stores content, not response-level completion metadata.
            Assert.IsNull(restored.AdditionalProperties);
            Assert.IsNull(new ChatResponse(restored).FinishReason);
        }

        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.HasCount(2, review.Snapshots);
        foreach (ExecutionSnapshot snapshot in review.Snapshots)
        {
            Assert.AreEqual("  answer\n", snapshot.Messages.Single().Text);
            AssertReason(snapshot.PartialUpdates[^1].FinishReason, new ChatFinishReason(expected));
            Assert.HasCount(1, snapshot.PartialUpdates.SelectMany(update => update.Contents).OfType<UsageContent>().ToArray());
            foreach (ChatResponse restored in new[] { snapshot.PartialUpdates.ToChatResponse(), snapshot.PartialUpdates.ToChatResponseWithRawRepresentation() })
            {
                AssertResponse(restored, native, expected);
            }
        }
    }

    private static List<ChatResponseUpdate> Updates(CapturedResponses captured, bool streaming)
    {
        if (streaming)
        {
            return captured.Updates;
        }

        ChatResponse response = captured.Responses.Single();
        return
        [
            new ChatResponseUpdate(ChatRole.Assistant, response.Messages.Single().Contents), new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(response.Usage!)])
            {
                FinishReason = response.FinishReason,
                AdditionalProperties = response.AdditionalProperties
            }
        ];
    }

    private static void AssertResponse(ChatResponse response, string native, string expected)
    {
        AssertReason(response.FinishReason, new ChatFinishReason(expected));
        AssertRestoredDiagnostics(response, native);
        AssertUsage(response.Usage);
        Assert.AreEqual(3L, response.Usage!.CachedInputTokenCount);
        Assert.AreEqual(4L, response.Usage.ReasoningTokenCount);
        Assert.AreEqual(5L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
        Assert.AreEqual("  answer\n", response.Text);
    }
}