using System.Diagnostics;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationServiceTelemetryTests
{
    [TestMethod]
    public async Task FirstAndSubsequentTurns_RecordConfirmedHistoryAndModelRoundTrips()
    {
        using ConversationTelemetryListener telemetry = new();
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        await harness.Service.CreateConversationAsync(null, null);
        Assert.IsEmpty(telemetry.Turns);
        Assert.IsEmpty(telemetry.CompletedTurns);

        using FakeChatClient client = new FakeChatClient()
            .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "call-1", new Dictionary<string, object?> { ["value"] = "echoed" })))
            .RespondWith(Chat.AssistantText("first"))
            .RespondWith(Chat.AssistantText("second"));
        Guid id = await harness.Service.CreateConversationAsync(client, Chat.User("start"), Tools.With(Tools.Echo()));
        await harness.Service.CompleteAsync(id, client, Chat.User("continue"));

        CollectionAssert.AreEqual(new long[] { 1, 1 }, telemetry.CompletedTurns);
        CollectionAssert.AreEqual(new long[] { 2, 1 }, telemetry.ModelCalls);
        Assert.HasCount(2, telemetry.Turns);
        foreach (Activity turn in telemetry.Turns)
        {
            Assert.AreEqual("Conversation.Turn", turn.OperationName);
            Assert.AreEqual(id, turn.GetTagItem(Telemetry.TagConversationId));
            Assert.AreEqual("TestProvider", turn.GetTagItem(Telemetry.TagProvider));
            Assert.AreEqual("test-model", turn.GetTagItem(Telemetry.TagModelId));
            Assert.AreEqual("completed", turn.GetTagItem("turn.outcome"));
            Assert.AreEqual(ActivityStatusCode.Ok, turn.Status);
        }

        CollectionAssert.AreEqual(harness.Store.UsageRecords.Select(record => record.TurnId).Distinct().ToArray(),
            telemetry.Turns.Select(turn => (Guid)turn.GetTagItem(Telemetry.TagTurnId)!).ToArray());
    }

    [TestMethod]
    [DataRow("completed", ActivityStatusCode.Ok)]
    [DataRow("failed", ActivityStatusCode.Error)]
    [DataRow("cancelled", ActivityStatusCode.Unset)]
    [DataRow("abandoned", ActivityStatusCode.Unset)]
    public async Task Streaming_RecordsOutcomeAfterExhaustionOrDisposal(string outcome, ActivityStatusCode status)
    {
        using ConversationTelemetryListener telemetry = new();
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        using CancellationTokenSource cancellation = new();
        Guid id = harness.SeedConversation();
        using FakeChatClient client = new();
        ChatResponseUpdate first = new(ChatRole.Assistant, "partial");
        ChatResponseUpdate last = new(ChatRole.Assistant, " end");
        if (outcome == "failed")
        {
            client.StreamThenThrow([first], new IOException("private provider error"));
        }
        else
        {
            client.StreamWith(first, last);
        }

        Activity? callerActivity = Activity.Current;
        await using (IAsyncEnumerator<ChatResponseUpdate> stream = harness.Service.CompleteStreamingAsync(id, client, Chat.User("start"))
                         .GetAsyncEnumerator(cancellation.Token))
        {
            Assert.IsTrue(await stream.MoveNextAsync());
            Assert.AreSame(callerActivity, Activity.Current);
            Assert.IsEmpty(telemetry.Turns);
            Assert.IsEmpty(telemetry.CompletedTurns);
            if (outcome == "completed")
            {
                Assert.IsTrue(await stream.MoveNextAsync());
                Assert.IsFalse(await stream.MoveNextAsync());
            }
            else if (outcome == "cancelled")
            {
                cancellation.Cancel();
                await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => stream.MoveNextAsync().AsTask());
            }
            else if (outcome == "failed")
            {
                await Assert.ThrowsExactlyAsync<IOException>(() => stream.MoveNextAsync().AsTask());
            }
        }

        Assert.AreSame(callerActivity, Activity.Current);
        Activity turn = telemetry.Turns.Single();
        Assert.AreEqual(id, turn.GetTagItem(Telemetry.TagConversationId));
        Assert.AreEqual(outcome, turn.GetTagItem("turn.outcome"));
        Assert.AreEqual(status, turn.Status);
        Assert.IsNull(turn.StatusDescription);
        int committed = outcome == "completed" ? 1 : 0;
        Assert.AreEqual(committed, telemetry.CompletedTurns.Sum());
        Assert.AreEqual(committed, telemetry.ModelCalls.Sum());
        Assert.HasCount(committed * 2, (await harness.Store.GetConversationAsync(id))!.Messages);
    }

    [TestMethod]
    [DataRow("create")]
    [DataRow("append")]
    [DataRow("stream")]
    public async Task UsageFailure_AlreadyCountedHistoryExactlyOnce(string operation)
    {
        using ConversationTelemetryListener telemetry = new();
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        using FakeChatClient client = new FakeChatClient().RespondWith(Chat.AssistantText("saved"))
            .StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "saved"));
        Guid id = operation == "create" ? Guid.Empty : harness.SeedConversation();
        IOException usageError = new("private usage error");
        harness.Store.BeforeRecordUsage = record =>
        {
            id = record.ConversationId;
            CollectionAssert.AreEqual(new long[] { 1 }, telemetry.CompletedTurns);
            CollectionAssert.AreEqual(new long[] { 1 }, telemetry.ModelCalls);
            Assert.AreEqual("Conversation.Turn", Activity.Current?.OperationName);
            throw usageError;
        };

        async Task Complete()
        {
            if (operation == "create")
            {
                await harness.Service.CreateConversationAsync(client, Chat.User("start"));
            }
            else if (operation == "append")
            {
                await harness.Service.CompleteAsync(id, client, Chat.User("start"));
            }
            else
            {
                await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, Chat.User("start")))
                {
                }
            }
        }

        Assert.AreSame(usageError, await Assert.ThrowsExactlyAsync<IOException>(Complete));
        Assert.HasCount(2, (await harness.Store.GetConversationAsync(id))!.Messages);
        Assert.IsEmpty(harness.Store.UsageRecords);
        CollectionAssert.AreEqual(new long[] { 1 }, telemetry.CompletedTurns);
        CollectionAssert.AreEqual(new long[] { 1 }, telemetry.ModelCalls);
        Activity turn = telemetry.Turns.Single();
        Assert.AreEqual("post_commit_error", turn.GetTagItem("turn.outcome"));
        Assert.AreEqual(ActivityStatusCode.Error, turn.Status);
        Assert.IsNull(turn.StatusDescription);
    }
}
