using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Providers.AnthropicTestSupport;

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationServiceUsageTests
{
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
