using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalManualTurnTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public async Task ManualExchange_CommitsOnceWithCorrelatedOccurrencesAndUsage(bool streamCalls, bool streamFinal, bool create)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation baseline = this.NewConversation(messages: [Build.User("baseline")]);
        if (!create)
        {
            await store.CreateAsync(baseline);
        }

        ShapeProbe shape = new();
        await using ServiceProvider provider = this.Provider(store, shape);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        ManualClient client = new();
        ChatResponse offered = Calls(2);
        client.Responses.Enqueue(offered);
        client.Responses.Enqueue(Build.AssistantResponse("finished"));
        client.Streams.Enqueue(() => Updates(new ChatResponseUpdate(ChatRole.Assistant, offered.Messages[0].Contents) { MessageId = "calls" }));
        client.Streams.Enqueue(() => Updates(new ChatResponseUpdate(ChatRole.Assistant, "finished") { MessageId = "final" }));
        int invoked = 0;
        ChatOptions defaults = Options(async _ =>
        {
            invoked++;
            using SqliteConversationStore reader = await this.CreateStoreAsync(path);
            ExecutionReviewRecord active = (await reader.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Active))).Records.Single();
            Assert.AreEqual(ToolObservation.OutcomeUnknown, active.Attempts[^1].Observation);
            Assert.AreEqual(create ? 0 : 1, (await reader.GetConversationAsync(active.ConversationId!.Value))?.Messages.Count ?? 0);
            return $"result-{invoked}";
        });
        await using IConversationTurn turn = await service.BeginTurnAsync(new ConversationTurnRequest(create ? null : baseline.Id,
            Build.User("question"), defaults, create ? "/manual/nested" : "/"), client);
        Assert.AreEqual("manual-owner", turn.OwnerId);
        Assert.AreEqual(ExecutionTurnStatus.Active, turn.Status);
        Assert.HasCount(1, turn.Transcript);
        Assert.AreEqual(1, shape.Calls);
        await Assert.ThrowsAsync<JournaledTurnIncompleteException>(() => turn.CommitAsync());
        if (streamCalls)
        {
            await Consume(turn.GenerateStreamingResponseAsync());
        }
        else
        {
            await turn.GenerateResponseAsync();
        }

        Assert.AreEqual(0, invoked, "Manual generation never invokes offered tools.");
        Assert.HasCount(2, turn.PendingToolCalls);
        ToolCallReference first = turn.PendingToolCalls[0];
        ToolCallReference second = turn.PendingToolCalls[1];
        Assert.AreEqual(0, first.ModelRequestIndex);
        Assert.AreEqual(1, second.CallOccurrenceIndex);
        Assert.AreEqual("provider", first.Call.AdditionalProperties!["source"]);
        await Assert.ThrowsAsync<JournaledTurnIncompleteException>(() => turn.CommitAsync());
        Assert.AreEqual(ExecutionTurnStatus.Active, turn.Status, "Rejected incomplete commit is recoverable.");
        await turn.InvokeToolAsync(first);
        await turn.InvokeToolAsync(first); // Deliberate submission is a new attempt, never deduplicated.
        await turn.InvokeToolAsync(second);
        Assert.HasCount(0, turn.PendingToolCalls);
        await Assert.ThrowsAsync<JournaledTurnIncompleteException>(() => turn.CommitAsync());
        if (streamFinal)
        {
            if (!streamCalls)
            {
                client.Streams.Dequeue();
            }

            await Consume(turn.GenerateStreamingResponseAsync());
        }
        else
        {
            if (streamCalls)
            {
                client.Responses.Dequeue();
            }

            await turn.GenerateResponseAsync();
        }

        Assert.AreEqual(1, shape.Calls);
        Assert.AreEqual("shaped", client.Requests[0][0].Text);
        Assert.AreEqual("question", client.Requests[0][1].Text);
        CollectionAssert.AreEqual(new[] { "shaped", "question", "", "", "", "" }, client.Requests[1].Select(m => m.Text).ToArray());
        ConversationTurnCommitResult result = await turn.CommitAsync();
        Assert.AreEqual(turn.TurnId, result.TurnId);
        Assert.HasCount(0, result.Diagnostics);
        Assert.HasCount(2, result.Responses);
        Assert.AreSame(result, await turn.CommitAsync());
        await turn.DisposeAsync();
        await turn.DisposeAsync();
        Assert.AreSame(result, await turn.CommitAsync());
        Assert.AreEqual(ExecutionTurnStatus.Completed, turn.Status);
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ConversationData history = (await reopened.GetConversationAsync(turn.ConversationId))!;
        Assert.HasCount(create ? 6 : 7, history.Messages);
        Assert.AreEqual(create ? "/manual/nested" : "/", history.Path);
        CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Tool, ChatRole.Tool, ChatRole.Assistant },
            history.Messages.Skip(create ? 0 : 1).Select(m => m.Role).ToArray());
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Completed, review.Status);
        Assert.HasCount(3, review.Attempts.Select(a => a.AttemptId).Distinct().ToArray());
        Assert.IsTrue(review.Attempts.All(a => a.CallId == "reused" && a.Observation == ToolObservation.Returned && a.ModelRequestIndex == 0));
        Assert.AreEqual("original", ((JsonElement)review.Attempts[0].Arguments!["structured"]!).GetProperty("value").GetString());
        CollectionAssert.AreEqual(history.Messages.Skip(create ? 0 : 1).Select(m => m.MessageId).ToArray(),
            review.Snapshots[^1].Messages.Select(m => m.MessageId).ToArray());
        IReadOnlyList<UsageRecord> usage = await reopened.GetUsageAsync(new UsageQuery { ConversationId = turn.ConversationId });
        Assert.HasCount(2, usage);
        Assert.IsTrue(usage.All(u => u.TurnId == turn.TurnId && history.Messages.Any(m => m.MessageId == u.MessageId!.Value.ToString())));
        Assert.AreEqual(3, invoked);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task MixedRequests_SnapshotOriginatingRegistrationsAndPreserveRequestIndices()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using ServiceProvider provider = this.Provider(store);
        ManualClient client = new();
        client.Responses.Enqueue(Calls());
        client.Responses.Enqueue(Build.AssistantResponse("finished"));
        client.Streams.Enqueue(() => Updates(new ChatResponseUpdate(ChatRole.Assistant, Calls().Messages[0].Contents)));
        List<string> invoked = [];
        ChatOptions defaults = Options(_ =>
        {
            invoked.Add("default");
            return ValueTask.FromResult<object?>("default");
        });
        ChatOptions alternate = Options(_ =>
        {
            invoked.Add("alternate");
            return ValueTask.FromResult<object?>("alternate");
        });
        defaults.AdditionalProperties = new AdditionalPropertiesDictionary { ["setting"] = "original" };
        defaults.StopSequences = ["stop"];
        await using IConversationTurn turn = await provider.GetRequiredService<IConversationService>()
            .BeginTurnAsync(new ConversationTurnRequest(null, Build.User("question"), defaults), client);
        defaults.Tools!.Clear();
        defaults.StopSequences.Clear();
        defaults.AdditionalProperties["setting"] = "changed";
        client.MutateOptions = o => o?.Tools?.Clear(); // Provider mutation cannot change the retained registration.
        await turn.GenerateResponseAsync();
        ToolCallReference first = turn.PendingToolCalls.Single();
        await turn.InvokeToolAsync(first);
        await Consume(turn.GenerateStreamingResponseAsync(alternate));
        alternate.Tools!.Clear();
        ToolCallReference second = turn.PendingToolCalls.Single();
        Assert.AreEqual(1, second.ModelRequestIndex);
        await turn.InvokeToolAsync(second);
        await turn.InvokeToolAsync(second, Options(_ =>
        {
            invoked.Add("override");
            return ValueTask.FromResult<object?>("override");
        }));
        await turn.GenerateResponseAsync();
        await turn.CommitAsync();
        CollectionAssert.AreEqual(new[] { "default", "alternate", "override" }, invoked);
        Assert.AreEqual("original", client.Options[0]!.AdditionalProperties!["setting"]);
        CollectionAssert.AreEqual(new[] { "stop" }, client.Options[0]!.StopSequences!.ToArray());
        CollectionAssert.AreEqual(new[] { 1, 3, 6 }, client.Requests.Select(r => r.Count).ToArray());
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(turn.TurnId))!;
        CollectionAssert.AreEqual(new[] { 0, 1, 1 }, review.Attempts.Select(a => a.ModelRequestIndex).ToArray());
        Assert.HasCount(3, await store.GetUsageAsync(new UsageQuery()));
    }

    [TestMethod]
    [DataRow("throw", false)]
    [DataRow("cancel", false)]
    [DataRow("early", false)]
    [DataRow("explicit_dispose", false)]
    [DataRow("dispose_failure", false)]
    [DataRow("aggregation", false)]
    [DataRow("setup", false)]
    [DataRow("throw", true)]
    [DataRow("cancel", true)]
    [DataRow("early", true)]
    [DataRow("explicit_dispose", true)]
    [DataRow("dispose_failure", true)]
    [DataRow("aggregation", true)]
    [DataRow("setup", true)]
    public async Task UnsuccessfulCollectionOrContinuation_RetainsEvidenceWithoutHistory(string failure, bool earlierTool)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation baseline = this.NewConversation(messages: [Build.User("baseline")]);
        await store.CreateAsync(baseline);
        JournalConversationFaultStore faults = new(store);
        await using ServiceProvider provider = this.Provider(faults);
        ManualClient client = new();
        client.Responses.Enqueue(Calls());
        using CancellationTokenSource cancellation = new();
        int invoked = 0;
        await using IConversationTurn turn = await provider.GetRequiredService<IConversationService>().BeginTurnAsync(
            new ConversationTurnRequest(baseline.Id, Build.User("uncommittedneedle"), Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("observed");
            })), client);
        if (earlierTool)
        {
            await turn.GenerateResponseAsync();
            await turn.InvokeToolAsync(turn.PendingToolCalls.Single());
        }

        async IAsyncEnumerable<ChatResponseUpdate> FailingStream()
        {
            try
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new TextContent("partial"), new TextReasoningContent("thinking"),
                    Calls().Messages[0].Contents[0]
                ]) { MessageId = "partial" };
                await Task.Yield();
                if (failure == "throw")
                {
                    throw new IOException("provider failed");
                }

                if (failure == "cancel")
                {
                    cancellation.Cancel();
                }

                if (failure == "aggregation")
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [null!]);
                }
            }
            finally
            {
                if (failure == "dispose_failure")
                {
                    throw new IOException("dispose failed");
                }
            }
        }

        client.Streams.Enqueue(failure == "setup" ? () => throw new IOException("setup failed") : FailingStream);

        async Task Run()
        {
            if (failure == "explicit_dispose")
            {
                IAsyncEnumerator<ChatResponseUpdate> enumerator = turn.GenerateStreamingResponseAsync().GetAsyncEnumerator();
                Assert.IsTrue(await enumerator.MoveNextAsync());
                await enumerator.DisposeAsync();
                await enumerator.DisposeAsync();
            }
            else
            {
                await foreach (ChatResponseUpdate _ in turn.GenerateStreamingResponseAsync(cancellationToken: cancellation.Token))
                {
                    if (failure == "early")
                    {
                        break;
                    }
                }
            }
        }

        if (failure is "early" or "explicit_dispose")
        {
            await Run();
        }
        else
        {
            await Assert.ThrowsAsync<Exception>(Run);
        }

        Assert.AreEqual(earlierTool ? 1 : 0, invoked);
        Assert.HasCount(0, turn.PendingToolCalls);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, turn.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.GenerateResponseAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.CommitAsync());
        await turn.DisposeAsync();
        Assert.AreEqual(1, faults.Ledger.InterruptCalls);
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.TurnId))!;
        Assert.AreEqual(failure == "cancel" ? TurnInterruptionReason.RequestCancellation
            : failure is "early" or "explicit_dispose" ? TurnInterruptionReason.StreamDisposed : TurnInterruptionReason.StreamFailure, review.InterruptionReason);
        Assert.IsFalse(review.Snapshots[^1].StreamCompleted);
        Assert.AreEqual(earlierTool ? 1 : 0, review.Snapshots[^1].ActiveModelRequestIndex);
        if (failure == "aggregation")
        {
            Assert.HasCount(1, review.Snapshots[^1].CaptureErrors);
        }
        else if (failure != "setup")
        {
            Assert.AreEqual("partial", review.Snapshots[^1].PartialUpdates[0].Text);
            Assert.AreEqual("thinking", review.Snapshots[^1].PartialUpdates[0].Contents.OfType<TextReasoningContent>().Single().Text);
            Assert.AreEqual("reused", review.Snapshots[^1].PartialUpdates[0].Contents.OfType<FunctionCallContent>().Single().CallId);
        }

        Assert.HasCount(earlierTool ? 1 : 0, review.Attempts);
        if (earlierTool)
        {
            Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
            Assert.AreEqual("observed", ((JsonElement)review.Attempts.Single().Result!).GetString());
            Assert.HasCount(3, review.Snapshots.Last(s => s.Messages.Count > 0).Messages);
        }

        Assert.HasCount(1, (await reopened.GetConversationAsync(baseline.Id))!.Messages);
        Assert.HasCount(0, await reopened.SearchAsync("uncommittedneedle", new ConversationQuery()));
        Assert.HasCount(0, await reopened.GetUsageAsync(new UsageQuery()));
    }

    [TestMethod]
    public async Task ActiveStream_RejectsInvocationCommitAndConcurrentLifecycleWithoutDispatch()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using ServiceProvider provider = this.Provider(store);
        ManualClient client = new();
        client.Responses.Enqueue(Calls());
        client.Streams.Enqueue(() => Updates(new ChatResponseUpdate(ChatRole.Assistant, "final")));
        int invoked = 0;
        await using IConversationTurn turn = await provider.GetRequiredService<IConversationService>().BeginTurnAsync(
            new ConversationTurnRequest(null, Build.User("question"), Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("value");
            })), client);
        await turn.GenerateResponseAsync();
        ToolCallReference call = turn.PendingToolCalls.Single();
        await turn.InvokeToolAsync(call);
        await using IAsyncEnumerator<ChatResponseUpdate> enumerator = turn.GenerateStreamingResponseAsync().GetAsyncEnumerator();
        Assert.IsTrue(await enumerator.MoveNextAsync());
        await Assert.ThrowsAsync<JournaledTurnIncompleteException>(() => turn.CommitAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.InvokeToolAsync(call));
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.AbortAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.DisposeAsync().AsTask());
        Assert.IsNull(await store.GetConversationAsync(turn.ConversationId));
        Assert.AreEqual(1, invoked);
        Assert.IsFalse(await enumerator.MoveNextAsync());
        await turn.CommitAsync();
        Assert.HasCount(4, (await store.GetConversationAsync(turn.ConversationId))!.Messages);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AbandonedOrAbortedNewTurn_IsDiscoverableWithoutOrdinaryConversation(bool abort)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        await using ServiceProvider provider = this.Provider(store);
        ManualClient client = new();
        client.Responses.Enqueue(Calls());
        IConversationTurn turn = await provider.GetRequiredService<IConversationService>().BeginTurnAsync(new ConversationTurnRequest(null, Build.User("question")), client);
        await turn.GenerateResponseAsync();
        if (abort)
        {
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();
            await turn.AbortAsync(cancellationToken: cancellation.Token);
        }

        await turn.DisposeAsync();
        await turn.DisposeAsync();
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        Assert.IsNull(await reopened.GetConversationAsync(turn.ConversationId));
        ExecutionReviewRecord review = (await reopened.Journal.QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: turn.ConversationId))).Records.Single();
        Assert.AreEqual(turn.TurnId, review.TurnId);
        Assert.AreEqual(abort ? TurnInterruptionReason.ExplicitAbort : TurnInterruptionReason.Abandoned, review.InterruptionReason);
        Assert.HasCount(2, review.Snapshots);
        Assert.HasCount(2, review.Snapshots[^1].Messages);
        Assert.HasCount(0, review.Attempts);
    }

    [TestMethod]
    [DataRow("checkpoint")]
    [DataRow("outcome")]
    [DataRow("tool_cancel")]
    [DataRow("late_return")]
    [DataRow("before_dispatch")]
    public async Task ExecutionInterruption_StopsLaterWorkAndRetainsDurableObservation(string failure)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        JournalConversationFaultStore faults = new(store);
        if (failure == "checkpoint")
        {
            faults.Ledger.CheckpointError = new IOException("checkpoint failed");
        }

        if (failure == "outcome")
        {
            faults.Ledger.OutcomeError = new IOException("outcome failed");
        }

        await using ServiceProvider provider = this.Provider(faults);
        ManualClient client = new();
        client.Responses.Enqueue(Calls(2));
        using CancellationTokenSource cancellation = new();
        int invoked = 0;
        await using IConversationTurn turn = await provider.GetRequiredService<IConversationService>().BeginTurnAsync(
            new ConversationTurnRequest(null, Build.User("question"), Options(_ =>
            {
                invoked++;
                if (failure == "tool_cancel")
                {
                    throw new OperationCanceledException("tool cancelled");
                }

                if (failure == "late_return")
                {
                    cancellation.Cancel();
                }

                return ValueTask.FromResult<object?>("observed");
            })), client);
        await turn.GenerateResponseAsync();
        ToolCallReference call = turn.PendingToolCalls[0];
        if (failure == "before_dispatch")
        {
            cancellation.Cancel();
        }

        Exception error = await Assert.ThrowsAsync<Exception>(() => turn.InvokeToolAsync(call, cancellationToken: cancellation.Token));
        Assert.IsInstanceOfType(error, failure is "checkpoint" or "outcome" ? typeof(ToolExecutionJournalException) : typeof(OperationCanceledException));
        Assert.AreEqual(failure is "checkpoint" or "before_dispatch" ? 0 : 1, invoked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.InvokeToolAsync(call));
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.GenerateResponseAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => turn.CommitAsync());
        await turn.DisposeAsync();
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.IsNull(await reopened.GetConversationAsync(turn.ConversationId));
        Assert.HasCount(0, await reopened.GetUsageAsync(new UsageQuery()));
        if (failure == "checkpoint")
        {
            Assert.HasCount(0, review.Attempts);
        }
        else
        {
            Assert.AreEqual(failure switch
            {
                "outcome" => ToolObservation.OutcomeUnknown,
                "tool_cancel" => ToolObservation.Cancelled,
                "before_dispatch" => ToolObservation.NotInvoked,
                _ => ToolObservation.Returned
            }, review.Attempts.Single().Observation);
            if (failure == "late_return")
            {
                Assert.AreEqual("observed", ((JsonElement)review.Attempts.Single().Result!).GetString());
            }
        }
    }

    [TestMethod]
    public async Task Invocation_IsSerialAndWaitsForDurableOutcomeBeforeNextCall()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using ServiceProvider provider = this.Provider(store);
        ManualClient client = new();
        client.Responses.Enqueue(Calls(2));
        client.Responses.Enqueue(Build.AssistantResponse("finished"));
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invoked = 0;
        await using IConversationTurn turn = await provider.GetRequiredService<IConversationService>().BeginTurnAsync(
            new ConversationTurnRequest(null, Build.User("question"), Options(async _ =>
            {
                if (++invoked == 1)
                {
                    entered.SetResult();
                    await release.Task;
                }
                else
                {
                    ExecutionReviewRecord active = (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Active))).Records.Single();
                    Assert.AreEqual(ToolObservation.Returned, active.Attempts[0].Observation);
                    Assert.AreEqual(ToolObservation.OutcomeUnknown, active.Attempts[1].Observation);
                }

                return "value";
            })), client);
        await turn.GenerateResponseAsync();
        ToolCallReference first = turn.PendingToolCalls[0];
        ToolCallReference second = turn.PendingToolCalls[1];
        Task<FunctionResultContent> invocation = turn.InvokeToolAsync(first);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => turn.InvokeToolAsync(second));
            await Assert.ThrowsAsync<InvalidOperationException>(() => turn.DisposeAsync().AsTask());
            Assert.AreEqual(1, invoked);
        }
        finally
        {
            release.SetResult();
        }

        await invocation;
        await turn.InvokeToolAsync(second);
        await turn.GenerateResponseAsync();
        await turn.CommitAsync();
        Assert.AreEqual(2, invoked);
    }

    [TestMethod]
    [DataRow("acknowledgement")]
    [DataRow("usage")]
    [DataRow("commit")]
    [DataRow("ambiguous")]
    public async Task CommitFaults_ReuseAtomicReconciliationWithoutRepeatingHistoryUsageOrTools(string failure)
    {
        using ConversationTelemetryListener telemetry = new();
        using SqliteConversationStore store = await this.CreateStoreAsync();
        JournalConversationFaultStore faults = new(store);
        if (failure is "acknowledgement" or "ambiguous")
        {
            faults.AfterCommit = new IOException("acknowledgement lost");
        }

        if (failure == "usage")
        {
            faults.UsageError = new IOException("usage failed");
        }

        if (failure == "commit")
        {
            faults.BeforeCommit = new IOException("commit failed");
        }

        if (failure == "ambiguous")
        {
            faults.Ledger.ReadError = new IOException("review failed");
        }

        await using ServiceProvider provider = this.Provider(faults);
        ManualClient client = new();
        client.Responses.Enqueue(Calls());
        client.Responses.Enqueue(Build.AssistantResponse("finished"));
        int invoked = 0;
        await using IConversationTurn turn = await provider.GetRequiredService<IConversationService>().BeginTurnAsync(
            new ConversationTurnRequest(null, Build.User("question"), Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("value");
            })), client);
        await turn.GenerateResponseAsync();
        await turn.InvokeToolAsync(turn.PendingToolCalls.Single());
        await turn.GenerateResponseAsync();
        Assert.IsEmpty(telemetry.Turns);
        Assert.IsEmpty(telemetry.CompletedTurns);
        if (failure is "commit" or "ambiguous")
        {
            await Assert.ThrowsAsync<Exception>(() => turn.CommitAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => turn.CommitAsync());
        }
        else
        {
            ConversationTurnCommitResult result = await turn.CommitAsync();
            Assert.HasCount(1, result.Diagnostics);
            Assert.AreEqual(failure == "usage" ? "usage" : "commit acknowledgement", result.Diagnostics[0].Stage);
            Assert.AreSame(result, await turn.CommitAsync());
            Assert.AreEqual(ExecutionTurnStatus.Completed, turn.Status);
        }

        await turn.DisposeAsync();
        Assert.AreEqual(1, invoked);
        Assert.AreEqual(1, faults.CommitCalls);
        Assert.AreEqual(failure == "commit" ? 1 : 0, faults.Ledger.InterruptCalls);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(turn.TurnId))!;
        Assert.AreEqual(failure == "commit" ? ExecutionTurnStatus.Interrupted : ExecutionTurnStatus.Completed, review.Status);
        Assert.AreEqual(failure == "commit" ? 0 : 4, (await store.GetConversationAsync(turn.ConversationId))?.Messages.Count ?? 0);
        Assert.AreEqual(failure is "commit" or "ambiguous" ? 0 : failure == "usage" ? 1 : 2, (await store.GetUsageAsync(new UsageQuery())).Count);
        bool confirmed = failure is "acknowledgement" or "usage";
        CollectionAssert.AreEqual(confirmed ? new long[] { 1 } : Array.Empty<long>(), telemetry.CompletedTurns);
        CollectionAssert.AreEqual(confirmed ? new long[] { 2 } : Array.Empty<long>(), telemetry.ModelCalls);
        Activity commit = telemetry.Turns.Single();
        Assert.AreEqual("Conversation.Turn.Commit", commit.OperationName);
        Assert.AreEqual(turn.TurnId, commit.GetTagItem(Telemetry.TagTurnId));
        Assert.AreEqual(confirmed ? "post_commit_error" : "failed", commit.GetTagItem("turn.outcome"));
        Assert.AreEqual(ActivityStatusCode.Error, commit.Status);
    }

    [TestMethod]
    [DataRow("path")]
    [DataRow("message")]
    [DataRow("client")]
    [DataRow("missing")]
    [DataRow("options")]
    [DataRow("backend")]
    public async Task BeginValidation_RejectsBeforeModelWorkAndJournalAllocation(string invalid)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        using SqliteConversationStore other = await this.CreateStoreAsync();
        await using ServiceProvider provider = this.Provider(store, journal: invalid == "backend" ? other.Journal : null,
            options: invalid == "options" ? new ToolExecutionJournalOptions { CleanupTimeout = TimeSpan.Zero } : null);
        ManualClient client = new();
        ConversationTurnRequest request = new(invalid is "path" or "missing" ? Guid.NewGuid() : null,
            invalid == "message" ? null! : Build.User("question"), Path: invalid == "path" ? "/move" : "/");
        await Assert.ThrowsAsync<Exception>(() => provider.GetRequiredService<IConversationService>()
            .BeginTurnAsync(request, invalid == "client" ? null! : client));
        Assert.HasCount(0, client.Requests);
        Assert.HasCount(0, (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyStreaming_StaysManualAndSavesOnlyItsSuccessfulRequest(bool enabled)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation baseline = this.NewConversation();
        await store.CreateAsync(baseline);
        await using ServiceProvider provider = this.Provider(store, options: new ToolExecutionJournalOptions { Enabled = enabled });
        ManualClient client = new();
        client.Streams.Enqueue(() => Updates(new ChatResponseUpdate(ChatRole.Assistant, Calls().Messages[0].Contents)));
        client.Streams.Enqueue(() => Updates(new ChatResponseUpdate(ChatRole.Assistant, "abandoned")));
        int invoked = 0;
        IConversationService service = provider.GetRequiredService<IConversationService>();
        await Consume(service.CompleteStreamingAsync(baseline.Id, client, Build.User("question"),
            Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("value");
            })));
        await foreach (ChatResponseUpdate _ in service.CompleteStreamingAsync(baseline.Id, client, Build.User("discarded")))
        {
            break;
        }

        Assert.AreEqual(0, invoked);
        Assert.HasCount(2, (await store.GetConversationAsync(baseline.Id))!.Messages);
        Assert.HasCount(1, await store.GetUsageAsync(new UsageQuery()));
        Assert.HasCount(0, (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
    }

    private static ChatResponse Calls(int count = 1) => new(new ChatMessage(ChatRole.Assistant,
        Enumerable.Range(0, count).Select(n => (AIContent)new FunctionCallContent("reused", "echo",
                new Dictionary<string, object?> { ["n"] = n, ["structured"] = new { value = "original" } })
            { AdditionalProperties = new AdditionalPropertiesDictionary { ["source"] = "provider" } }).ToList()));

    private static ChatOptions Options(Func<CancellationToken, ValueTask<object?>> invoke)
        => new() { Tools = [new JournalConversationFunction(invoke)] };

    private static async Task Consume(IAsyncEnumerable<ChatResponseUpdate> stream)
    {
        await foreach (ChatResponseUpdate _ in stream)
        {
        }
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> Updates(params ChatResponseUpdate[] updates)
    {
        foreach (ChatResponseUpdate update in updates)
        {
            yield return update;
        }

        await Task.CompletedTask;
    }

    private ServiceProvider Provider(IConversationStore store, IChatContextBuilder? builder = null,
        ToolExecutionJournal? journal = null, ToolExecutionJournalOptions? options = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(this.Time);
        services.AddSingleton(store);

        // Explicit manual turns work even when automatic journaling is disabled.
        services.AddSingleton(options ?? new ToolExecutionJournalOptions { OwnerId = "manual-owner" });
        if (builder is not null)
        {
            services.AddSingleton(builder);
        }

        if (journal is not null)
        {
            services.AddSingleton(journal);
        }

        services.AddConversations();
        return services.BuildServiceProvider();
    }

    private sealed class ShapeProbe : IChatContextBuilder
    {
        public int Calls { get; private set; }

        public ValueTask<IReadOnlyList<ChatMessage>> BuildAsync(IReadOnlyList<ChatMessage> messages,
            ContextProcessingContext context, CancellationToken cancellationToken = default)
        {
            this.Calls++;
            return ValueTask.FromResult<IReadOnlyList<ChatMessage>>([Build.User("shaped")]);
        }
    }

    private sealed class ManualClient : IChatClient
    {
        public Queue<ChatResponse> Responses { get; } = [];
        public Queue<Func<IAsyncEnumerable<ChatResponseUpdate>>> Streams { get; } = [];
        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];
        public List<ChatOptions?> Options { get; } = [];
        public Action<ChatOptions?>? MutateOptions { get; set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            this.Record(messages, options);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(this.Responses.Dequeue());
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            this.Record(messages, options);
            return this.Streams.Dequeue()();
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
            => serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("manual", defaultModelId: "model") : null;

        public void Dispose()
        {
        }

        private void Record(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            this.Requests.Add(messages.ToArray());
            this.Options.Add(ToolRequestOptions.Snapshot(options));
            this.MutateOptions?.Invoke(options);
        }
    }
}
