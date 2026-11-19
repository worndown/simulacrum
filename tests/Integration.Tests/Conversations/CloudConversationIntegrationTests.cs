namespace Simulacrum.AI.Integration.Tests.Conversations;

[TestClass]
[TestCategory("ConversationIntegration")]
[TestCategory("CloudIntegration")]
public sealed class CloudConversationIntegrationTests
{
    [TestMethod]
    [DynamicData(nameof(ConversationModels.CloudAutomatic), typeof(ConversationModels))]
    public Task AutomaticTools_ReopenAndRecall(Provider provider, string model, bool journaling)
        => ConversationScenarios.AutomaticAsync(provider, model, journaling);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.Cloud), typeof(ConversationModels))]
    public Task CallerManagedStreaming_ReopenAndRecall(Provider provider, string model)
        => ConversationScenarios.StreamingAsync(provider, model);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.Cloud), typeof(ConversationModels))]
    public Task GroupedJournaledTurns_ReopenAndRecall(Provider provider, string model)
        => ConversationScenarios.GroupedAsync(provider, model);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.CloudCancellation), typeof(ConversationModels))]
    public Task ToolCancellation_RollsBackHistoryAndUsage(Provider provider, string model, bool journaling, bool existing)
        => ConversationScenarios.ToolCancellationAsync(provider, model, journaling, existing);

    [TestMethod]
    [DynamicData(nameof(ConversationModels.CloudStreams), typeof(ConversationModels))]
    public Task IncompleteStream_DiscardsMessagesAndCalls(Provider provider, string model, bool cancel)
        => ConversationScenarios.IncompleteStreamAsync(provider, model, cancel);

    [TestMethod]
    public Task AbortedManualTurn_RetainsToolEvidence() => ConversationScenarios.AbortAsync(Provider.OpenAI, "gpt-6.1-terra");

    [TestMethod]
    public Task AutoNaming_PersistsTitleAndSeparateUsage() => ConversationScenarios.NamingAsync();
}
