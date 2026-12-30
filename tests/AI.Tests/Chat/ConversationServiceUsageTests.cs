using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.AnthropicStreamTestSupport;
using Responses = Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;
using GoogleUsage = Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationServiceUsageTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GoogleCompletion_PersistsNormalizedOutputAndReasoningUsageOnce(bool streaming)
    {
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        Guid id = harness.SeedConversation();
        using ScriptedHttpHandler handler = GoogleUsage.Handler(streaming,
            GoogleUsage.Envelope(GoogleUsage.PartsCandidate("STOP",
                [GoogleUsage.TextPart("answer"), GoogleUsage.TextPart("thinking", thought: true)]),
                usage: GoogleUsage.Usage(8, 8, 40, thoughts: 24)));
        using var client = GoogleUsage.ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        if (streaming)
        {
            await foreach (ChatResponseUpdate update in harness.Service.CompleteStreamingAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("hi")))
                updates.Add(update);
        }
        else
        {
            IReadOnlyList<ChatResponse> responses = await harness.Service.CompleteAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("hi"));
            Assert.HasCount(1, responses);
            GoogleUsage.AssertUsage(responses.Single().Usage, 8, 32, 40);
            Assert.AreEqual(24L, responses.Single().Usage!.ReasoningTokenCount);
        }

        ConversationData saved = (await harness.Store.GetConversationAsync(id))!;
        Assert.HasCount(2, saved.Messages);
        Assert.AreEqual("hi", saved.Messages[0].Text);
        Assert.AreEqual("answer", saved.Messages[1].Text);
        Assert.AreEqual("thinking", saved.Messages[1].Contents.OfType<TextReasoningContent>().Single().Text);
        Assert.HasCount(1, harness.Store.UsageRecords);
        UsageRecord usage = harness.Store.UsageRecords.Single();
        Assert.AreEqual(8, usage.InputTokens);
        Assert.AreEqual(32, usage.OutputTokens);
        Assert.AreEqual(24, usage.ReasoningTokens);
        Assert.AreEqual(3, usage.CachedInputTokens);
        Assert.AreEqual(id, usage.ConversationId);
        Assert.AreEqual(Guid.Parse(saved.Messages[1].MessageId!), usage.MessageId);
        if (streaming)
        {
            UsageDetails terminal = updates.SelectMany(update => update.Contents).OfType<UsageContent>().Single().Details;
            GoogleUsage.AssertUsage(terminal, 8, 32, 40);
            Assert.AreEqual(24L, terminal.ReasoningTokenCount);
        }
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(0, harness.Summarizer.CallCount);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(8)]
    [DataRow(9)]
    public async Task OpenAIResponsesPrematureEof_PreservesStoredMessagesMetadataAndUsageThenRecovers(int stage)
    {
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        ChatMessage priorAssistant = new(ChatRole.Assistant, "saved answer")
        {
            AdditionalProperties = new() { ["saved_property"] = "preserved" }
        };
        Guid id = harness.SeedConversation("saved name", [global::Simulacrum.AI.Tests.Chat.Chat.User("saved question"), priorAssistant], "/saved");
        Queue<string> streams = new([Responses.CompleteStream("baseline answer"), Responses.PrematureStream(stage),
            Responses.CompleteStream("recovered answer")]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(Responses.SseResponse(streams.Dequeue())));
        using HttpClient http = new(handler);
        using var client = Responses.Client(http);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("baseline question"))) { }
        ConversationData before = (await harness.Store.GetConversationAsync(id))!;
        ConversationMetadata metadata = (await harness.GetMetadata(id))!;
        UsageRecord[] priorUsage = harness.Store.UsageRecords.ToArray();
        Assert.HasCount(4, before.Messages);
        Assert.HasCount(1, priorUsage);
        List<ChatResponseUpdate> partial = [];
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Responses.Collect(
            harness.Service.CompleteStreamingAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("interrupted question")), partial));

        Responses.AssertPrematureEof(failure, client.ModelInfo);
        Responses.AssertPrematureUpdates(partial, stage);
        ConversationData afterFailure = (await harness.Store.GetConversationAsync(id))!;
        CollectionAssert.AreEqual(before.Messages.ToArray(), afterFailure.Messages.ToArray());
        Assert.AreEqual("preserved", afterFailure.Messages[1].AdditionalProperties!["saved_property"]);
        Assert.AreEqual(before.CreatedAt, afterFailure.CreatedAt);
        Assert.AreEqual(before.UpdatedAt, afterFailure.UpdatedAt);
        Assert.AreEqual(metadata, await harness.GetMetadata(id));
        CollectionAssert.AreEqual(priorUsage, harness.Store.UsageRecords.ToArray());
        Assert.HasCount(2, handler.Requests);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("recovery question"))) { }

        ConversationData recovered = (await harness.Store.GetConversationAsync(id))!;
        Assert.HasCount(6, recovered.Messages);
        CollectionAssert.AreEqual(before.Messages.ToArray(), recovered.Messages.Take(4).ToArray());
        Assert.AreEqual("recovery question", recovered.Messages[4].Text);
        Assert.AreEqual("recovered answer", recovered.Messages[5].Text);
        Assert.IsTrue(recovered.UpdatedAt > metadata.UpdatedAt);
        Assert.AreEqual(metadata.Name, recovered.Name);
        Assert.AreEqual(metadata.Path, recovered.Path);
        Assert.AreEqual(metadata.CreatedAt, recovered.CreatedAt);
        Assert.AreEqual("preserved", recovered.Messages[1].AdditionalProperties!["saved_property"]);
        Assert.HasCount(2, harness.Store.UsageRecords);
        Assert.AreSame(priorUsage[0], harness.Store.UsageRecords[0]);
        UsageRecord usage = harness.Store.UsageRecords[1];
        Assert.AreEqual(id, usage.ConversationId);
        Assert.AreEqual(Guid.Parse(recovered.Messages[5].MessageId!), usage.MessageId);
        Assert.AreEqual(10, usage.InputTokens);
        Assert.AreEqual(2, usage.OutputTokens);
        Assert.AreEqual(0, usage.CachedInputTokens);
        Assert.AreEqual(1, usage.ReasoningTokens);
        Assert.HasCount(3, handler.Requests);
        string request = handler.Requests[2].Body!;
        foreach (string retained in new[] { "saved question", "saved answer", "baseline question", "baseline answer", "recovery question" })
            StringAssert.Contains(request, retained);
        foreach (string interrupted in new[] { "interrupted question", "partial", "thinking", "declined", "function_call", "search_call" })
            Assert.IsFalse(request.Contains(interrupted, StringComparison.Ordinal), $"Recovery must exclude {interrupted}.");
        Assert.AreEqual(0, harness.Summarizer.CallCount);
        Assert.IsEmpty(streams);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    public async Task AnthropicPrematureEof_PreservesStorageAndRecordsUsageOnlyAfterRecovery(int stage)
    {
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        ChatMessage priorAssistant = new(ChatRole.Assistant, "baseline answer");
        priorAssistant.AdditionalProperties = new() { ["saved_property"] = "preserved" };
        Guid id = harness.SeedConversation("saved name", [global::Simulacrum.AI.Tests.Chat.Chat.User("baseline question"), priorAssistant], "/saved");
        ConversationData before = (await harness.Store.GetConversationAsync(id))!;
        ConversationMetadata metadata = (await harness.GetMetadata(id))!;
        Queue<string> streams = new([IncompleteStream(stage), CompleteStream("recovered answer")]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using var client = ChatClient(handler);
        List<ChatResponseUpdate> partial = [];
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(
            harness.Service.CompleteStreamingAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("interrupted question"), Budget()), partial));

        AssertPrematureEof(failure, client.ModelInfo);
        AssertPartialUpdates(partial, stage >= 3 ? "partial" : "");
        ConversationData afterFailure = (await harness.Store.GetConversationAsync(id))!;
        CollectionAssert.AreEqual(before.Messages.ToArray(), afterFailure.Messages.ToArray());
        Assert.AreEqual("preserved", afterFailure.Messages[1].AdditionalProperties!["saved_property"]);
        Assert.AreEqual(metadata, await harness.GetMetadata(id));
        Assert.IsEmpty(harness.Store.UsageRecords);
        Assert.HasCount(1, handler.Requests);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("recovery question"), Budget())) { }

        ConversationData recovered = (await harness.Store.GetConversationAsync(id))!;
        Assert.HasCount(4, recovered.Messages, "The successful user and assistant messages must each persist once.");
        CollectionAssert.AreEqual(before.Messages.ToArray(), recovered.Messages.Take(2).ToArray());
        Assert.AreEqual("recovery question", recovered.Messages[2].Text);
        Assert.AreEqual("recovered answer", recovered.Messages[3].Text);
        Assert.IsTrue(recovered.UpdatedAt > metadata.UpdatedAt);
        Assert.AreEqual(metadata.Name, recovered.Name);
        Assert.AreEqual(metadata.Path, recovered.Path);
        Assert.AreEqual(metadata.CreatedAt, recovered.CreatedAt);
        Assert.HasCount(1, harness.Store.UsageRecords);
        UsageRecord usage = harness.Store.UsageRecords.Single();
        Assert.AreEqual(id, usage.ConversationId);
        Assert.AreEqual(Guid.Parse(recovered.Messages[3].MessageId!), usage.MessageId);
        Assert.AreEqual(35, usage.InputTokens);
        Assert.AreEqual(99, usage.OutputTokens);
        Assert.AreEqual(3, usage.CachedInputTokens);
        Assert.AreEqual(11, usage.ReasoningTokens);
        Assert.HasCount(2, handler.Requests);
        string request = handler.Requests[1].Body!;
        StringAssert.Contains(request, "baseline question");
        StringAssert.Contains(request, "baseline answer");
        StringAssert.Contains(request, "recovery question");
        Assert.IsFalse(request.Contains("interrupted question", StringComparison.Ordinal));
        Assert.IsFalse(request.Contains("partial", StringComparison.Ordinal));
        Assert.AreEqual(0, harness.Summarizer.CallCount);
        Assert.IsEmpty(streams);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnthropicCompletion_PersistsNormalizedCacheAndReasoningUsageOnce(bool streaming)
    {
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        Guid id = harness.SeedConversation();
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(MessageStream(CanonicalStartUsage, """{"output_tokens":99}"""))
            : ScriptedHttpHandler.JsonResponse(MessageResponse(CanonicalUsage))));
        using var client = ChatClient(handler);

        if (streaming)
        {
            await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("hi"), Budget())) { }
        }
        else
        {
            await harness.Service.CompleteAsync(id, client, global::Simulacrum.AI.Tests.Chat.Chat.User("hi"), Budget());
        }

        Assert.HasCount(1, harness.Store.UsageRecords);
        UsageRecord usage = harness.Store.UsageRecords.Single();
        Assert.AreEqual(35, usage.InputTokens);
        Assert.AreEqual(99, usage.OutputTokens);
        Assert.AreEqual(3, usage.CachedInputTokens);
        Assert.AreEqual(11, usage.ReasoningTokens);
        Assert.AreEqual(id, usage.ConversationId);
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(0, harness.Summarizer.CallCount);
    }
}
