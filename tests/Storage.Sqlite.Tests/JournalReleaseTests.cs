using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalReleaseTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task ReusedProviderId_AcrossResponsesAndTurnsExecutesEveryOccurrenceWithFreshAttempts()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation baseline = this.NewConversation();
        await store.CreateAsync(baseline);
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(this.Time);
        services.AddSingleton<IConversationStore>(store);
        services.AddToolExecutionJournaling();
        services.AddConversations();
        await using ServiceProvider provider = services.BuildServiceProvider();
        int effects = 0;
        ChatOptions options = new() { Tools = [new JournalConversationFunction(_ => ValueTask.FromResult<object?>(++effects))] };

        ChatResponse Calls(int count) => new(new ChatMessage(ChatRole.Assistant,
            Enumerable.Range(0, count).Select(_ => (AIContent)new FunctionCallContent("reused", "echo")).ToList()));

        for (int turn = 0; turn < 2; turn++)
        {
            FakeChatClient client = new FakeChatClient().RespondWith(Calls(2)).RespondWith(Calls(1)).RespondWith(Build.AssistantResponse("finished"));
            await provider.GetRequiredService<IConversationService>().CompleteAsync(baseline.Id, client, Build.User("question"), options);
            Assert.HasCount(3, client.Calls);
        }

        ExecutionReviewPage reviews = await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Completed));
        Assert.HasCount(2, reviews.Records);
        Assert.AreEqual(6, effects);
        Assert.HasCount(6, reviews.Records.SelectMany(r => r.Attempts).Select(a => a.AttemptId).Distinct().ToArray());
        foreach (ExecutionReviewRecord review in reviews.Records)
        {
            CollectionAssert.AreEqual(new[] { 0, 0, 1 }, review.Attempts.Select(a => a.ModelRequestIndex).ToArray());
            Assert.IsTrue(review.Attempts.All(a => a.CallId == "reused" && a.Observation == ToolObservation.Returned));
        }

        Assert.HasCount(6, (await store.GetConversationAsync(baseline.Id))!.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().ToArray());
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("nested")]
    [DataRow("json")]
    [DataRow("text")]
    [DataRow("function")]
    [DataRow("mcp")]
    public async Task RepresentativeValues_PreserveLiveResultAndReopenDetachedEvidence(string kind)
    {
        using JsonDocument document = JsonDocument.Parse("{\"unicode\":\"日本語🙂\",\"items\":[1,true,null,{\"n\":2.5}]}");
        object? value = kind switch
        {
            "null" => null,
            "nested" => new { unicode = "日本語🙂", items = new object?[] { 1, true, null, new { n = 2.5 } } },
            "json" => document.RootElement.Clone(),
            "text" => new TextContent("日本語🙂"),
            "function" => new FunctionResultContent("nested", new { answer = 42 }),
            "mcp" => new { structuredContent = new { success = true }, content = new[] { new { type = "text", text = "日本語🙂" } } },
            _ => throw new ArgumentException(kind)
        };
        string expected = JsonSerializer.Serialize(value, AIJsonUtilities.DefaultOptions);
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")]);
        FakeChatClient client = new FakeChatClient().RespondWith(new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                new FunctionCallContent("id", "echo",
                    new Dictionary<string, object?> { ["nested"] = document.RootElement.Clone(), ["null"] = null, ["bool"] = true })
            ])))
            .RespondWith(Build.AssistantResponse("finished"));
        await scope.GenerateResponseAsync(client);
        int effects = 0;
        FunctionResultContent live = await scope.InvokeToolAsync(scope.PendingToolCalls.Single(),
            new ChatOptions
            {
                Tools =
                [
                    new JournalConversationFunction(_ =>
                    {
                        effects++;
                        return ValueTask.FromResult(value);
                    })
                ]
            });
        Assert.AreSame(value, live.Result);
        await scope.GenerateResponseAsync(client);
        Assert.AreSame(value, client.Calls[^1].SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result);
        await scope.CompleteAsync();
        document.Dispose();
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ToolExecutionReview review = (await reopened.Journal.GetReviewAsync(scope.TurnId))!.Attempts.Single();
        Assert.AreEqual(1, effects);
        Assert.AreEqual(ToolObservation.Returned, review.Observation);
        Assert.IsTrue(review.ResultCaptured);
        Assert.AreEqual(expected, JsonSerializer.Serialize(review.Result, AIJsonUtilities.DefaultOptions));
        Assert.AreEqual("日本語🙂", ((JsonElement)review.Arguments!["nested"]!).GetProperty("unicode").GetString());
    }

    [TestMethod]
    public async Task InterruptedEvidence_StaysOutOfReloadedModelHistoryListingsAndSearchAndPurgePreservesUsage()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation baseline = this.NewConversation("baseline", [Build.User("baseline")]);
        await store.CreateAsync(baseline);
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(this.Time);
        services.AddSingleton<IConversationStore>(store);
        services.AddToolExecutionJournaling();
        services.AddConversations();
        await using ServiceProvider provider = services.BuildServiceProvider();
        IConversationService conversations = provider.GetRequiredService<IConversationService>();
        int effects = 0;
        FakeChatClient failed = new FakeChatClient().RespondWith(new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("id", "echo")])));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => conversations.CompleteAsync(baseline.Id, failed, Build.User("journalonlyneedle"),
            new ChatOptions
            {
                Tools =
                [
                    new JournalConversationFunction(_ =>
                    {
                        effects++;
                        return ValueTask.FromResult<object?>("journalonlyneedle");
                    })
                ]
            }));
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord interrupted = (await reopened.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records.Single();
        Assert.IsTrue(interrupted.Snapshots[^1].Messages.Any(m => m.Text == "journalonlyneedle"));
        Assert.HasCount(0, await reopened.SearchAsync("journalonlyneedle", new ConversationQuery()));
        Assert.HasCount(0, await reopened.SearchRawAsync("journalonlyneedle", new ConversationQuery()));
        Assert.AreEqual("baseline", (await reopened.GetConversationsAsync(new ConversationQuery())).Single().Name);
        FakeChatClient next = new FakeChatClient().RespondWith(Build.AssistantResponse("new answer"));
        await conversations.CompleteAsync(baseline.Id, next, Build.User("new question"));
        Assert.IsFalse(JsonSerializer.Serialize(next.Calls, AIJsonUtilities.DefaultOptions).Contains("journalonlyneedle", StringComparison.Ordinal));
        Assert.AreEqual(1, effects);
        Assert.HasCount(3, (await reopened.GetConversationAsync(baseline.Id))!.Messages);
        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path, includeJournal: false);
        await reopened.Journal.AcknowledgeReviewAsync(interrupted, "reviewer");
        await reopened.Journal.PurgeAsync((await reopened.Journal.GetReviewAsync(interrupted.TurnId))!);
        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path, includeJournal: false);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], $"Review/purge changed surviving {table}.");
        }

        Assert.AreEqual(ExecutionTurnStatus.Completed, (await reopened.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Completed))).Records.Single().Status);
    }
}