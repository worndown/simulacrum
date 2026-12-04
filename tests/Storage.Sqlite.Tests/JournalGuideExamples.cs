using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

// Compiling consumer fixtures for docs/tool-execution-journal.md. These methods use public APIs only.
internal static class JournalGuideExamples
{
    internal static ServiceProvider ConfigureJournal(string databasePath)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSqliteConversations(databasePath);
        services.AddToolExecutionJournaling(options =>
        {
            options.CleanupTimeout = TimeSpan.FromSeconds(5);

            // Leave OwnerId null to use one process-instance ID, or supply your instance ID.
        });
        return services.BuildServiceProvider();
    }

    internal static async Task<Guid> RunAutomaticAsync(
        ServiceProvider app, IChatClient client, ChatOptions options, CancellationToken cancellationToken)
    {
        using IServiceScope lifetime = app.CreateScope();
        IConversationService conversations = lifetime.ServiceProvider.GetRequiredService<IConversationService>();
        Guid id = await conversations.CreateConversationAsync(
            client, new ChatMessage(ChatRole.User, "Use the available tools."), options,
            path: "/work", cancellationToken: cancellationToken);
        await conversations.CompleteAsync(
            id, client, new ChatMessage(ChatRole.User, "Summarize the result."), options, cancellationToken);
        return id;
    }

    internal static async Task<ConversationTurnCommitResult> RunManualAsync(
        IConversationService conversations, Guid? conversationId, IChatClient client,
        ChatOptions options, CancellationToken cancellationToken)
    {
        await using IConversationTurn turn = await conversations.BeginTurnAsync(
            new ConversationTurnRequest(conversationId, new ChatMessage(ChatRole.User, "Use the available tools."), options),
            client, cancellationToken);
        while (true)
        {
            await foreach (ChatResponseUpdate update in turn.GenerateStreamingResponseAsync(
                               cancellationToken: cancellationToken))
            {
                Console.Write(update.Text);
            }

            if (turn.PendingToolCalls.Count == 0)
            {
                break;
            }

            foreach (ToolCallReference call in turn.PendingToolCalls)
            {
                await turn.InvokeToolAsync(call, cancellationToken: cancellationToken);
            }
        }

        return await turn.CommitAsync(cancellationToken);
    }

    internal static async Task<Guid> RunRawAsync(
        ToolExecutionJournal journal, IChatClient client, ChatOptions options, CancellationToken cancellationToken)
    {
        await using JournaledTurnScope turn = await JournaledTurnScope.BeginAsync(
            journal, [new ChatMessage(ChatRole.User, "Use the available tools.")],
            cancellationToken: cancellationToken);
        while (true)
        {
            await using (ModelRequestCapture capture = turn.BeginModelRequest(options))
            {
                try
                {
                    ChatResponse response = await client.GetResponseAsync(capture.RequestMessages, options, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    capture.AcceptResponse(response);
                }
                catch (Exception error)
                {
                    await capture.AbortAsync(error, error is OperationCanceledException
                        ? TurnInterruptionReason.RequestCancellation
                        : TurnInterruptionReason.ModelFailure);
                    throw;
                }
            }

            if (turn.PendingToolCalls.Count == 0)
            {
                break;
            }

            foreach (ToolCallReference call in turn.PendingToolCalls)
            {
                await turn.InvokeToolAsync(call, cancellationToken: cancellationToken);
            }
        }

        await turn.CompleteAsync(cancellationToken);
        return turn.TurnId;
    }

    internal static async Task<ChatResponse> CaptureRawStreamAsync(
        JournaledTurnScope turn, IChatClient client, ChatOptions options, CancellationToken cancellationToken)
    {
        await using ModelRequestCapture capture = turn.BeginModelRequest(options);
        try
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                               capture.RequestMessages, options, cancellationToken))
            {
                capture.AddUpdate(update);
                Console.Write(update.Text);
            }

            // Reached only after successful exhaustion AND enumerator disposal; never after break.
            cancellationToken.ThrowIfCancellationRequested();
            return capture.CompleteStream();
        }
        catch (Exception error)
        {
            await capture.AbortAsync(error, error is OperationCanceledException
                ? TurnInterruptionReason.RequestCancellation
                : TurnInterruptionReason.StreamFailure);
            throw;
        }
    }

    internal static async Task ShowReviewsAsync(ToolExecutionJournal journal, CancellationToken cancellationToken)
    {
        ExecutionReviewQuery query = new(PageSize: 50);
        do
        {
            ExecutionReviewPage page = await journal.QueryReviewsAsync(query, cancellationToken);
            foreach (ExecutionReviewRecord review in page.Records)
            {
                Console.WriteLine($"{review.TurnId}: {review.Status}, owner {review.OwnerId}");
                foreach (ToolExecutionReview attempt in review.Attempts)
                {
                    Console.WriteLine($"{attempt.ToolName}: {attempt.Observation}");
                    if (attempt.Advisory is not null)
                    {
                        Console.WriteLine(attempt.Advisory);
                    }

                    if (attempt.ResultCaptured && attempt.CaptureError is null)
                    {
                        Console.WriteLine(attempt.Result ?? "(observed null)");
                    }

                    if (attempt.Error is not null)
                    {
                        Console.WriteLine(attempt.Error.Message);
                    }

                    if (attempt.CaptureError is not null)
                    {
                        Console.WriteLine(attempt.CaptureError.Message);
                    }
                }

                foreach (ExecutionSnapshot snapshot in review.Snapshots)
                {
                    if (snapshot.PartialUpdates.Count > 0 && !snapshot.StreamCompleted)
                    {
                        Console.WriteLine("Incomplete streamed output; this is not a complete model answer.");
                    }
                }
            }

            query = query with { ContinuationCursor = page.NextCursor };
        } while (query.ContinuationCursor is not null);
    }

    // Invoke only in response to the application's explicit review or deletion action.
    internal static async Task<ExecutionReviewRecord> AcknowledgeAsync(
        ToolExecutionJournal journal, Guid turnId, string reviewerId, CancellationToken cancellationToken)
    {
        ExecutionReviewRecord review = await journal.GetReviewAsync(turnId, cancellationToken)
                                       ?? throw new KeyNotFoundException("Execution evidence was not found.");
        await journal.AcknowledgeReviewAsync(review, reviewerId, "Inspected recorded evidence.", cancellationToken);
        return (await journal.GetReviewAsync(turnId, cancellationToken))!;
    }

    internal static async Task PurgeTurnAsync(
        ToolExecutionJournal journal, Guid turnId, CancellationToken cancellationToken)
    {
        ExecutionReviewRecord review = await journal.GetReviewAsync(turnId, cancellationToken)
                                       ?? throw new KeyNotFoundException("Execution evidence was not found.");
        await journal.PurgeAsync(review, cancellationToken: cancellationToken);
    }

    internal static Task<JournalPurgeResult> PurgeOrphansAsync(
        ToolExecutionJournal journal, CancellationToken cancellationToken)
        => journal.PurgeOrphanedAsync(cancellationToken: cancellationToken);
}

