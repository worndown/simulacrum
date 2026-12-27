using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Integration.Tests.Conversations;

internal static class ConversationScenarios
{
    public static Task AutomaticAsync(Provider provider, string model, bool journaling)
        => RunAsync(provider, model, journaling, async h =>
        {
            Guid id;
            using (CancellationTokenSource deadline = h.Deadline())
            {
                await using AsyncServiceScope scope = h.Scope();
                id = await scope.ServiceProvider.GetRequiredService<IConversationService>().CreateConversationAsync(h.Client, h.First,
                    h.Options(), ConversationHarness.Folder, deadline.Token);
            }

            ChatResponse[] first = h.Client.Responses.ToArray();
            await h.AssertExchangeAsync(id, [], AutomaticTranscript(h.First, first, h.Tools), first, [], grouped: true, journaling);
            AssertWeather(h, first[^1], ConversationTools.Today);
            ConversationData previous = await h.LoadAsync(id);
            await h.AssertReopenedAsync(previous);

            foreach (bool recall in new[] { false, true })
            {
                int requestIndex = h.Client.Requests.Count;
                IReadOnlyList<UsageRecord> priorUsage = await h.UsageAsync(id);
                ChatMessage user = recall ? h.Recall : h.Next;
                IReadOnlyList<ChatResponse> responses;
                using (CancellationTokenSource deadline = h.Deadline())
                {
                    await using AsyncServiceScope scope = h.Scope();
                    responses = await scope.ServiceProvider.GetRequiredService<IConversationService>().CompleteAsync(id, h.Client, user, h.Options(!recall), deadline.Token);
                }

                h.AssertOutboundHistory(previous, requestIndex);
                await h.AssertExchangeAsync(id, previous.Messages, AutomaticTranscript(user, responses, h.Tools), responses, priorUsage, grouped: true, journaling);
                if (recall)
                {
                    AssertRecall(h, responses[^1]);
                }
                else
                {
                    AssertWeather(h, responses[^1], ConversationTools.Tomorrow);
                }

                previous = await h.LoadAsync(id);
                await h.AssertReopenedAsync(previous);
            }

            Assert.AreEqual(journaling ? 3 : 0,
                (await h.Journal.QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: id, Status: ExecutionTurnStatus.Completed, IncludeReviewed: true))).Records.Count);
        });

    public static Task StreamingAsync(Provider provider, string model)
        => RunAsync(provider, model, true, async h =>
        {
            Guid id;
            await using (AsyncServiceScope scope = h.Scope())
            {
                id = await scope.ServiceProvider.GetRequiredService<IConversationService>().CreateConversationAsync(null, null, path: ConversationHarness.Folder);
            }

            ConversationData previous = await h.LoadAsync(id);
            await h.AssertReopenedAsync(previous);
            for (int exchange = 0; exchange < 3; exchange++)
            {
                bool recall = exchange == 2;
                ChatMessage user = exchange == 0 ? h.First : recall ? h.Recall : h.Next;
                int requestIndex = h.Client.Requests.Count;
                IReadOnlyList<UsageRecord> priorUsage = await h.UsageAsync(id);
                List<ChatResponse> responses = [];
                List<ChatMessage> expected = [];
                using CancellationTokenSource deadline = h.Deadline();
                await using (AsyncServiceScope scope = h.Scope())
                {
                    IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
                    ChatMessage input = user;
                    for (int request = 0; request < 10; request++)
                    {
                        int invoked = h.Tools.Invocations.Count;
                        ChatResponse response = await ConsumeAsync(service.CompleteStreamingAsync(id, h.Client, input, h.Options(!recall), deadline.Token));
                        Assert.AreEqual(invoked, h.Tools.Invocations.Count, "Legacy streaming must leave tool invocation to the caller, even with journaling enabled.");
                        expected.Add(input);
                        expected.AddRange(response.Messages);
                        responses.Add(response);
                        FunctionCallContent[] calls = Calls(response);
                        if (calls.Length == 0)
                        {
                            break;
                        }

                        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
                        List<AIContent> results = [];
                        foreach (FunctionCallContent call in calls)
                        {
                            results.Add(await h.Tools.InvokeAsync(call, deadline.Token));
                        }

                        input = new ChatMessage(ChatRole.Tool, results);
                    }
                }

                h.AssertOutboundHistory(previous, requestIndex);
                await h.AssertExchangeAsync(id, previous.Messages, expected, responses, priorUsage, grouped: false, journaled: false);
                if (recall)
                {
                    AssertRecall(h, responses[^1]);
                }
                else
                {
                    AssertWeather(h, responses[^1], exchange == 0 ? ConversationTools.Today : ConversationTools.Tomorrow);
                }

                previous = await h.LoadAsync(id);
                await h.AssertReopenedAsync(previous);
            }

            foreach (ExecutionTurnStatus status in Enum.GetValues<ExecutionTurnStatus>())
            {
                Assert.HasCount(0, (await h.Journal.QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: id, Status: status, IncludeReviewed: true))).Records);
            }
        });

    public static Task GroupedAsync(Provider provider, string model)
        => RunAsync(provider, model, false, async h =>
        {
            Guid? id = null;
            ConversationData? previous = null;
            for (int exchange = 0; exchange < 3; exchange++)
            {
                bool recall = exchange == 2;
                ChatMessage user = exchange == 0 ? h.First : recall ? h.Recall : h.Next;
                int requestIndex = h.Client.Requests.Count;
                IReadOnlyList<UsageRecord> priorUsage = await h.UsageAsync(id);
                using CancellationTokenSource deadline = h.Deadline();
                await using (AsyncServiceScope scope = h.Scope())
                {
                    await using IConversationTurn turn = await scope.ServiceProvider.GetRequiredService<IConversationService>().BeginTurnAsync(
                        new ConversationTurnRequest(id, user, h.Options(!recall), id is null ? ConversationHarness.Folder : ConversationPath.Root), h.Client, deadline.Token);
                    id = turn.ConversationId;
                    for (int request = 0; request < 10; request++)
                    {
                        int invoked = h.Tools.Invocations.Count;
                        ChatResponse response = exchange == 1
                            ? await ConsumeAsync(turn.GenerateStreamingResponseAsync(cancellationToken: deadline.Token))
                            : await turn.GenerateResponseAsync(cancellationToken: deadline.Token);
                        Assert.AreEqual(invoked, h.Tools.Invocations.Count, "Manual generation invoked tools.");
                        if (turn.PendingToolCalls.Count == 0)
                        {
                            break;
                        }

                        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
                        foreach (ToolCallReference call in turn.PendingToolCalls.ToArray())
                        {
                            FunctionResultContent result = await turn.InvokeToolAsync(call, cancellationToken: deadline.Token);
                            Assert.AreEqual(call.Call.CallId, result.CallId);
                        }
                    }

                    Assert.HasCount(0, turn.PendingToolCalls, "Manual exchange exceeded ten model requests.");
                    if (previous is not null)
                    {
                        h.AssertOutboundHistory(previous, requestIndex);
                    }

                    ConversationTurnCommitResult committed = await turn.CommitAsync(deadline.Token);
                    Assert.HasCount(0, committed.Diagnostics);
                    await h.AssertExchangeAsync(id.Value, previous?.Messages ?? [], turn.Transcript, turn.Responses, priorUsage,
                        grouped: true, journaled: true, turn.TurnId);
                    ConversationData once = await h.LoadAsync(id.Value);
                    IReadOnlyList<UsageRecord> usageOnce = await h.UsageAsync(id);
                    ExecutionReviewRecord reviewOnce = (await h.Journal.GetReviewAsync(turn.TurnId))!;
                    int invokedOnce = h.Tools.Invocations.Count;
                    int requestedOnce = h.Client.Requests.Count;
                    Assert.AreSame(committed, await turn.CommitAsync(deadline.Token));
                    Assert.AreEqual(invokedOnce, h.Tools.Invocations.Count);
                    Assert.AreEqual(requestedOnce, h.Client.Requests.Count);
                    ConversationData twice = await h.LoadAsync(id.Value);
                    Assert.AreEqual(once.UpdatedAt, twice.UpdatedAt);
                    ConversationHarness.AssertMessages(once.Messages, twice.Messages);
                    CollectionAssert.AreEquivalent(usageOnce.Select(u => u.Id).ToArray(), (await h.UsageAsync(id)).Select(u => u.Id).ToArray());
                    ExecutionReviewRecord reviewTwice = (await h.Journal.GetReviewAsync(turn.TurnId))!;
                    Assert.AreEqual(reviewOnce.ExecutionVersion, reviewTwice.ExecutionVersion);
                    Assert.AreEqual(reviewOnce.Snapshots.Count, reviewTwice.Snapshots.Count);
                    Assert.AreEqual(reviewOnce.Attempts.Count, reviewTwice.Attempts.Count);
                    if (recall)
                    {
                        AssertRecall(h, turn.Responses[^1]);
                    }
                    else
                    {
                        AssertWeather(h, turn.Responses[^1], exchange == 0 ? ConversationTools.Today : ConversationTools.Tomorrow);
                    }

                    previous = twice;
                }

                await h.AssertReopenedAsync(previous!);
            }

            Assert.HasCount(3, (await h.Journal.QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: id, Status: ExecutionTurnStatus.Completed, IncludeReviewed: true))).Records);
        });

    public static Task ToolCancellationAsync(Provider provider, string model, bool journaling, bool existing)
        => RunAsync(provider, model, journaling, async h =>
        {
            Guid? id = existing ? await SeedAsync(h) : null;
            ConversationData? baseline = id is null ? null : await h.LoadAsync(id.Value);
            IReadOnlyList<UsageRecord> priorUsage = await h.UsageAsync();
            await h.ReopenAsync();
            int requestIndex = h.Client.Requests.Count;
            using CancellationTokenSource deadline = h.Deadline();
            using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            h.Tools.CancelInsideTool = cancellation.Cancel;
            await using (AsyncServiceScope scope = h.Scope())
            {
                IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
                await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                {
                    if (id is null)
                    {
                        await service.CreateConversationAsync(h.Client, h.First, h.Options(), ConversationHarness.Folder, cancellation.Token);
                    }
                    else
                    {
                        await service.CompleteAsync(id.Value, h.Client, h.First, h.Options(), cancellation.Token);
                    }
                });
            }

            Assert.IsTrue(cancellation.IsCancellationRequested, "Cancellation must originate inside the executable tool.");
            Assert.HasCount(1, h.Tools.Invocations);
            Assert.AreEqual(requestIndex + 1, h.Client.Requests.Count, "Model work continued after tool cancellation.");
            await h.ReopenAsync();
            await AssertUnchangedAsync(h, baseline, priorUsage);
            IReadOnlyList<ExecutionReviewRecord> interrupted = (await h.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Interrupted, IncludeReviewed: true))).Records;
            Assert.AreEqual(journaling ? 1 : 0, interrupted.Count);
            if (journaling)
            {
                ExecutionReviewRecord review = interrupted.Single();
                Assert.AreEqual(TurnInterruptionReason.ToolCancellation, review.InterruptionReason);
                ToolExecutionReview attempt = review.Attempts.Single();
                Assert.AreEqual(ToolObservation.Cancelled, attempt.Observation);
                Assert.AreEqual(h.Tools.Invocations[0].Name, attempt.ToolName);
                Assert.AreEqual(h.Tools.Invocations[0].CallId, attempt.CallId);
                Assert.IsNotNull(attempt.Error);
                Assert.IsTrue(review.Snapshots.Any(s => s.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any(c => c.CallId == attempt.CallId)));
                if (id is null)
                {
                    Assert.IsNull(await h.Store.GetConversationAsync(review.ConversationId!.Value));
                }
            }
        });

    public static Task IncompleteStreamAsync(Provider provider, string model, bool cancel)
        => RunAsync(provider, model, true, async h =>
        {
            Guid id = await SeedAsync(h);
            ConversationData baseline = await h.LoadAsync(id);
            IReadOnlyList<UsageRecord> usage = await h.UsageAsync(id);
            await h.AssertReopenedAsync(baseline);
            using CancellationTokenSource deadline = h.Deadline();
            using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            ChatOptions options = h.Options();
            options.Tools = h.Tools.Functions.OfType<AIFunction>().Where(f => f.Name == "get_location").Cast<AITool>().ToList();
            options.Instructions = "Use get_location to obtain the user's current location. Call the declared function using its exact protocol, with no Markdown, commentary, semicolon, or suffix.";
            List<FunctionCallContent> collected = [];
            await using (AsyncServiceScope scope = h.Scope())
            {
                IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
                await using IAsyncEnumerator<ChatResponseUpdate> stream = service.CompleteStreamingAsync(id, h.Client,
                    new ChatMessage(ChatRole.User, "Get my current location by calling get_location."), options, cancellation.Token).GetAsyncEnumerator(cancellation.Token);
                while (await stream.MoveNextAsync())
                {
                    collected.AddRange(stream.Current.Contents.OfType<FunctionCallContent>());
                    if (collected.Count > 0)
                    {
                        break;
                    }
                }

                Assert.IsTrue(collected.Count > 0, "Expected a live tool call before abandoning the stream.");
                if (cancel)
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                    {
                        while (await stream.MoveNextAsync())
                        {
                        }
                    });
                }
            }

            Assert.HasCount(0, h.Tools.Invocations, "Calls from an incomplete stream were executed.");
            if (!cancel)
            {
                Assert.IsNull(h.Client.Requests[^1].Response, "The observed live stream was exhausted instead of abandoned.");
            }

            await h.ReopenAsync();
            await AssertUnchangedAsync(h, baseline, usage);
            Assert.HasCount(0, (await h.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Interrupted, IncludeReviewed: true))).Records,
                "Legacy streaming unexpectedly allocated a journaled exchange.");
        });

    public static Task AbortAsync(Provider provider, string model)
        => RunAsync(provider, model, false, async h =>
        {
            Guid id = await SeedAsync(h);
            ConversationData baseline = await h.LoadAsync(id);
            IReadOnlyList<UsageRecord> usage = await h.UsageAsync(id);
            await h.AssertReopenedAsync(baseline);
            Guid turnId;
            using CancellationTokenSource deadline = h.Deadline();
            await using (AsyncServiceScope scope = h.Scope())
            {
                await using IConversationTurn turn = await scope.ServiceProvider.GetRequiredService<IConversationService>()
                    .BeginTurnAsync(new ConversationTurnRequest(id, h.First, h.Options()), h.Client, deadline.Token);
                turnId = turn.TurnId;
                await turn.GenerateResponseAsync(cancellationToken: deadline.Token);
                Assert.IsTrue(turn.PendingToolCalls.Count > 0);
                FunctionResultContent result = await turn.InvokeToolAsync(turn.PendingToolCalls[0], cancellationToken: deadline.Token);
                Assert.IsNotNull(result.Result);
                await turn.AbortAsync(cancellationToken: deadline.Token);
                await Assert.ThrowsAsync<InvalidOperationException>(() => turn.CommitAsync(deadline.Token));
            }

            await h.ReopenAsync();
            await AssertUnchangedAsync(h, baseline, usage);
            ExecutionReviewRecord review = (await h.Journal.GetReviewAsync(turnId))!;
            Assert.AreEqual(ExecutionTurnStatus.Interrupted, review.Status);
            Assert.AreEqual(TurnInterruptionReason.ExplicitAbort, review.InterruptionReason);
            ToolExecutionReview attempt = review.Attempts.Single();
            Assert.AreEqual(ToolObservation.Returned, attempt.Observation);
            Assert.IsTrue(attempt.ResultCaptured);
            Assert.AreEqual(JsonSerializer.Serialize(h.Tools.Invocations.Single().Result), JsonSerializer.Serialize(attempt.Result));
            FunctionResultContent evidence = review.Snapshots[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
            Assert.AreEqual(attempt.CallId, evidence.CallId);
            Assert.AreEqual(JsonSerializer.Serialize(attempt.Result), JsonSerializer.Serialize(evidence.Result));
        });

    public static Task NamingAsync()
        => RunAsync(Provider.OpenAI, "gpt-6.1-terra", false, async h =>
        {
            using CancellationTokenSource deadline = h.Deadline();
            Guid id;
            ConversationRenamedEventArgs renamed;
            await using (AsyncServiceScope scope = h.Scope())
            {
                IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
                TaskCompletionSource<ConversationRenamedEventArgs> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                service.ConversationRenamed += (_, args) => completion.TrySetResult(args);
                id = await service.CreateConversationAsync(h.Client, new ChatMessage(ChatRole.User, "Help me plan a short Issaquah hiking trip. Reply with one sentence."),
                    h.Options(false), ConversationHarness.Folder, deadline.Token);
                renamed = await completion.Task.WaitAsync(deadline.Token);
                await ((ConversationService)service).DrainNamingTasksAsync().WaitAsync(deadline.Token);
            }

            Assert.AreEqual(id, renamed.ConversationId);
            SummaryResponse<string> summary = h.Summarizer!.Responses.Single();
            Assert.AreEqual(summary.Response, renamed.Name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(summary.Response));
            Assert.IsTrue(summary.UsageDetails.InputTokenCount > 0 && summary.UsageDetails.OutputTokenCount > 0, "Auto-naming must use live inference.");
            ConversationData stored = await h.LoadAsync(id);
            Assert.AreEqual(summary.Response, stored.Name);
            UsageRecord[] usage = (await h.UsageAsync(id)).ToArray();
            Assert.AreEqual(h.Client.Responses.Count() + 1, usage.Length);
            UsageRecord title = usage.Single(u => u.MessageId is null);
            Assert.AreEqual(summary.ModelId, title.ModelId);
            Assert.AreEqual(summary.ModelInfo?.Name ?? summary.ModelId, title.ModelName);
            Assert.AreEqual(summary.ModelInfo?.Publisher ?? ModelPublishers.Unknown, title.Publisher);
            Assert.AreEqual(summary.ClientMetadata!.ProviderName, title.Provider);
            Assert.AreEqual(summary.UsageDetails.InputTokenCount, (long?)title.InputTokens);
            Assert.AreEqual(summary.UsageDetails.OutputTokenCount, (long?)title.OutputTokens);
            Assert.AreEqual(summary.UsageDetails.CachedInputTokenCount, (long?)title.CachedInputTokens);
            Assert.AreEqual(summary.UsageDetails.ReasoningTokenCount, (long?)title.ReasoningTokens);
            Assert.IsFalse(usage.Where(u => u.MessageId is not null).Any(u => u.TurnId == title.TurnId));
            await h.AssertReopenedAsync(stored);
        }, naming: true);

    private static async Task RunAsync(Provider provider, string model, bool journaling, Func<ConversationHarness, Task> run, bool naming = false)
    {
        await using ConversationHarness harness = new(provider, model, await ConversationModels.CreateAsync(provider, model), journaling, naming);
        try
        {
            await run(harness);
        }
        catch (Exception error)
        {
            await harness.DiagnoseAsync(error);
            throw;
        }
    }

    private static async Task<Guid> SeedAsync(ConversationHarness h)
    {
        using CancellationTokenSource deadline = h.Deadline();
        await using AsyncServiceScope scope = h.Scope();
        ChatOptions options = h.Options(false);
        options.Instructions = "Answer the user briefly in plain text.";
        return await scope.ServiceProvider.GetRequiredService<IConversationService>().CreateConversationAsync(h.Client,
            new ChatMessage(ChatRole.User, "Reply with the word READY."), options, ConversationHarness.Folder, deadline.Token);
    }

    private static async Task AssertUnchangedAsync(ConversationHarness h, ConversationData? baseline, IReadOnlyList<UsageRecord> usage)
    {
        IReadOnlyList<UsageRecord> after = await h.UsageAsync();
        CollectionAssert.AreEquivalent(usage.Select(u => JsonSerializer.Serialize(u)).ToArray(), after.Select(u => JsonSerializer.Serialize(u)).ToArray());
        if (baseline is null)
        {
            Assert.HasCount(0, await h.Store.GetConversationsAsync(new ConversationQuery()));
        }
        else
        {
            ConversationData stored = await h.LoadAsync(baseline.Id);
            Assert.AreEqual(baseline.UpdatedAt, stored.UpdatedAt);
            Assert.AreEqual(baseline.Path, stored.Path);
            ConversationHarness.AssertMessages(baseline.Messages, stored.Messages);
        }
    }

    private static ChatMessage[] AutomaticTranscript(ChatMessage user, IReadOnlyList<ChatResponse> responses, ConversationTools tools)
    {
        List<ChatMessage> expected = [user];
        foreach (ChatResponse response in responses)
        {
            expected.AddRange(response.Messages);
            foreach (FunctionCallContent call in Calls(response))
            {
                expected.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, tools.Invocations.Last(i => i.CallId == call.CallId).Result)]));
            }
        }

        return expected.ToArray();
    }

    private static FunctionCallContent[] Calls(ChatResponse response) => response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToArray();

    private static async Task<ChatResponse> ConsumeAsync(IAsyncEnumerable<ChatResponseUpdate> stream)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in stream)
        {
            updates.Add(update);
        }

        Assert.IsTrue(updates.Count > 0, "Live stream returned no updates.");
        return updates.ToChatResponseWithRawRepresentation();
    }

    private static void AssertWeather(ConversationHarness h, ChatResponse response, string date)
    {
        Assert.IsTrue(h.Tools.Invocations.Any(i => i.Name == "weather_info" && i.Arguments.GetProperty("date").GetString() == date), "Weather tool was not executed for the requested date.");
        StringAssert.Contains(response.Text, date == ConversationTools.Today ? "cloudy" : "sunny", StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(response.Text, date == ConversationTools.Today ? "16" : "21");
        if (date == ConversationTools.Today)
        {
            Assert.IsTrue(h.Tools.Invocations.Any(i => i.Name == "get_location"));
            Assert.IsTrue(h.Tools.Invocations.Any(i => i.Name == "get_datetime"));
        }
    }

    private static void AssertRecall(ConversationHarness h, ChatResponse response)
    {
        Assert.HasCount(0, Calls(response));
        foreach (string code in new[] { h.TripCode, h.Tools.TodayReceipt, h.Tools.TomorrowReceipt })
        {
            StringAssert.Contains(response.Text, code);
        }
    }
}
