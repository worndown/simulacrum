namespace Simulacrum.AI.Integration.Tests.Conversations;

[TestClass]
[DoNotParallelize]
[TestCategory("ConversationIntegration")]
[TestCategory("NativeIntegration")]
public sealed class NativeConversationIntegrationTests
{
    [TestMethod]
    [DynamicData(nameof(ConversationModels.NativeAutomatic), typeof(ConversationModels))]
    public Task AutomaticTools_ReopenAndRecall(Provider provider, string model, bool journaling)
        => ConversationScenarios.AutomaticAsync(provider, model, journaling);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.Native), typeof(ConversationModels))]
    public Task CallerManagedStreaming_ReopenAndRecall(Provider provider, string model)
        => ConversationScenarios.StreamingAsync(provider, model);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.Native), typeof(ConversationModels))]
    public Task GroupedJournaledTurns_ReopenAndRecall(Provider provider, string model)
        => ConversationScenarios.GroupedAsync(provider, model);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.NativeCancellation), typeof(ConversationModels))]
    public Task ToolCancellation_RollsBackHistoryAndUsage(Provider provider, string model, bool journaling, bool existing)
        => ConversationScenarios.ToolCancellationAsync(provider, model, journaling, existing);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.NativeStreams), typeof(ConversationModels))]
    public Task IncompleteStream_DiscardsMessagesAndCalls(Provider provider, string model, bool cancel)
        => ConversationScenarios.IncompleteStreamAsync(provider, model, cancel);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.Native), typeof(ConversationModels))]
    public Task AbortedManualTurn_RetainsToolEvidence(Provider provider, string model)
        => ConversationScenarios.AbortAsync(provider, model);
}
