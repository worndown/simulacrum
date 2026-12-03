using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Execution;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleAttributionTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class GoogleAttributionPersistenceTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CrudAndJournal_RetainConvertedAttributionAfterReopen(bool streaming)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Event(Grounding, Legacy, parts: [TextPart("  answer  ", signature: "c2ln")]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        ChatResponse response = captured.Responses[^1];
        ChatMessage assistant = response.Messages.Single();

        // CRUD persists messages, so exercise response extension properties using a message property too.
        assistant.AdditionalProperties = response.AdditionalProperties!.Clone();
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation conversation = this.NewConversation(messages: [Build.User("question"), assistant]);
        await store.CreateAsync(conversation);
        await store.AppendMessagesAsync(conversation.Id, [assistant], 2);
        IToolExecutionJournalStore ledger = store;
        DateTimeOffset now = this.Time.GetUtcNow();
        ChatResponseUpdate update = new(ChatRole.Assistant, assistant.Contents)
        {
            AdditionalProperties = response.AdditionalProperties,
            FinishReason = response.FinishReason
        };
        IReadOnlyList<ChatResponseUpdate> updates = streaming ? captured.Updates : [update];
        ExecutionTurnRecord turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(new JournaledTurnIdentity(Guid.NewGuid(), null, "owner"),
            ExecutionPersistenceMode.Raw, null,
            new TurnTranscriptSnapshot(1, 0, now, [assistant], updates, []), now));
        turn = await ledger.SaveSnapshotAsync(new ExecutionWrite(turn.Identity.TurnId, "owner", turn.Version,
            new TurnTranscriptSnapshot(1, 1, now, [assistant], updates, []), now));

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        foreach (ChatMessage restored in (await reopened.GetConversationAsync(conversation.Id))!.Messages.Skip(1))
        {
            AssertAttribution(restored);
        }

        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        foreach (ExecutionSnapshot snapshot in review.Snapshots)
        {
            AssertAttribution(snapshot.Messages.Single());
            ChatResponse restored = snapshot.PartialUpdates.ToChatResponseWithRawRepresentation();
            Assert.IsNotNull(restored.AdditionalProperties![GroundingKey]);
            AssertSearch(restored);
            Assert.HasCount(3, Spans(restored));
            Assert.AreEqual("answer", Spans(restored)[0].Text.Text[2..8]);
        }
    }

    private static void AssertAttribution(ChatMessage restored)
    {
        ChatResponse response = new(restored);
        Assert.AreEqual("  answer  ", response.Text);
        AssertSearch(response);
        Assert.HasCount(3, Spans(response));
        Assert.IsNotNull(restored.AdditionalProperties![GroundingKey]);
        Assert.IsNotNull(restored.AdditionalProperties[CitationKey]);
        foreach ((TextContent Text, CitationAnnotation Citation, TextSpanAnnotatedRegion Span) span in Spans(response))
        {
            Assert.IsNull(span.Text.RawRepresentation);
            Assert.IsNull(span.Citation.RawRepresentation);
            if (span.Citation.Title != "Legacy")
            {
                Assert.IsNotNull(span.Citation.AdditionalProperties!["google.grounding_support"]);
                Assert.IsNotNull(span.Citation.AdditionalProperties["google.grounding_chunk"]);
            }
            else
            {
                JsonElement original = AsJson(span.Citation.AdditionalProperties!["google.citation"]);
                Assert.AreEqual("CC-BY", original.GetProperty("license").GetString());
                Assert.AreEqual(2020, original.GetProperty("publicationDate").GetProperty("year").GetInt32());
            }
        }

        Assert.IsTrue(Citations(response).Any(c => c.Title == "Unresolved" && c.AnnotatedRegions is null));
        Assert.AreEqual("c2ln", restored.Contents.OfType<TextReasoningContent>().Single().ProtectedData);
    }
}