using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Providers.AnthropicTestSupport;
using static Simulacrum.AI.Tests.Utilities.AnthropicStreamTestSupport;

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationServiceUsageTests
{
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
        Guid id = harness.SeedConversation("saved name", [Chat.User("baseline question"), priorAssistant], "/saved");
        ConversationData before = (await harness.Store.GetConversationAsync(id))!;
        ConversationMetadata metadata = (await harness.GetMetadata(id))!;
        Queue<string> streams = new([IncompleteStream(stage), CompleteStream("recovered answer")]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using var client = ChatClient(handler);
        List<ChatResponseUpdate> partial = [];
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => Collect(
            harness.Service.CompleteStreamingAsync(id, client, Chat.User("interrupted question")), partial));

        AssertPrematureEof(failure, client.ModelInfo);
        AssertPartialUpdates(partial, stage >= 3 ? "partial" : "");
        ConversationData afterFailure = (await harness.Store.GetConversationAsync(id))!;
        CollectionAssert.AreEqual(before.Messages.ToArray(), afterFailure.Messages.ToArray());
        Assert.AreEqual("preserved", afterFailure.Messages[1].AdditionalProperties!["saved_property"]);
        Assert.AreEqual(metadata, await harness.GetMetadata(id));
        Assert.IsEmpty(harness.Store.UsageRecords);
        Assert.HasCount(1, handler.Requests);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, Chat.User("recovery question"))) { }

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
            await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, Chat.User("hi"))) { }
        }
        else
        {
            await harness.Service.CompleteAsync(id, client, Chat.User("hi"));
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
