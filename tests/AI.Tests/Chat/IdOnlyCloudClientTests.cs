using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Core.Tests.Converters;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class IdOnlyCloudClientTests
{
    [TestMethod]
    [DataRow("Responses", false)]
    [DataRow("Responses", true)]
    [DataRow("Completions", false)]
    [DataRow("Completions", true)]
    [DataRow("Messages", false)]
    [DataRow("Messages", true)]
    [DataRow("Google", false)]
    [DataRow("Google", true)]
    public async Task TitleRequests_ForwardBudgetAndRetainOptionalDiagnostics(string adapter, bool withDescriptor)
    {
        ModelInfo? descriptor = withDescriptor ? new(CloudRequestTests.ModelId) { Name = "Display name", Publisher = "Publisher" } : null;
        using ScriptedHttpHandler handler = TitleHandler(adapter);
        using IChatClient client = CloudRequestTests.CreateClient(adapter, handler, descriptor);
        ChatOptions options = new() { MaxOutputTokens = 321 };
        ISummarizer summarizer = client.CreateSummarizer(options);
        options.MaxOutputTokens = 999;

        SummaryResponse<string> summary = await summarizer.GenerateConversationNameAsync(Chat.User("Hello"));

        Assert.AreEqual("Generated title", summary.Response);
        Assert.AreEqual(CloudRequestTests.ModelId, summary.ModelId);
        Assert.AreSame(descriptor, summary.ModelInfo);
        Assert.IsNotNull(summary.ClientMetadata);
        Assert.AreEqual(CloudRequestTests.ModelId, summary.ClientMetadata.DefaultModelId);
        Assert.IsNotNull(summary.ClientMetadata.ProviderUri);
        Assert.HasCount(1, handler.Requests);
        AssertTitleRequest(adapter, handler.Requests.Single().Body!);
    }

    [TestMethod]
    [DataRow("Responses")]
    [DataRow("Completions")]
    [DataRow("Messages")]
    [DataRow("Google")]
    public async Task AutoNaming_PersistsIdAndHostWithoutDescriptor(string adapter)
    {
        using ScriptedHttpHandler handler = TitleHandler(adapter);
        using IChatClient titleClient = CloudRequestTests.CreateClient(adapter, handler);
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(
            summarizerOverride: titleClient.CreateSummarizer(new() { MaxOutputTokens = 321 }));
        Guid id = harness.SeedConversation();
        FakeChatClient chatClient = new FakeChatClient().RespondWith(Chat.AssistantText("answer"));

        await harness.Service.CompleteAsync(id, chatClient, Chat.User("Hello"));
        await harness.Service.DrainNamingTasksAsync();

        Assert.AreEqual("Generated title", (await harness.GetMetadata(id))!.Name);
        UsageRecord titleUsage = harness.Store.UsageRecords.Single(record => record.ModelId == CloudRequestTests.ModelId);
        Assert.AreEqual(((ChatClientMetadata)titleClient.GetService(typeof(ChatClientMetadata))!).ProviderName, titleUsage.Provider);
        Assert.AreEqual(CloudRequestTests.ModelId, titleUsage.ModelName);
        Assert.AreEqual(ModelPublishers.Unknown, titleUsage.Publisher);
        Assert.HasCount(2, harness.Store.UsageRecords);
        AssertTitleRequest(adapter, handler.Requests.Single().Body!);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConversationUsage_UsesRequestIdWhenResponseAndDescriptorMetadataAreAbsent(bool streaming)
    {
        using ConversationServiceHarness harness = ConversationServiceHarness.Create(withSummarizer: false);
        Guid id = harness.SeedConversation();
        FakeChatClient client = new() { ProviderName = "Azure", DefaultModelId = CloudRequestTests.ModelId };
        if (streaming) client.StreamWith(new(ChatRole.Assistant, "answer"), new(ChatRole.Assistant, [new UsageContent(new() { InputTokenCount = 7 })]) { FinishReason = ChatFinishReason.Stop });
        else client.RespondWith(new ChatResponse(new ChatMessage(ChatRole.Assistant, "answer")) { Usage = new() { InputTokenCount = 7 } });

        if (streaming)
        {
            await foreach (ChatResponseUpdate _ in harness.Service.CompleteStreamingAsync(id, client, Chat.User("Hello"))) { }
        }
        else
        {
            await harness.Service.CompleteAsync(id, client, Chat.User("Hello"));
        }

        UsageRecord usage = harness.Store.UsageRecords.Single();
        Assert.AreEqual("Azure", usage.Provider);
        Assert.AreEqual(CloudRequestTests.ModelId, usage.ModelId);
        Assert.AreEqual(CloudRequestTests.ModelId, usage.ModelName);
        Assert.AreEqual(ModelPublishers.Unknown, usage.Publisher);
        Assert.AreEqual(7, usage.InputTokens);
    }

    private static ScriptedHttpHandler TitleHandler(string adapter) => new(async (_, _) =>
    {
        HttpResponseMessage response = CloudRequestTests.Success(adapter, false);
        string body = (await response.Content.ReadAsStringAsync()).Replace("\"ok\"", "\"Generated title\"")
            .Replace("test-model", CloudRequestTests.ModelId).Replace("gemini-test", CloudRequestTests.ModelId);
        response.Content.Dispose();
        response.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return response;
    });

    private static void AssertTitleRequest(string adapter, string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        JsonElement settings = adapter == "Google" ? root.GetProperty("generationConfig") : root;
        string budget = adapter switch { "Responses" => "max_output_tokens", "Completions" => "max_completion_tokens", "Google" => "maxOutputTokens", _ => "max_tokens" };
        Assert.AreEqual(321, settings.GetProperty(budget).GetInt32());
        foreach (string name in new[] { "reasoning", "reasoning_effort", "thinking", "output_config", "thinkingConfig" })
            Assert.IsFalse(settings.TryGetProperty(name, out _));
    }
}