#if !JOURNAL_PACKAGE_CONSUMER
[TestClass]
public sealed class JournalGuideExamplesTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task GuideAutomaticManualRawAndReview_ExecuteAndCleanUpUsingOnlyPublicApis()
    {
        string path = this.NewDbPath();
        await using ServiceProvider app = JournalGuideExamples.ConfigureJournal(path);
        SqliteConversationStore store = app.GetRequiredService<SqliteConversationStore>();
        int effects = 0;
        ChatOptions options = new()
        {
            Tools =
            [
                new JournalConversationFunction(_ =>
                {
                    effects++;
                    return ValueTask.FromResult<object?>("observed");
                })
            ]
        };
        ChatResponse calls = new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("reused", "echo")]));
        Guid id = await JournalGuideExamples.RunAutomaticAsync(app, new FakeChatClient().RespondWith(calls)
            .RespondWith(Build.AssistantResponse("finished")).RespondWith(Build.AssistantResponse("summary")), options, default);
        Assert.AreEqual(1, effects);
        Assert.HasCount(6, (await store.GetConversationAsync(id))!.Messages);
        using IServiceScope lifetime = app.CreateScope();
        ConversationTurnCommitResult committed = await JournalGuideExamples.RunManualAsync(
            lifetime.ServiceProvider.GetRequiredService<IConversationService>(), id,
            new FakeChatClient().StreamWith(new ChatResponseUpdate(ChatRole.Assistant, calls.Messages[0].Contents))
                .StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "manual final")), options, default);
        Assert.AreEqual(2, effects);
        Assert.AreEqual(ExecutionTurnStatus.Completed, (await store.Journal.GetReviewAsync(committed.TurnId))!.Status);
        int historyCount = (await store.GetConversationAsync(id))!.Messages.Count;
        Guid raw = await JournalGuideExamples.RunRawAsync(store.Journal, new FakeChatClient().RespondWith(calls)
            .RespondWith(Build.AssistantResponse("raw final")), options, default);
        Assert.AreEqual(3, effects);
        await using (JournaledTurnScope stream = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("stream")]))
        {
            await JournalGuideExamples.CaptureRawStreamAsync(stream, new FakeChatClient()
                .StreamWith(new ChatResponseUpdate(ChatRole.Assistant, calls.Messages[0].Contents)), options, default);
            await stream.InvokeToolAsync(stream.PendingToolCalls.Single());
            await JournalGuideExamples.CaptureRawStreamAsync(stream, new FakeChatClient()
                .StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "stream final")), options, default);
            await stream.CompleteAsync();
        }

        Assert.AreEqual(4, effects);
        await using (JournaledTurnScope interrupted = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("abandon")]))
        {
        }

        await JournalGuideExamples.ShowReviewsAsync(store.Journal, default);
        ExecutionReviewRecord acknowledged = await JournalGuideExamples.AcknowledgeAsync(store.Journal, raw, "operator", default);
        Assert.IsTrue(acknowledged.IsAcknowledgementCurrent);
        Dictionary<string, string> beforePurge = await JournalTransactionTests.ReadRowsAsync(path);
        await JournalGuideExamples.PurgeTurnAsync(store.Journal, raw, default);
        await JournalGuideExamples.PurgeTurnAsync(store.Journal, committed.TurnId, default);
        Assert.IsNull(await store.Journal.GetReviewAsync(raw));
        Assert.IsNull(await store.Journal.GetReviewAsync(committed.TurnId));
        Assert.AreEqual(new JournalPurgeResult(0, 0, 0), await JournalGuideExamples.PurgeOrphansAsync(store.Journal, default));
        Assert.AreEqual(4, effects, "Review, acknowledgement and purge must not execute tools.");
        Assert.HasCount(historyCount, (await store.GetConversationAsync(id))!.Messages);
        Dictionary<string, string> afterPurge = await JournalTransactionTests.ReadRowsAsync(path);
        foreach (string table in beforePurge.Keys.Where(t => t is not "ExecutionTurns" and not "ToolExecutions"))
        {
            Assert.AreEqual(beforePurge[table], afterPurge[table], $"Completed-turn purge changed {table}.");
        }
    }
}
#endif