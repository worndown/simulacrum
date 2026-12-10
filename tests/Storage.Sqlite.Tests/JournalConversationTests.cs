using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite.Entities;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalConversationTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReturnedToolThenModelFailureOrCancellation_LeavesOnlyBaselineHistory(bool cancel)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation baseline = this.NewConversation(messages: [Build.User("baseline")]);
        await store.CreateAsync(baseline);
        await using ServiceProvider provider = this.Provider(store);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        using CancellationTokenSource cancellation = new();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls());
        int invoked = 0;
        ChatOptions options = Options(_ =>
        {
            invoked++;
            return ValueTask.FromResult<object?>("observed");
        });
        client.BeforeResponse = () =>
        {
            if (client.Calls.Count == 2 && cancel)
            {
                cancellation.Cancel();
            }

            return Task.CompletedTask;
        };
        Exception? error = await Capture(() => service.CompleteAsync(baseline.Id, client, Build.User("uncommittedneedle"), options, cancellation.Token));
        Assert.IsInstanceOfType(error, cancel ? typeof(OperationCanceledException) : typeof(InvalidOperationException));
        Assert.AreEqual(1, invoked);
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = await Review(reopened, baseline.Id);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual(cancel ? TurnInterruptionReason.RequestCancellation : TurnInterruptionReason.ModelFailure, review.InterruptionReason);
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.AreEqual("observed", ((JsonElement)review.Attempts.Single().Result!).GetString());
        Assert.HasCount(3, review.Snapshots[^1].Messages);
        Assert.HasCount(1, (await reopened.GetConversationAsync(baseline.Id))!.Messages);
        Assert.HasCount(0, await reopened.SearchAsync("uncommittedneedle", new ConversationQuery()));
        Assert.HasCount(0, await reopened.GetUsageAsync(new UsageQuery()));
    }

    [TestMethod]
    public async Task SuccessfulExchange_CommitsOrderedMessagesAndUsageWithOneShapedBaseline()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation baseline = this.NewConversation(messages: [Build.User("baseline")]);
        await store.CreateAsync(baseline);
        ShapeProbe shape = new();
        await using ServiceProvider provider = this.Provider(store, builder: shape);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        int invoked = 0;
        FakeChatClient client = new FakeChatClient().RespondWith(Calls(2)).RespondWith(Build.AssistantResponse("finished"));
        ChatOptions options = Options(async _ =>
        {
            invoked++;
            using SqliteConversationStore reader = await this.CreateStoreAsync(path);
            ExecutionReviewRecord active = await Review(reader, baseline.Id);
            Assert.AreEqual(ToolObservation.OutcomeUnknown, active.Attempts[^1].Observation);
            Assert.HasCount(1, (await reader.GetConversationAsync(baseline.Id))!.Messages);
            return "value";
        });
        IReadOnlyList<ChatResponse> responses = await service.CompleteAsync(baseline.Id, client, Build.User("question"), options);
        Assert.AreEqual(2, invoked);
        Assert.AreEqual(1, shape.Calls);
        Assert.HasCount(1, shape.History!);
        Assert.AreSame(options, shape.Context!.Options);
        Assert.IsNotNull(shape.Context.ClientMetadata);
        Assert.AreEqual("shaped", client.Calls[0][0].Text);
        Assert.AreEqual("question", client.Calls[0][1].Text);
        Assert.HasCount(5, client.Calls[1]);
        ConversationData history = (await store.GetConversationAsync(baseline.Id))!;
        CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Tool, ChatRole.Assistant }, history.Messages.Select(m => m.Role).ToArray());
        ExecutionReviewRecord review = await Review(store, baseline.Id, ExecutionTurnStatus.Completed);
        Assert.AreEqual("application", review.OwnerId);
        Assert.HasCount(2, review.Attempts.Select(a => a.AttemptId).Distinct().ToArray());
        Assert.IsTrue(review.Attempts.All(a => a.Observation == ToolObservation.Returned && a.CallId == "reused"));
        CollectionAssert.AreEqual(history.Messages.Skip(1).Select(m => m.MessageId).ToArray(), review.Snapshots[^1].Messages.Select(m => m.MessageId).ToArray());
        CollectionAssert.AreEqual(history.Messages.Where(m => m.Role == ChatRole.Assistant).Select(m => m.MessageId).ToArray(), responses.SelectMany(r => r.Messages).Select(m => m.MessageId).ToArray());
        IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(new UsageQuery { ConversationId = baseline.Id });
        Assert.HasCount(2, usage);
        Assert.IsTrue(usage.All(u => u.TurnId == review.TurnId && history.Messages.Any(m => m.MessageId == u.MessageId!.Value.ToString())));
        Assert.HasCount(1, await store.SearchAsync("finished", new ConversationQuery()));
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task ToolChangesStateThenThrows_DurableErrorReachesContinuation()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using ServiceProvider provider = this.Provider(store);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        int effects = 0;
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("handled"));
        client.BeforeResponse = async () =>
        {
            if (client.Calls.Count != 2)
            {
                return;
            }

            ExecutionReviewRecord review = await Review(store);
            Assert.AreEqual(ToolObservation.Threw, review.Attempts.Single().Observation);
            FunctionResultContent error = client.Calls[^1][^1].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual("reused", error.CallId);
            Assert.AreEqual("changed then threw", error.Result);
            Assert.IsNotNull(error.Exception);
        };
        Guid id = await service.CreateConversationAsync(client, Build.User("question"), Options(_ =>
        {
            effects++;
            throw new InvalidOperationException("changed then threw");
        }));
        Assert.AreEqual(1, effects);
        Assert.HasCount(4, (await store.GetConversationAsync(id))!.Messages);
        Assert.AreEqual(ToolObservation.Threw, (await Review(store, id, ExecutionTurnStatus.Completed)).Attempts.Single().Observation);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task JournalWriteFailure_BlocksEntryOrLaterCallsAndAllHistory(bool outcome)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        JournalConversationFaultStore faults = new(store);
        if (outcome)
        {
            faults.Ledger.OutcomeError = new IOException("outcome failed");
        }
        else
        {
            faults.Ledger.CheckpointError = new IOException("checkpoint failed");
        }

        await using ServiceProvider provider = this.Provider(faults);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        int invoked = 0;
        FakeChatClient client = new FakeChatClient().RespondWith(Calls(2)).RespondWith(Build.AssistantResponse("unused"));
        await Assert.ThrowsAsync<ToolExecutionJournalException>(() => service.CreateConversationAsync(client, Build.User("question"),
            Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("value");
            })));
        Assert.AreEqual(outcome ? 1 : 0, invoked);
        Assert.HasCount(1, client.Calls);
        Assert.AreEqual(0, faults.CommitCalls);
        Assert.HasCount(0, await store.GetConversationsAsync(new ConversationQuery()));
        ExecutionReviewRecord review = await Review(store);
        Assert.AreEqual(TurnInterruptionReason.JournalFailure, review.InterruptionReason);
        Assert.HasCount(outcome ? 1 : 0, review.Attempts);
        if (outcome)
        {
            Assert.AreEqual(ToolObservation.OutcomeUnknown, review.Attempts.Single().Observation);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RoundtripExhaustion_EnabledRejectsHistory_DisabledKeepsLegacyResponse(bool enabled)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation baseline = this.NewConversation();
        await store.CreateAsync(baseline);
        await using ServiceProvider provider = this.Provider(store, enabled);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new();
        for (int i = 0; i < 11; i++)
        {
            client.RespondWith(Calls());
        }

        int invoked = 0;
        ChatOptions options = Options(_ =>
        {
            invoked++;
            return ValueTask.FromResult<object?>("value");
        });
        if (enabled)
        {
            JournaledTurnIncompleteException error = await Assert.ThrowsAsync<JournaledTurnIncompleteException>(() => service.CompleteAsync(baseline.Id, client, Build.User("question"), options));
            Assert.HasCount(11, error.Responses);
            ExecutionReviewRecord review = await Review(store, baseline.Id);
            Assert.AreEqual(error.TurnId, review.TurnId);
            Assert.AreEqual(TurnInterruptionReason.RoundtripLimit, review.InterruptionReason);
            Assert.HasCount(10, review.Attempts);
        }
        else
        {
            Assert.HasCount(11, await service.CompleteAsync(baseline.Id, client, Build.User("question"), options));
            Assert.HasCount(0, (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
        }

        Assert.AreEqual(10, invoked);
        Assert.HasCount(enabled ? 0 : 22, (await store.GetConversationAsync(baseline.Id))!.Messages);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task FailureAfterActualHistoryWritesBeforeCommit_RollsBackHistoryJournalAndNewFolders(bool create, bool cancel)
    {
        string path = this.NewDbPath();
        using CancellationTokenSource cancellation = new();
        CompletionWriteFault fault = new(cancel ? cancellation : null);
        using SqliteConversationStore store = await StoreTransactionTestSupport.CreateAsync(path, this.Time, fault);
        Conversation baseline = this.NewConversation(messages: [Build.User("baseline")]);
        if (!create)
        {
            await store.CreateAsync(baseline);
        }

        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path, includeJournal: false);
        await using ServiceProvider provider = this.Provider(store);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
        int invoked = 0;
        ChatOptions options = Options(_ =>
        {
            invoked++;
            return ValueTask.FromResult<object?>("value");
        });
        Exception? error = await Capture(() => create
            ? service.CreateConversationAsync(client, Build.User("question"), options, "/new/ancestors", cancellation.Token)
            : service.CompleteAsync(baseline.Id, client, Build.User("question"), options, cancellation.Token));
        Assert.IsInstanceOfType(error, cancel ? typeof(OperationCanceledException) : typeof(DbUpdateException));
        Assert.IsTrue(fault.Fired);
        Assert.AreEqual(1, invoked);
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path, includeJournal: false);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], table);
        }

        ExecutionReviewRecord review = await Review(reopened);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual(TurnInterruptionReason.CommitFailure, review.InterruptionReason);
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.IsNull(review.CompletedAt);
        if (create)
        {
            Assert.IsNull(await reopened.GetConversationAsync(review.ConversationId!.Value));
        }

        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CommitAcknowledgementLost_ReconcilesReadOnlyAndReportsCommitted(bool create)
    {
        using ConversationTelemetryListener telemetry = new();
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation baseline = this.NewConversation();
        if (!create)
        {
            await store.CreateAsync(baseline);
        }

        IOException acknowledgement = new("acknowledgement lost");
        JournalConversationFaultStore faults = new(store) { AfterCommit = acknowledgement };
        await using ServiceProvider provider = this.Provider(faults);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
        int invoked = 0;
        ChatOptions options = Options(_ =>
        {
            invoked++;
            return ValueTask.FromResult<object?>("value");
        });
        JournaledConversationPostCommitException error = await Assert.ThrowsAsync<JournaledConversationPostCommitException>(() => create
            ? service.CreateConversationAsync(client, Build.User("question"), options)
            : service.CompleteAsync(baseline.Id, client, Build.User("question"), options));
        Assert.IsTrue(error.HistoryCommitted);
        Assert.AreSame(acknowledgement, error.InnerException);
        Assert.AreEqual(1, invoked);
        Assert.AreEqual(1, faults.CommitCalls);
        Assert.AreEqual(0, faults.Ledger.InterruptCalls);
        Assert.HasCount(4, (await store.GetConversationAsync(error.ConversationId))!.Messages);
        Assert.AreEqual(ExecutionTurnStatus.Completed, (await store.Journal.GetReviewAsync(error.TurnId))!.Status);
        Assert.HasCount(2, error.Responses);
        Assert.HasCount(2, await store.GetUsageAsync(new UsageQuery { ConversationId = error.ConversationId }));
        AssertCommittedTurnTelemetry(telemetry, error.TurnId);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CommitAndReconciliationFail_ReportsAmbiguityWithoutCleanupOrRetry(bool durable)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        JournalConversationFaultStore faults = new(store);
        if (durable)
        {
            faults.AfterCommit = new IOException("acknowledgement lost");
        }
        else
        {
            faults.BeforeCommit = new IOException("commit unavailable");
        }

        faults.Ledger.ReadError = new IOException("review unavailable");
        await using ServiceProvider provider = this.Provider(faults);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
        int invoked = 0;
        JournaledConversationCommitException error = await Assert.ThrowsAsync<JournaledConversationCommitException>(() => service.CreateConversationAsync(client, Build.User("question"),
            Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("value");
            })));
        Assert.IsTrue(error.CommitMayHaveSucceeded);
        Assert.AreEqual(1, invoked);
        Assert.AreEqual(1, faults.CommitCalls);
        Assert.AreEqual(0, faults.Ledger.InterruptCalls);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(error.TurnId))!;
        Assert.AreEqual(durable ? ExecutionTurnStatus.Completed : ExecutionTurnStatus.Active, review.Status);
        Assert.AreEqual(durable, await store.GetConversationAsync(error.ConversationId) is not null);
    }

    [TestMethod]
    public async Task UsageFailureAfterCommit_ReportsOriginalErrorAndRetainsPartialUsage()
    {
        using ConversationTelemetryListener telemetry = new();
        using SqliteConversationStore store = await this.CreateStoreAsync();
        IOException usageError = new("usage failed");
        JournalConversationFaultStore faults = new(store) { UsageError = usageError };
        await using ServiceProvider provider = this.Provider(faults);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
        int invoked = 0;
        JournaledConversationPostCommitException error = await Assert.ThrowsAsync<JournaledConversationPostCommitException>(() => service.CreateConversationAsync(client, Build.User("question"),
            Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("value");
            })));
        Assert.IsTrue(error.HistoryCommitted);
        Assert.AreSame(usageError, error.InnerException);
        Assert.AreEqual(1, invoked);
        Assert.AreEqual(1, faults.CommitCalls);
        Assert.AreEqual(0, faults.Ledger.InterruptCalls);
        Assert.HasCount(4, (await store.GetConversationAsync(error.ConversationId))!.Messages);
        Assert.AreEqual(ExecutionTurnStatus.Completed, (await store.Journal.GetReviewAsync(error.TurnId))!.Status);
        IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(new UsageQuery());
        Assert.AreEqual(error.TurnId, usage.Single().TurnId);
        AssertCommittedTurnTelemetry(telemetry, error.TurnId);
    }

    [TestMethod]
    public async Task CleanupConflictsWithDurableCommit_AdoptsCompletionAndNeverInterruptsIt()
    {
        using ConversationTelemetryListener telemetry = new();
        using SqliteConversationStore store = await this.CreateStoreAsync();
        IOException acknowledgement = new("acknowledgement lost");
        JournalConversationFaultStore faults = new(store) { AfterCommit = acknowledgement, StaleFirstCommitRead = true };
        await using ServiceProvider provider = this.Provider(faults);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
        JournaledConversationPostCommitException error = await Assert.ThrowsAsync<JournaledConversationPostCommitException>(() => service.CreateConversationAsync(client, Build.User("question"), Options(_ => ValueTask.FromResult<object?>("value"))));
        Assert.AreSame(acknowledgement, error.InnerException);
        Assert.IsTrue(error.HistoryCommitted);
        Assert.AreEqual(1, faults.Ledger.InterruptCalls);
        Assert.AreEqual(1, faults.CommitCalls);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(error.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Completed, review.Status);
        Assert.IsNull(review.InterruptionReason);
        Assert.HasCount(4, (await store.GetConversationAsync(error.ConversationId))!.Messages);
        AssertCommittedTurnTelemetry(telemetry, error.TurnId);
    }

    private static void AssertCommittedTurnTelemetry(ConversationTelemetryListener telemetry, Guid turnId)
    {
        CollectionAssert.AreEqual(new long[] { 1 }, telemetry.CompletedTurns);
        CollectionAssert.AreEqual(new long[] { 2 }, telemetry.ModelCalls);
        Activity turn = telemetry.Turns.Single();
        Assert.AreEqual("Conversation.Turn", turn.OperationName);
        Assert.AreEqual(turnId, turn.GetTagItem(Telemetry.TagTurnId));
        Assert.AreEqual("post_commit_error", turn.GetTagItem("turn.outcome"));
        Assert.AreEqual(ActivityStatusCode.Error, turn.Status);
        Assert.IsNull(turn.StatusDescription);
    }

    [TestMethod]
    public async Task FinalTranscriptCaptureFailure_PreservesReturnedObservationAndSavesNoHistory()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        JournalConversationFaultStore faults = new(store);
        await using ServiceProvider provider = this.Provider(faults);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        ChatResponse final = Build.AssistantResponse("finished");
        final.Messages[0].AdditionalProperties = new AdditionalPropertiesDictionary { ["poison"] = new Poison() };
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(final);
        await Assert.ThrowsAsync<ToolExecutionJournalException>(() => service.CreateConversationAsync(client, Build.User("question"), Options(_ => ValueTask.FromResult<object?>("value"))));
        Assert.AreEqual(0, faults.CommitCalls);
        Assert.HasCount(0, await store.GetConversationsAsync(new ConversationQuery()));
        ExecutionReviewRecord review = await Review(store);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual(TurnInterruptionReason.JournalFailure, review.InterruptionReason);
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.HasCount(1, review.Snapshots[^1].CaptureErrors);
    }

    [TestMethod]
    public async Task ConcurrentAutomaticAppends_OneWinsAndLoserKeepsEvidenceWithoutReplay()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation baseline = this.NewConversation();
        await store.CreateAsync(baseline);
        await using ServiceProvider provider = this.Provider(store);
        using IServiceScope firstScope = provider.CreateScope();
        using IServiceScope secondScope = provider.CreateScope();
        IConversationService first = firstScope.ServiceProvider.GetRequiredService<IConversationService>();
        IConversationService second = secondScope.ServiceProvider.GetRequiredService<IConversationService>();
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int waiting = 0, invoked = 0;

        FakeChatClient Client()
        {
            FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
            client.BeforeResponse = async () =>
            {
                if (client.Calls.Count != 2)
                {
                    return;
                }

                if (Interlocked.Increment(ref waiting) == 2)
                {
                    ready.TrySetResult();
                }

                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            };
            return client;
        }

        FakeChatClient firstClient = Client(), secondClient = Client();
        ChatOptions options = Options(_ =>
        {
            Interlocked.Increment(ref invoked);
            return ValueTask.FromResult<object?>("value");
        });
        Task<Exception?> one = Task.Run(() => Capture(() => first.CompleteAsync(baseline.Id, firstClient, Build.User("one"), options)));
        Task<Exception?> two = Task.Run(() => Capture(() => second.CompleteAsync(baseline.Id, secondClient, Build.User("two"), options)));
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.TrySetResult();
        }

        Exception?[] errors = await Task.WhenAll(one, two).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(1, errors.Count(e => e is null));
        Assert.IsInstanceOfType<ConcurrencyConflictException>(errors.Single(e => e is not null));
        Assert.AreEqual(2, invoked);
        Assert.HasCount(2, firstClient.Calls);
        Assert.HasCount(2, secondClient.Calls);
        Assert.HasCount(4, (await store.GetConversationAsync(baseline.Id))!.Messages);
        ExecutionReviewRecord loser = await Review(store, baseline.Id);
        Assert.AreEqual(TurnInterruptionReason.CommitFailure, loser.InterruptionReason);
        Assert.AreEqual(ToolObservation.Returned, loser.Attempts.Single().Observation);
        ExecutionReviewRecord winner = await Review(store, baseline.Id, ExecutionTurnStatus.Completed);
        Assert.AreNotEqual(loser.TurnId, winner.TurnId);
        Assert.IsTrue((await store.GetUsageAsync(new UsageQuery())).All(u => u.TurnId == winner.TurnId));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MetadataOrDeletionRace_PreservesCurrentMetadataOrOrphanEvidence(bool delete)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation baseline = this.NewConversation();
        await store.CreateAsync(baseline);
        await using ServiceProvider provider = this.Provider(store);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
        client.BeforeResponse = async () =>
        {
            if (client.Calls.Count != 2)
            {
                return;
            }

            ConversationMetadata metadata = (await store.GetConversationMetadataAsync(baseline.Id))!;
            if (delete)
            {
                await store.DeleteAsync(baseline.Id, metadata.UpdatedAt);
            }
            else
            {
                await store.UpdatePathAsync(baseline.Id, "/moved/current", metadata.UpdatedAt);
                metadata = (await store.GetConversationMetadataAsync(baseline.Id))!;
                await store.UpdateNameAsync(baseline.Id, "current name", metadata.UpdatedAt);
                metadata = (await store.GetConversationMetadataAsync(baseline.Id))!;
                await store.UpdateFlagsAsync(baseline.Id, true, true, metadata.UpdatedAt);
            }
        };
        int invoked = 0;
        ChatOptions options = Options(_ =>
        {
            invoked++;
            return ValueTask.FromResult<object?>("value");
        });
        if (delete)
        {
            await Assert.ThrowsAsync<KeyNotFoundException>(() => service.CompleteAsync(baseline.Id, client, Build.User("question"), options));
            Assert.IsNull(await store.GetConversationAsync(baseline.Id));
            ExecutionReviewRecord review = await Review(store, baseline.Id);
            Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
            Assert.AreEqual(TurnInterruptionReason.CommitFailure, review.InterruptionReason);
        }
        else
        {
            await service.CompleteAsync(baseline.Id, client, Build.User("question"), options);
            ConversationData current = (await store.GetConversationAsync(baseline.Id))!;
            Assert.AreEqual("/moved/current", current.Path);
            Assert.AreEqual("current name", current.Name);
            Assert.IsTrue(current.IsFavorite && current.IsArchived);
            Assert.IsTrue(current.UpdatedAt > baseline.UpdatedAt);
            Assert.HasCount(4, current.Messages);
        }

        Assert.AreEqual(1, invoked);
    }

    [TestMethod]
    public async Task FailedInitialGeneration_LeavesQueryableOrphanAndNoOrdinaryRowsOrFolders()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using ServiceProvider provider = this.Provider(store);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls());
        int invoked = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateConversationAsync(client, Build.User("question"),
            Options(_ =>
            {
                invoked++;
                return ValueTask.FromResult<object?>("value");
            }), "/not/created"));
        Assert.AreEqual(1, invoked);
        Assert.HasCount(0, await store.GetConversationsAsync(new ConversationQuery()));
        Assert.HasCount(0, await store.GetFoldersAsync("/", recursive: true));
        ExecutionReviewRecord review = await Review(store);
        Assert.IsNotNull(review.ConversationId);
        Assert.IsNull(await store.GetConversationAsync(review.ConversationId.Value));
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.AreEqual(TurnInterruptionReason.ModelFailure, review.InterruptionReason);
    }

    [TestMethod]
    public async Task EmptyCreationNeedsNoJournalCapabilityAndCreatesNoArtificialTurn()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using ServiceProvider provider = this.Provider(store);
        Guid id = await provider.GetRequiredService<IConversationService>().CreateConversationAsync(null, null, path: "/empty");
        Assert.HasCount(0, (await store.GetConversationAsync(id))!.Messages);
        Assert.HasCount(0, (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
    }

    [TestMethod]
    public async Task DifferentJournalOrInvalidContext_FailsBeforeGenerationAndEvidence()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        using SqliteConversationStore other = await this.CreateStoreAsync();
        await using (ServiceProvider provider = this.Provider(store, journal: other.Journal))
        {
            FakeChatClient client = new FakeChatClient().RespondWith(Calls());
            await Assert.ThrowsAsync<ArgumentException>(() => provider.GetRequiredService<IConversationService>().CreateConversationAsync(client, Build.User("question")));
            Assert.HasCount(0, client.Calls);
        }

        await using (ServiceProvider provider = this.Provider(store, builder: new ThrowingShape()))
        {
            FakeChatClient client = new FakeChatClient().RespondWith(Calls());
            await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<IConversationService>().CreateConversationAsync(client, Build.User("question")));
            Assert.HasCount(0, client.Calls);
        }

        Assert.HasCount(0, (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
        Assert.HasCount(0, (await other.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReadersDuringHistoryCommit_ObserveHistoryAndJournalTogether(bool create)
    {
        string path = this.NewDbPath();
        CompletionGate gate = new();
        using SqliteConversationStore store = await StoreTransactionTestSupport.CreateAsync(path, this.Time, gate);
        using SqliteConversationStore reader = await this.CreateStoreAsync(path);
        Conversation baseline = this.NewConversation();
        if (!create)
        {
            await store.CreateAsync(baseline);
        }

        await using ServiceProvider provider = this.Provider(store);
        IConversationService service = provider.GetRequiredService<IConversationService>();
        FakeChatClient client = new FakeChatClient().RespondWith(Calls()).RespondWith(Build.AssistantResponse("finished"));
        Task<Exception?> task = Task.Run(() => Capture(() => create
            ? service.CreateConversationAsync(client, Build.User("question"), Options(_ => ValueTask.FromResult<object?>("value")), "/new/folder")
            : service.CompleteAsync(baseline.Id, client, Build.User("question"), Options(_ => ValueTask.FromResult<object?>("value")))));
        ExecutionReviewRecord active;
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            active = await Review(reader);
            Assert.AreEqual(ExecutionTurnStatus.Active, active.Status);
            Assert.IsNull(active.CompletedAt);
            Assert.AreEqual(ToolObservation.Returned, active.Attempts.Single().Observation);
            ConversationData? history = await reader.GetConversationAsync(active.ConversationId!.Value);
            if (create)
            {
                Assert.IsNull(history);
                Assert.HasCount(0, await reader.GetFoldersAsync("/", recursive: true));
            }
            else
            {
                Assert.HasCount(0, history!.Messages);
            }

            Assert.HasCount(0, await reader.SearchAsync("finished", new ConversationQuery()));
        }
        finally
        {
            gate.Release.TrySetResult();
        }

        Assert.IsNull(await task.WaitAsync(TimeSpan.FromSeconds(10)));
        ExecutionReviewRecord completed = await Review(reader, status: ExecutionTurnStatus.Completed);
        Assert.HasCount(4, (await reader.GetConversationAsync(completed.ConversationId!.Value))!.Messages);
        Assert.HasCount(1, await reader.SearchAsync("finished", new ConversationQuery()));
    }

    private static ChatResponse Calls(int count = 1) => new(new ChatMessage(ChatRole.Assistant,
        Enumerable.Range(0, count).Select(_ => (AIContent)new FunctionCallContent("reused", "echo")).ToList()));

    private static ChatOptions Options(Func<CancellationToken, ValueTask<object?>> invoke)
        => new() { Tools = [new JournalConversationFunction(invoke)] };

    private static async Task<Exception?> Capture(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    private static async Task<ExecutionReviewRecord> Review(SqliteConversationStore store, Guid? id = null, ExecutionTurnStatus? status = null)
        => (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: id, Status: status))).Records.Single();

    private ServiceProvider Provider(IConversationStore store, bool enabled = true, IChatContextBuilder? builder = null,
        ToolExecutionJournal? journal = null, ToolExecutionJournalOptions? options = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(this.Time);
        services.AddSingleton(store);
        services.AddSingleton(options ?? new ToolExecutionJournalOptions { Enabled = enabled, OwnerId = "application" });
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

    private sealed class Poison
    {
        public string Value => throw new InvalidOperationException("capture failed");
    }

    private sealed class ThrowingShape : IChatContextBuilder
    {
        public ValueTask<IReadOnlyList<ChatMessage>> BuildAsync(IReadOnlyList<ChatMessage> history, ContextProcessingContext context, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("context failed");
    }

    private sealed class CompletionGate : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<ExecutionTurnEntity>().Any(e => e.Entity.Status == ExecutionTurnStatus.Completed))
            {
                Assert.IsTrue(result > 0);
                this.Entered.TrySetResult();
                await this.Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            return result;
        }
    }

    private sealed class CompletionWriteFault(CancellationTokenSource? cancellation) : SaveChangesInterceptor
    {
        public bool Fired { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (!this.Fired && eventData.Context!.ChangeTracker.Entries<ExecutionTurnEntity>().Any(e => e.Entity.Status == ExecutionTurnStatus.Completed))
            {
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(eventData.Context.Database.CurrentTransaction);
                this.Fired = true;
                if (cancellation is not null)
                {
                    cancellation.Cancel();
                }
                else
                {
                    throw new DbUpdateException("Failure after actual history/journal writes.");
                }
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class ShapeProbe : IChatContextBuilder
    {
        public int Calls { get; private set; }
        public IReadOnlyList<ChatMessage>? History { get; private set; }
        public ContextProcessingContext? Context { get; private set; }

        public ValueTask<IReadOnlyList<ChatMessage>> BuildAsync(IReadOnlyList<ChatMessage> history, ContextProcessingContext context, CancellationToken cancellationToken = default)
        {
            this.Calls++;
            this.History = history;
            this.Context = context;
            return ValueTask.FromResult<IReadOnlyList<ChatMessage>>([Build.Assistant("shaped")]);
        }
    }
}
