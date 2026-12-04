using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalScopeTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(ExecutionPersistenceMode.Raw)]
    [DataRow(ExecutionPersistenceMode.InMemory)]
    public async Task ConvenienceExchange_PersistsBoundariesAndStandaloneCompletionWithoutHistory(ExecutionPersistenceMode mode)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Guid turnId = Guid.NewGuid();
        Guid conversationId = Guid.NewGuid();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")],
            [Build.Assistant("baseline")], mode, conversationId, turnId, new ToolExecutionJournalOptions { OwnerId = "application" });
        Assert.AreEqual(turnId, scope.TurnId);
        Assert.AreEqual(conversationId, scope.ConversationId);
        Assert.AreEqual("application", scope.OwnerId);
        int invocations = 0;
        using TestClient client = new([Calls(Call()), Final()]);
        client.OnRequest = request =>
        {
            Assert.AreEqual(turnId, scope.TurnId);
            Assert.AreEqual("baseline", request[0].Text);
            if (client.Requests.Count == 2)
            {
                Assert.AreEqual("value", request[^1].Contents.OfType<FunctionResultContent>().Single().Result);
            }
        };
        StubFunction function = new(async (_, _) =>
        {
            invocations++;
            using SqliteConversationStore other = await this.CreateStoreAsync(path);
            ExecutionReviewRecord review = (await other.Journal.GetReviewAsync(turnId))!;
            Assert.AreEqual(ToolObservation.OutcomeUnknown, review.Attempts.Single().Observation);
            Assert.AreEqual(1L, review.ExecutionVersion);
            Assert.HasCount(2, review.Snapshots[^1].Messages);
            return "value";
        });
        await scope.GenerateResponseAsync(client);
        FunctionResultContent result = await scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(function));
        Assert.AreEqual("provider", result.CallId);
        Assert.HasCount(0, scope.PendingToolCalls);
        Assert.HasCount(1, scope.Transcript.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CompleteAsync());
        await scope.GenerateResponseAsync(client);
        await scope.CompleteAsync();
        await scope.DisposeAsync();
        await scope.DisposeAsync();
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord completed = (await reopened.Journal.GetReviewAsync(turnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Completed, completed.Status);
        Assert.AreEqual(mode, completed.PersistenceMode);
        Assert.AreEqual(3L, completed.ExecutionVersion);
        Assert.HasCount(4, completed.Snapshots);
        Assert.HasCount(4, completed.Snapshots[^1].Messages);
        Assert.AreEqual("question", completed.Snapshots[^1].Messages[0].Text);
        Assert.AreEqual(ToolObservation.Returned, completed.Attempts.Single().Observation);
        Assert.AreEqual(1, invocations);
        Assert.IsNull(await reopened.GetConversationAsync(conversationId));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ApplicationCapture_GroupsCollectionInvocationAndContinuation(bool streaming)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        FunctionCallContent first = Call("duplicate");
        FunctionCallContent second = Call("duplicate");
        object raw = new();
        TextReasoningContent reasoning = new("") { RawRepresentation = raw, ProtectedData = "signature" };
        await using (ModelRequestCapture capture = scope.BeginModelRequest())
        {
            Assert.AreEqual(0, capture.ModelRequestIndex);
            Assert.IsTrue(scope.IsBusy);
            if (streaming)
            {
                capture.AddUpdate(new ChatResponseUpdate(ChatRole.Assistant, [reasoning, first]) { MessageId = "m" });
                capture.AddUpdate(new ChatResponseUpdate(ChatRole.Assistant, [second]) { MessageId = "m" });
                Assert.HasCount(0, scope.PendingToolCalls);
                capture.CompleteStream();
            }
            else
            {
                capture.AcceptResponse(new ChatResponse(new ChatMessage(ChatRole.Assistant, [reasoning, first, second])));
            }

            Assert.Throws<InvalidOperationException>(() => capture.AcceptResponse(Final()));
        }

        Assert.IsFalse(scope.IsBusy);
        Assert.HasCount(2, scope.PendingToolCalls);
        Assert.AreSame(first, scope.PendingToolCalls[0].Call);
        Assert.AreSame(second, scope.PendingToolCalls[1].Call);
        Assert.AreEqual(0, scope.PendingToolCalls[0].CallOccurrenceIndex);
        Assert.AreEqual(1, scope.PendingToolCalls[1].CallOccurrenceIndex);
        int count = 0;
        StubFunction function = new((_, _) => new ValueTask<object?>(++count));
        foreach (ToolCallReference call in scope.PendingToolCalls)
        {
            await scope.InvokeToolAsync(call, Options(function));
        }

        await using (ModelRequestCapture continuation = scope.BeginModelRequest())
        {
            Assert.AreEqual(1, continuation.ModelRequestIndex);
            Assert.HasCount(2, continuation.RequestMessages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
            Assert.AreSame(raw, continuation.RequestMessages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().Single().RawRepresentation);
            continuation.AcceptResponse(Final());
        }

        await scope.CompleteAsync();
        Assert.HasCount(2, (await store.Journal.GetReviewAsync(scope.TurnId))!.Attempts);
    }

    [TestMethod]
    public async Task SuccessfulWrapperStream_DisposesProviderBeforeMakingCallsEligibleAndPreservesReplay()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        FunctionCallContent call = Call();
        bool providerDisposed = false;

        async IAsyncEnumerable<ChatResponseUpdate> Stream()
        {
            try
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [call]) { MessageId = "m" };
                await Task.Yield();
                yield return new ChatResponseUpdate { AdditionalProperties = new AdditionalPropertiesDictionary { ["llama.raw_response"] = "replay framing" } };
            }
            finally
            {
                Assert.HasCount(0, scope.PendingToolCalls);
                providerDisposed = true;
            }
        }

        using TestClient client = new([Final()]) { Stream = Stream };
        await foreach (ChatResponseUpdate update in scope.GenerateStreamingResponseAsync(client))
        {
            Assert.HasCount(0, scope.PendingToolCalls);
        }

        Assert.IsTrue(providerDisposed);
        Assert.AreSame(call, scope.PendingToolCalls.Single().Call);
        await scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(new StubFunction((_, _) => new ValueTask<object?>("result"))));
        client.OnRequest = messages => Assert.AreEqual("replay framing", messages[1].RawRepresentation);
        await scope.GenerateResponseAsync(client);
        await scope.CompleteAsync();
    }

    [TestMethod]
    [DataRow("early")]
    [DataRow("failure")]
    [DataRow("cancellation")]
    [DataRow("dispose_failure")]
    public async Task UnsuccessfulWrapperStream_RetainsPartialOutputAndNeverReleasesCalls(string failure)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        Exception original = failure == "cancellation" ? new OperationCanceledException("cancelled") : new IOException("stream failed");

        async IAsyncEnumerable<ChatResponseUpdate> Stream()
        {
            try
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("partial"), Call()]);
                await Task.Yield();
                if (failure is "failure" or "cancellation")
                {
                    throw original;
                }
            }
            finally
            {
                if (failure == "dispose_failure")
                {
                    throw original;
                }
            }
        }

        using TestClient client = new([]) { Stream = Stream };

        async Task Consume()
        {
            await foreach (ChatResponseUpdate update in scope.GenerateStreamingResponseAsync(client))
            {
                if (failure == "early")
                {
                    break;
                }
            }
        }

        if (failure == "early")
        {
            await Consume();
        }
        else
        {
            Assert.AreSame(original, await Assert.ThrowsAsync<Exception>(Consume));
        }

        Assert.HasCount(0, scope.PendingToolCalls);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, scope.Status);
        Assert.IsFalse(scope.IsBusy);
        Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CompleteAsync());
        await scope.DisposeAsync();
        await scope.DisposeAsync();
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.HasCount(0, review.Attempts);
        Assert.HasCount(2, review.Snapshots);
        Assert.AreEqual("partial", review.Snapshots[^1].PartialUpdates.Single().Text);
        Assert.IsFalse(review.Snapshots[^1].StreamCompleted);
        Assert.AreEqual(0, review.Snapshots[^1].ActiveModelRequestIndex);
        Assert.HasCount(1, review.Snapshots[^1].Messages);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AbandonedApplicationCapture_InterruptsOnceAndRejectsCollectedCalls(bool streaming)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        ModelRequestCapture capture = scope.BeginModelRequest();
        if (streaming)
        {
            capture.AddUpdate(new ChatResponseUpdate(ChatRole.Assistant, [Call(), new TextContent("partial")]));
        }

        Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.DisposeAsync().AsTask());
        await capture.DisposeAsync();
        await capture.DisposeAsync();
        await scope.DisposeAsync();
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(streaming ? TurnInterruptionReason.StreamDisposed : TurnInterruptionReason.Abandoned, review.InterruptionReason);
        Assert.HasCount(0, review.Attempts);
        Assert.HasCount(2, review.Snapshots);
        Assert.HasCount(0, scope.PendingToolCalls);
    }

    [TestMethod]
    public async Task Abandonment_CapturesBufferedTextAndOriginalInitialEvidenceWithoutReplaying()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        ChatMessage user = Build.User("original");
        JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [user]);
        ((TextContent)user.Contents.Single()).Text = "mutated";
        user.Contents.Clear();
        using TestClient client = new([Final()]);
        await scope.GenerateResponseAsync(client);
        Assert.HasCount(1, (await store.Journal.GetReviewAsync(scope.TurnId))!.Snapshots);
        await scope.DisposeAsync();
        await scope.DisposeAsync();
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.HasCount(2, review.Snapshots);
        Assert.AreEqual("original", review.Snapshots[^1].Messages[0].Text);
        Assert.AreEqual("finished", review.Snapshots[^1].Messages[1].Text);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.HasCount(0, review.Attempts);
    }

    [TestMethod]
    public async Task ShapedOutboundBaseline_KeepsCurrentTurnVerbatimAndOutOfCompletedHistory()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        JournaledTurnStart start = new(JournaledTurnIdentity.Create(), ExecutionPersistenceMode.InMemory,
            [Build.Assistant("completed baseline")], [Build.User("verbatim current turn")], [Build.Assistant("shaped")]);
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, start,
            new ToolExecutor(this.Time, new ToolExecutionJournalOptions()), this.Time, new ToolExecutionJournalOptions());
        using TestClient client = new([Final()]);
        await scope.GenerateResponseAsync(client);
        CollectionAssert.AreEqual(new[] { "shaped", "verbatim current turn" }, client.Requests[0].Select(m => m.Text).ToArray());
        await scope.CompleteAsync();
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.HasCount(2, review.Snapshots[^1].Messages);
        Assert.AreEqual("verbatim current turn", review.Snapshots[^1].Messages[0].Text);
    }

    [TestMethod]
    public async Task OutstandingCallsAndForeignReferences_AreRejectedBeforeDispatch()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope first = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("one")]);
        await using JournaledTurnScope second = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("two")]);
        using TestClient client = new([Calls(Call("same"), Call("same")), Calls(Call("same"))]);
        await first.GenerateResponseAsync(client);
        await second.GenerateResponseAsync(client);
        int count = 0;
        ChatOptions options = Options(new StubFunction((_, _) => new ValueTask<object?>(++count)));
        await Assert.ThrowsAsync<ArgumentException>(() => first.InvokeToolAsync(second.PendingToolCalls.Single(), options));
        ToolCallReference copied = first.PendingToolCalls[0] with { };
        await Assert.ThrowsAsync<ArgumentException>(() => first.InvokeToolAsync(copied, options));
        Assert.Throws<InvalidOperationException>(() => first.BeginModelRequest());
        await first.InvokeToolAsync(first.PendingToolCalls[0], options);
        Assert.Throws<InvalidOperationException>(() => first.BeginModelRequest());
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.CompleteAsync());
        Assert.AreEqual(1, count);
    }

    [TestMethod]
    public async Task ConcurrentInvocationAndDisposal_AreRejectedWithoutCancellingOwnedTool()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        using TestClient client = new([Calls(Call()), Final()]);
        await scope.GenerateResponseAsync(client);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubFunction function = new(async (_, token) =>
        {
            entered.SetResult();
            await finish.Task;
            Assert.IsFalse(token.IsCancellationRequested);
            return "value";
        });
        Task<FunctionResultContent> invocation = scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(function));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(scope.IsBusy);
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.DisposeAsync().AsTask());
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.AbortAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CompleteAsync());
            Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(function)));
        }
        finally
        {
            finish.SetResult();
            await invocation.WaitAsync(TimeSpan.FromSeconds(10));
        }

        await scope.GenerateResponseAsync(client);
        await scope.CompleteAsync();
    }

    [TestMethod]
    [DataRow("checkpoint")]
    [DataRow("outcome")]
    [DataRow("ambiguous_outcome")]
    [DataRow("completion")]
    public async Task RequiredWriteFailure_LatchesInterruptionAndPreservesAuthoritativeVersion(string stage)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        FaultJournal backend = new(store);
        IOException failure = new("journal unavailable");
        backend.CheckpointError = stage == "checkpoint" ? failure : null;
        backend.OutcomeError = stage is "outcome" or "ambiguous_outcome" ? failure : null;
        backend.CompleteError = stage == "completion" ? failure : null;
        backend.CommitOutcomeBeforeError = stage == "ambiguous_outcome";
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(new ToolExecutionJournal(backend, this.Time), [Build.User("question")]);
        using TestClient client = new([Calls(Call()), Final()]);
        int count = 0;
        await scope.GenerateResponseAsync(client);
        ToolExecutionJournalException observed;
        if (stage == "completion")
        {
            await scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(new StubFunction((_, _) => new ValueTask<object?>(++count))));
            await scope.GenerateResponseAsync(client);
            observed = await Assert.ThrowsAsync<ToolExecutionJournalException>(() => scope.CompleteAsync());
        }
        else
        {
            observed = await Assert.ThrowsAsync<ToolExecutionJournalException>(() =>
                scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(new StubFunction((_, _) => new ValueTask<object?>(++count)))));
        }

        Assert.AreEqual(stage == "checkpoint" ? 0 : 1, count);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, scope.Status);
        Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.CompleteAsync());
        Assert.IsTrue(backend.InterruptionWrites >= 1);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        if (stage == "ambiguous_outcome")
        {
            Assert.AreEqual(ExecutionTurnStatus.Active, review.Status);
            Assert.AreEqual(1L, scope.JournalVersion, "An ambiguous acknowledgement must not guess the committed version.");
            Assert.AreEqual(2L, review.ExecutionVersion);
            Assert.AreEqual("InterruptTurn", observed.Operation);

            // Disposal reports the conflict once; repeated disposal does not retry or duplicate evidence.
            await Assert.ThrowsAsync<ToolExecutionJournalException>(() => scope.DisposeAsync().AsTask());
            await scope.DisposeAsync();
        }
        else
        {
            Assert.AreSame(failure, observed.JournalError);
            Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
            if (stage == "outcome")
            {
                Assert.AreEqual(ToolObservation.OutcomeUnknown, review.Attempts.Single().Observation);
            }
        }
    }

    [TestMethod]
    public async Task MinimalOutcomeCaptureMarker_AdoptsDurableVersionAndStillPreventsContinuation()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        using TestClient client = new([Calls(Call())]);
        await scope.GenerateResponseAsync(client);
        ToolExecutionJournalException failure = await Assert.ThrowsAsync<ToolExecutionJournalException>(() =>
            scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(new StubFunction((_, _) => new ValueTask<object?>(new Poison())))));
        Assert.IsTrue(failure.EvidencePersisted);
        Assert.AreEqual(2L, failure.DurableTurn!.Version);
        Assert.AreEqual(3L, scope.JournalVersion);
        Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.IsFalse(review.Attempts.Single().ResultCaptured);
        Assert.IsNotNull(review.Attempts.Single().CaptureError);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ModelFailureAfterDurableToolResult_PreservesOriginalErrorAndInterruptedEvidence(bool cancellation)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        Exception original = cancellation ? new OperationCanceledException("cancelled") : new IOException("model failed");
        using TestClient client = new([Calls(Call())]);
        await scope.GenerateResponseAsync(client);
        await scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(new StubFunction((_, _) => new ValueTask<object?>("durable result"))));
        client.ResponseError = original;
        Assert.AreSame(original, await Assert.ThrowsAsync<Exception>(() => scope.GenerateResponseAsync(client)));
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.HasCount(3, review.Snapshots[^1].Messages);
        Assert.AreEqual(cancellation ? TurnInterruptionReason.RequestCancellation : TurnInterruptionReason.ModelFailure, review.InterruptionReason);
    }

    [TestMethod]
    public async Task OutcomeAndInterruption_ShareOneIndependentCleanupBudget()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        FaultJournal backend = new(store);
        using CancellationTokenSource request = new();
        CancellationToken outcomeToken = default;
        CancellationToken interruptToken = default;
        backend.OnOutcome = token =>
        {
            outcomeToken = token;
            Assert.IsFalse(token.IsCancellationRequested);
            this.Time.Advance(TimeSpan.FromSeconds(4));
        };
        backend.OnInterrupt = token =>
        {
            interruptToken = token;
            this.Time.Advance(TimeSpan.FromSeconds(2));
        };
        JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(new ToolExecutionJournal(backend, this.Time), [Build.User("question")]);
        using TestClient client = new([Calls(Call())]);
        await scope.GenerateResponseAsync(client);
        OperationCanceledException original = new(request.Token);
        StubFunction function = new((_, _) =>
        {
            request.Cancel();
            return ValueTask.FromException<object?>(original);
        });
        ToolExecutionJournalException failure = await Assert.ThrowsAsync<ToolExecutionJournalException>(() =>
            scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(function), request.Token));
        Assert.AreSame(original, failure.ExecutionError);
        Assert.AreEqual(outcomeToken, interruptToken);
        Assert.IsTrue(interruptToken.IsCancellationRequested);
        Assert.AreEqual("CleanupTimeout", failure.Stage);
        backend.OnInterrupt = null;
        await scope.DisposeAsync();
    }

    [TestMethod]
    public async Task ToolThatIgnoresCancellation_IsAwaitedBeforeCleanupTimerStarts()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        using TestClient client = new([Calls(Call())]);
        await scope.GenerateResponseAsync(client);
        using CancellationTokenSource cancellation = new();
        StubFunction function = new((_, _) =>
        {
            cancellation.Cancel();
            this.Time.Advance(TimeSpan.FromMinutes(2));
            return new ValueTask<object?>("late return");
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(function), cancellation.Token));
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual("late return", ((JsonElement)review.Attempts.Single().Result!).GetString());
    }

    [TestMethod]
    public async Task StandaloneAndStoreBackedFactories_ValidateBeforeExecutionAndFreezePreparedCommit()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Assert.Throws<NotSupportedException>(() => JournaledTurnScope.BeginAsync(store.Journal, [], mode: ExecutionPersistenceMode.ConversationStore));
        Assert.Throws<ArgumentException>(() => JournaledTurnScope.BeginAsync(store.Journal, [], turnId: Guid.Empty));
        Assert.Throws<ArgumentException>(() => JournaledTurnScope.BeginAsync(store.Journal, [], conversationId: Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => JournaledTurnScope.BeginAsync(store.Journal, [], journalOptions: new ToolExecutionJournalOptions { CleanupTimeout = TimeSpan.Zero }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => JournaledTurnScope.BeginAsync(store.Journal, [], mode: (ExecutionPersistenceMode)99));
        JournaledTurnStart invalid = new(JournaledTurnIdentity.Create(), ExecutionPersistenceMode.ConversationStore, [], [], BaseMessageCount: -1);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => JournaledTurnScope.BeginAsync(store.Journal, invalid,
            new ToolExecutor(this.Time, new ToolExecutionJournalOptions()), this.Time, new ToolExecutionJournalOptions()));
        JournaledTurnStart start = new(JournaledTurnIdentity.Create(Guid.NewGuid()), ExecutionPersistenceMode.ConversationStore, [],
            [Build.User("question")], BaseMessageCount: 0);
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, start,
            new ToolExecutor(this.Time, new ToolExecutionJournalOptions()), this.Time, new ToolExecutionJournalOptions());
        using TestClient client = new([Final()]);
        await scope.GenerateResponseAsync(client);
        await Assert.ThrowsAsync<NotSupportedException>(() => scope.CompleteAsync());
        PreparedTurnCompletion prepared = scope.PrepareCommit();
        Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
        ExecutionTurnRecord turn = (await ((IToolExecutionJournalStore)store).GetReviewAsync(scope.TurnId))!.Turn;
        ExecutionTurnRecord completed = turn with
        {
            Status = ExecutionTurnStatus.Completed, Version = 1, CompletedAt = this.Time.GetUtcNow(),
            Snapshots = [.. turn.Snapshots, prepared.FinalSnapshot]
        };
        Assert.Throws<ArgumentException>(() => scope.ApplyCommittedCompletion(completed with { Identity = JournaledTurnIdentity.Create(Guid.NewGuid()) }));
        Assert.Throws<ArgumentException>(() => scope.ApplyCommittedCompletion(completed with { Version = 0 }));
        scope.ApplyCommittedCompletion(completed);
        Assert.AreEqual(ExecutionTurnStatus.Completed, scope.Status);

        // Adoption is coordinator-only here; the atomic SQLite writer is the Phase 05 gate.
    }

    [TestMethod]
    public async Task ExplicitRepeatSubmission_AllocatesFreshAttemptsAndAppendsEachDurableResultOnce()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        using TestClient client = new([Calls(Call()), Final()]);
        await scope.GenerateResponseAsync(client);
        ToolCallReference call = scope.PendingToolCalls.Single();
        int count = 0;
        ChatOptions options = Options(new StubFunction((_, _) => new ValueTask<object?>(++count)));
        await scope.InvokeToolAsync(call, options);
        await scope.InvokeToolAsync(call, options);
        Assert.AreEqual(2, count);
        Assert.HasCount(2, scope.Transcript.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
        await scope.GenerateResponseAsync(client);
        await scope.CompleteAsync();
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.HasCount(2, review.Attempts.Select(a => a.AttemptId).Distinct().ToArray());
        Assert.IsTrue(review.Attempts.All(a => a.CallOccurrenceIndex == 0 && a.ModelRequestIndex == 0));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InvalidCompletedStream_InterruptsAssemblyAndDoesNotReleaseCalls(bool wrapper)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        ChatResponseUpdate update = new(ChatRole.Assistant, [new TextContent("partial"), Call(), null!]);
        if (wrapper)
        {
            async IAsyncEnumerable<ChatResponseUpdate> Stream()
            {
                yield return update;
                await Task.Yield();
            }

            using TestClient client = new([]) { Stream = Stream };

            async Task Consume()
            {
                await foreach (ChatResponseUpdate item in scope.GenerateStreamingResponseAsync(client))
                {
                }
            }

            await Assert.ThrowsAsync<Exception>(Consume);
        }
        else
        {
            await using ModelRequestCapture capture = scope.BeginModelRequest();
            capture.AddUpdate(update);
            Assert.Throws<Exception>(() => capture.CompleteStream());
        }

        Assert.HasCount(0, scope.PendingToolCalls);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual(TurnInterruptionReason.StreamFailure, review.InterruptionReason);
        Assert.HasCount(0, review.Attempts);
        Assert.IsFalse(review.Snapshots[^1].StreamCompleted);
        Assert.HasCount(1, review.Snapshots[^1].CaptureErrors);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("threw")]
    [DataRow("null")]
    public async Task OrdinaryToolResults_AreCorrelatedOnceAndAllowFinalContinuation(string behavior)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        using TestClient client = new([Calls(Call()), Final()]);
        await scope.GenerateResponseAsync(client);
        IOException original = new("tool error");
        StubFunction function = new((_, _) => behavior == "threw" ? ValueTask.FromException<object?>(original) : new ValueTask<object?>((object?)null));
        FunctionResultContent result = await scope.InvokeToolAsync(scope.PendingToolCalls.Single(), behavior == "missing" ? null : Options(function));
        Assert.AreEqual("provider", result.CallId);
        if (behavior == "threw")
        {
            Assert.AreSame(original, result.Exception);
        }

        if (behavior == "null")
        {
            Assert.IsNull(result.Result);
        }

        client.OnRequest = messages => Assert.AreSame(result, messages[^1].Contents.Single());
        await scope.GenerateResponseAsync(client);
        await scope.CompleteAsync();
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(behavior == "missing" ? ToolObservation.NotInvoked : behavior == "threw" ? ToolObservation.Threw : ToolObservation.Returned,
            review.Attempts.Single().Observation);
        Assert.IsTrue(review.Attempts.Single().ResultCaptured);
        Assert.HasCount(1, review.Snapshots[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
    }

    [TestMethod]
    [DataRow("before")]
    [DataRow("checkpoint")]
    [DataRow("tool")]
    public async Task CancellationBoundaries_RecordNonEntryOrObservedCancellationAndStopTheExchange(string boundary)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        FaultJournal backend = new(store);
        using CancellationTokenSource cancellation = new();
        if (boundary == "checkpoint")
        {
            backend.OnCheckpointCommitted = cancellation.Cancel;
        }

        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(new ToolExecutionJournal(backend, this.Time), [Build.User("question")]);
        using TestClient client = new([Calls(Call())]);
        await scope.GenerateResponseAsync(client);
        if (boundary == "before")
        {
            cancellation.Cancel();
        }

        int entries = 0;
        StubFunction function = new((_, _) =>
        {
            entries++;
            cancellation.Cancel();
            return ValueTask.FromException<object?>(new OperationCanceledException(cancellation.Token));
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => scope.InvokeToolAsync(scope.PendingToolCalls.Single(), Options(function), cancellation.Token));
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(boundary == "tool" ? 1 : 0, entries);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.HasCount(1, review.Attempts);
        Assert.AreEqual(boundary == "tool" ? ToolObservation.Cancelled : ToolObservation.NotInvoked, review.Attempts.Single().Observation);
        Assert.AreEqual(boundary != "before", review.Attempts.Single().CheckpointedAt is not null);
        Assert.HasCount(0, review.Snapshots[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
        Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
    }

    [TestMethod]
    public async Task CleanupExpiryAfterOutcomeAcknowledgement_DoesNotAppendTheAvailableResultTwice()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        FaultJournal backend = new(store) { OnOutcomeCommitted = () => this.Time.Advance(TimeSpan.FromSeconds(6)) };
        JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(new ToolExecutionJournal(backend, this.Time), [Build.User("question")]);
        using TestClient client = new([Calls(Call())]);
        await scope.GenerateResponseAsync(client);
        await Assert.ThrowsAsync<ToolExecutionJournalException>(() => scope.InvokeToolAsync(scope.PendingToolCalls.Single(),
            Options(new StubFunction((_, _) => new ValueTask<object?>("result")))));
        Assert.HasCount(1, scope.Transcript.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
        await scope.DisposeAsync();
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.HasCount(1, review.Snapshots[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
        Assert.HasCount(0, scope.Transcript);
    }

    [TestMethod]
    public async Task SuccessfulInvocations_ReleaseCleanupBudgetBeforeTheNextInvocation()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        FaultJournal backend = new(store);
        List<CancellationToken> tokens = [];
        backend.OnOutcome = token =>
        {
            tokens.Add(token);
            this.Time.Advance(TimeSpan.FromSeconds(4));
        };
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(new ToolExecutionJournal(backend, this.Time), [Build.User("question")]);
        using TestClient client = new([Calls(Call("a"), Call("b")), Final()]);
        await scope.GenerateResponseAsync(client);
        foreach (ToolCallReference call in scope.PendingToolCalls)
        {
            await scope.InvokeToolAsync(call, Options(new StubFunction((_, _) => new ValueTask<object?>("result"))));
        }

        Assert.AreNotEqual(tokens[0], tokens[1]);
        await scope.GenerateResponseAsync(client);
        await scope.CompleteAsync();
    }

    [TestMethod]
    public async Task DisposalOnlyJournalFailure_IsReportedOnceAndLeavesDurableEvidenceActive()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        IOException original = new("cannot save abandonment");
        FaultJournal backend = new(store) { InterruptError = original };
        JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(new ToolExecutionJournal(backend, this.Time), [Build.User("question")]);
        ToolExecutionJournalException failure = await Assert.ThrowsAsync<ToolExecutionJournalException>(() => scope.DisposeAsync().AsTask());
        Assert.AreSame(original, failure.JournalError);
        await scope.DisposeAsync();
        Assert.AreEqual(1, backend.InterruptionWrites);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, scope.Status);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Active, review.Status);
        Assert.HasCount(1, review.Snapshots);
    }

    [TestMethod]
    public async Task ApplicationOwnedStreamFailure_RecordsObservedUpdatesWithIndependentCancellation()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        await using ModelRequestCapture capture = scope.BeginModelRequest();
        capture.AddUpdate(new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("observed"), Call()]));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        IOException original = new("provider failed");
        await capture.AbortAsync(original, TurnInterruptionReason.StreamFailure, cancellation.Token);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual("observed", review.Snapshots[^1].PartialUpdates.Single().Text);
        Assert.AreEqual(original.Message, review.InterruptionError!.Message);
        Assert.HasCount(0, scope.PendingToolCalls);
        Assert.HasCount(0, review.Attempts);
        Assert.Throws<InvalidOperationException>(() => capture.CompleteStream());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FinalCaptureFailure_LatchesBeforeContinuationAndRetainsDiagnosticEvidence(bool storeBacked)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        JournaledTurnScope scope;
        if (storeBacked)
        {
            JournaledTurnStart start = new(JournaledTurnIdentity.Create(Guid.NewGuid()), ExecutionPersistenceMode.ConversationStore,
                [], [Build.User("question")], BaseMessageCount: 0);
            scope = await JournaledTurnScope.BeginAsync(store.Journal, start, new ToolExecutor(this.Time, new ToolExecutionJournalOptions()), this.Time, new ToolExecutionJournalOptions());
        }
        else
        {
            scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        }

        ChatResponse response = Final();
        response.Messages[0].AdditionalProperties = new AdditionalPropertiesDictionary { ["uncapturable"] = new Poison() };
        using TestClient client = new([response]);
        await scope.GenerateResponseAsync(client);
        if (storeBacked)
        {
            Assert.Throws<ToolExecutionJournalException>(() => scope.PrepareCommit());
        }
        else
        {
            await Assert.ThrowsAsync<ToolExecutionJournalException>(() => scope.CompleteAsync());
        }

        Assert.Throws<InvalidOperationException>(() => scope.BeginModelRequest());
        await scope.AbortAsync();
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, (await store.Journal.GetReviewAsync(scope.TurnId))!.Status);
        await scope.DisposeAsync();
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(scope.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
        Assert.AreEqual(TurnInterruptionReason.JournalFailure, review.InterruptionReason);
        Assert.HasCount(1, review.Snapshots[^1].CaptureErrors);
    }

    [TestMethod]
    public async Task RequestCancelledDuringProviderDisposal_DoesNotReleaseStreamCalls()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        using CancellationTokenSource cancellation = new();

        async IAsyncEnumerable<ChatResponseUpdate> Stream()
        {
            try
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [Call()]);
                await Task.Yield();
            }
            finally
            {
                cancellation.Cancel();
            }
        }

        using TestClient client = new([]) { Stream = Stream };

        async Task Consume()
        {
            await foreach (ChatResponseUpdate update in scope.GenerateStreamingResponseAsync(client, cancellationToken: cancellation.Token))
            {
            }
        }

        await Assert.ThrowsAsync<OperationCanceledException>(Consume);
        Assert.HasCount(0, scope.PendingToolCalls);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, scope.Status);
        Assert.AreEqual(TurnInterruptionReason.RequestCancellation, (await store.Journal.GetReviewAsync(scope.TurnId))!.InterruptionReason);
    }

    private static ChatOptions Options(AIFunction function) => new() { Tools = [function] };
    private static FunctionCallContent Call(string id = "provider") => new(id, "echo");
    private static ChatResponse Calls(params FunctionCallContent[] calls) => new(new ChatMessage(ChatRole.Assistant, calls.Cast<AIContent>().ToList()));
    private static ChatResponse Final() => new(new ChatMessage(ChatRole.Assistant, "finished"));

    private sealed class TestClient(IEnumerable<ChatResponse> responses) : IChatClient
    {
        private readonly Queue<ChatResponse> responses = new(responses);
        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];
        public Action<IReadOnlyList<ChatMessage>>? OnRequest { get; set; }
        public Exception? ResponseError { get; set; }
        public Func<IAsyncEnumerable<ChatResponseUpdate>>? Stream { get; set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<ChatMessage> request = messages.ToArray();
            this.Requests.Add(request);
            this.OnRequest?.Invoke(request);
            return this.ResponseError is null ? Task.FromResult(this.responses.Dequeue()) : Task.FromException<ChatResponse>(this.ResponseError);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => this.Stream!();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class StubFunction(Func<AIFunctionArguments, CancellationToken, ValueTask<object?>> invoke) : AIFunction
    {
        public override string Name => "echo";
        public override JsonElement JsonSchema => JsonSerializer.SerializeToElement(new { type = "object" });
        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => invoke(arguments, cancellationToken);
    }

    private sealed class Poison
    {
        public string Value => throw new InvalidOperationException("Cannot capture result.");
    }

    private sealed class FaultJournal(IToolExecutionJournalStore inner) : IToolExecutionJournalStore
    {
        public Exception? CheckpointError { get; set; }
        public Exception? OutcomeError { get; set; }
        public Exception? CompleteError { get; set; }
        public Exception? InterruptError { get; set; }
        public bool CommitOutcomeBeforeError { get; set; }
        public Action<CancellationToken>? OnOutcome { get; set; }
        public Action<CancellationToken>? OnInterrupt { get; set; }
        public Action? OnCheckpointCommitted { get; set; }
        public Action? OnOutcomeCommitted { get; set; }
        public int InterruptionWrites { get; private set; }
        public Task<ExecutionTurnRecord> BeginTurnAsync(BeginExecutionTurn request, CancellationToken cancellationToken = default) => inner.BeginTurnAsync(request, cancellationToken);
        public Task<ExecutionTurnRecord> SaveSnapshotAsync(ExecutionWrite write, CancellationToken cancellationToken = default) => inner.SaveSnapshotAsync(write, cancellationToken);

        public async Task<ExecutionTurnRecord> CheckpointInvocationAsync(ExecutionWrite write, ToolInvocationCheckpoint checkpoint, CancellationToken cancellationToken = default)
        {
            if (this.CheckpointError is not null)
            {
                throw this.CheckpointError;
            }

            ExecutionTurnRecord turn = await inner.CheckpointInvocationAsync(write, checkpoint, cancellationToken);
            this.OnCheckpointCommitted?.Invoke();
            return turn;
        }

        public Task<ExecutionTurnRecord> RecordNotInvokedAsync(ExecutionWrite write, FunctionCallContent call, ToolCallPosition position,
            ToolInvocationOutcome outcome, CancellationToken cancellationToken = default) => inner.RecordNotInvokedAsync(write, call, position, outcome, cancellationToken);

        public async Task<ExecutionTurnRecord> RecordOutcomeAsync(ExecutionWrite write, ToolInvocationOutcome outcome, CancellationToken cancellationToken = default)
        {
            this.OnOutcome?.Invoke(cancellationToken);
            if (this.OutcomeError is not null && !this.CommitOutcomeBeforeError)
            {
                throw this.OutcomeError;
            }

            ExecutionTurnRecord turn = await inner.RecordOutcomeAsync(write, outcome, cancellationToken);
            this.OnOutcomeCommitted?.Invoke();
            if (this.OutcomeError is not null)
            {
                throw this.OutcomeError;
            }

            return turn;
        }

        public Task<ExecutionTurnRecord> InterruptTurnAsync(ExecutionWrite write, TurnInterruption interruption,
            IReadOnlyList<ToolErrorDiagnostic>? cleanupErrors = null, CancellationToken cancellationToken = default)
        {
            this.InterruptionWrites++;
            this.OnInterrupt?.Invoke(cancellationToken);
            if (this.InterruptError is not null)
            {
                return Task.FromException<ExecutionTurnRecord>(this.InterruptError);
            }

            return inner.InterruptTurnAsync(write, interruption, cleanupErrors, cancellationToken);
        }

        public Task<ExecutionTurnRecord> CompleteTurnAsync(ExecutionWrite write, bool exchangeComplete, CancellationToken cancellationToken = default)
            => this.CompleteError is null ? inner.CompleteTurnAsync(write, exchangeComplete, cancellationToken) : Task.FromException<ExecutionTurnRecord>(this.CompleteError);

        public Task<ExecutionReviewRecord?> GetReviewAsync(Guid turnId, CancellationToken cancellationToken = default) => inner.GetReviewAsync(turnId, cancellationToken);
        public Task<ExecutionReviewPage> QueryReviewsAsync(ExecutionReviewQuery query, CancellationToken cancellationToken = default) => inner.QueryReviewsAsync(query, cancellationToken);

        public Task AcknowledgeReviewAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion, string reviewerId,
            string? note = null, CancellationToken cancellationToken = default) => inner.AcknowledgeReviewAsync(turnId, expectedExecutionVersion, expectedReviewVersion, reviewerId, note, cancellationToken);

        public Task PurgeAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion, bool allowActiveTurn = false,
            CancellationToken cancellationToken = default) => inner.PurgeAsync(turnId, expectedExecutionVersion, expectedReviewVersion, allowActiveTurn, cancellationToken);
    }
}