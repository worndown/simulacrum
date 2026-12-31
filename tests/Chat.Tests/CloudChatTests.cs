using Chat;
using Microsoft.Extensions.AI;
using Simulacrum.AI.LLama.Tests;

namespace Simulacrum.AI.Chat.Tests;

[TestClass]
public sealed class CloudChatTests
{
    [TestMethod]
    public void Candidates_PreserveConfirmedAndUnknownRecords()
    {
        ModelInfo confirmed = new("duplicate") { Capabilities = new() { Chat = true } };
        ModelInfo unknown = new("duplicate");
        ModelInfo excluded = new("embedding") { Capabilities = new() { Chat = false, Embeddings = true } };
        CollectionAssert.AreEqual(new[] { confirmed, unknown }, ChatModelCatalog.GetCandidates([confirmed, unknown, excluded]));
        StringAssert.Contains(ChatModelCatalog.Describe(unknown), "chat support unknown");
        StringAssert.Contains(ChatModelCatalog.Describe(confirmed), "chat support confirmed");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ManualAzure_RestartsWithoutDiscoveryAndPreservesProtocolAndBudget(bool streaming)
    {
        using GgufTestFiles files = new();
        using CapturedConsole console = new();
        ChatSettingsStore store = Store(files);
        SampleProviderFactory factory = new() { DiscoveryFailure = new NotSupportedException("No Azure catalog.") };
        Assert.AreEqual(0, await Run(["config", "--provider", "azure", "--model", "Arbitrary-Deployment", "--api-key", "secret",
            "--endpoint", "https://azure.test/", "--chat-protocol", "messages", "--max-output-tokens", "777"], store, factory));
        ChatSettings saved = (await store.LoadAsync())!;
        Assert.AreEqual("Arbitrary-Deployment", saved.ModelId);
        Assert.AreEqual(ChatProtocol.Messages, saved.ChatProtocol);
        Assert.AreEqual(777, saved.MaxOutputTokens);
        Assert.AreEqual(0, await Run(["config"], store, factory, "", "", "", "", ""));
        SampleProviderFactory restarted = new() { DiscoveryFailure = factory.DiscoveryFailure };
        Assert.AreEqual(0, await Run(streaming ? ["run", "--stream", "--generate-title"] : ["run", "--generate-title"], store, restarted,
            "hello", "follow-up", "/new", "new chat", "/exit"));
        Assert.AreEqual(0, factory.DiscoveryCalls + restarted.DiscoveryCalls);
        CollectionAssert.AreEqual(new[] { "Arbitrary-Deployment" }, restarted.ManualIds);
        Assert.AreEqual(ChatProtocol.Messages, restarted.ConnectionOptions.Single().ChatProtocol);
        Assert.HasCount(5, restarted.Client.Requests);
        Assert.IsTrue(restarted.Client.Requests.All(request => request.Options?.MaxOutputTokens == 777 &&
            request.Options.Reasoning is null && request.Options.ResponseFormat is null));
        Assert.AreEqual(2, restarted.Client.Requests.Count(request => request.Options?.Instructions is not null));
        Assert.AreEqual(string.Empty, console.Error.ToString());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public async Task AzurePicker_UsesProjectEnvironmentAndKeepsManualFallbackAndRestart(bool discoveryFails)
    {
        string? previous = Environment.GetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT");
        try
        {
            Environment.SetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT", "https://foundry.test/api/projects/chat");
            using GgufTestFiles files = new();
            using CapturedConsole console = new();
            SampleProviderFactory factory = new()
            {
                CloudModels = [new("discovered-deployment") { Name = "Underlying model" }],
                DiscoveryFailure = discoveryFails ? new InvalidOperationException("Install Azure CLI and run az login.") : null
            };
            ChatSettingsStore store = Store(files);
            Assert.AreEqual(0, await Run(["config", "--provider", "azure", "--api-key", "secret", "--endpoint", "https://inference.test/",
                "--chat-protocol", "responses"], store, factory, discoveryFails ? "manual-deployment" : "1"));
            Assert.AreEqual(1, factory.DiscoveryCalls);
            CloudProviderOptions discoveryOptions = factory.ConnectionOptions.Single();
            Assert.AreEqual(new Uri("https://foundry.test/api/projects/chat"), discoveryOptions.FoundryProjectEndpoint);
            Assert.AreEqual(new Uri("https://inference.test/"), discoveryOptions.Endpoint);
            ChatSettings saved = (await store.LoadAsync())!;
            Assert.AreEqual(discoveryFails ? "manual-deployment" : "discovered-deployment", saved.ModelId);
            if (discoveryFails) StringAssert.Contains(console.Error.ToString(), "manual model or deployment ID");

            Environment.SetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT", "invalid-project-that-must-not-be-read");
            SampleProviderFactory restarted = new() { DiscoveryFailure = new InvalidOperationException("Must not authenticate.") };
            Assert.AreEqual(0, await Run(["run"], store, restarted, "hello", "/exit"));
            Assert.AreEqual(0, restarted.DiscoveryCalls);
            Assert.IsNull(restarted.ConnectionOptions.Single().FoundryProjectEndpoint);
            Assert.AreEqual(saved.ModelId, restarted.Client.Model!.Id);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FOUNDRY_PROJECT_ENDPOINT", previous);
        }
    }

    [TestMethod]
    public async Task Picker_ConnectsBeforeDiscoveryAndPersistsSelectedDuplicate()
    {
        using GgufTestFiles files = new();
        using CapturedConsole console = new();
        ModelInfo selected = new("same-id") { Name = "Second entry" };
        SampleProviderFactory factory = new()
        {
            CloudModels = [new("same-id") { Name = "First entry", Capabilities = new() { Chat = true } }, selected,
                new("excluded") { Capabilities = new() { Chat = false } }]
        };
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(["config", "--provider", "openai"], store, factory, "secret", "https://host.test/v1/", "chat-completions", "2"));
        Assert.AreEqual(1, factory.DiscoveryCalls);
        Assert.AreEqual("secret", factory.ConnectionOptions.Single().ApiKey);
        Assert.AreEqual(new Uri("https://host.test/v1/"), factory.ConnectionOptions.Single().Endpoint);
        string output = console.Output.ToString();
        Assert.IsLessThan(output.IndexOf("Chat candidates", StringComparison.Ordinal), output.IndexOf("API key:", StringComparison.Ordinal));
        StringAssert.Contains(output, "1. same-id: First entry (chat support confirmed)");
        StringAssert.Contains(output, "2. same-id: Second entry (chat support unknown)");
        Assert.IsFalse(output.Contains("excluded", StringComparison.Ordinal));
        Assert.AreEqual(selected, (await store.LoadAsync())!.Model);
        Assert.AreEqual(0, await Run(["run"], store, factory, "hello", "/exit"));
        Assert.AreEqual(selected, factory.Client.Model);
        Assert.IsEmpty(factory.ManualIds);
        Assert.AreEqual(1, factory.DiscoveryCalls);
        Assert.IsNull(factory.Client.Requests.Single().Options);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Picker_EmptyOrUnavailable_AllowsManualId(bool unavailable)
    {
        using GgufTestFiles files = new();
        using CapturedConsole console = new();
        SampleProviderFactory factory = new() { DiscoveryFailure = unavailable ? new NotSupportedException("Unconfigured Azure discovery.") : null };
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(["config", "--provider", "azure", "--api-key", "secret", "--endpoint", "https://azure.test/",
            "--chat-protocol", "responses"], store, factory, "manual:123"));
        Assert.AreEqual("123", (await store.LoadAsync())!.ModelId);
        Assert.IsNull((await store.LoadAsync())!.Model);
        StringAssert.Contains(console.Output.ToString(), "manual model or deployment ID");
        Assert.IsTrue(factory.Providers.All(provider => provider.DisposeCalls == 1));
    }

    [TestMethod]
    [DataRow("anthropic", null)]
    [DataRow("azure", "messages")]
    public async Task Messages_MissingBudget_ProvidesConfigurationFeedback(string provider, string? protocol)
    {
        using GgufTestFiles files = new();
        using CapturedConsole console = new();
        List<string> args = ["config", "--provider", provider, "--model", "manual-id", "--api-key", "secret", "--endpoint", "https://host.test/"];
        if (protocol is not null)
        {
            args.AddRange(["--chat-protocol", protocol]);
        }

        ChatSettingsStore store = Store(files);
        SampleProviderFactory factory = new();
        Assert.AreEqual(1, await Run(args.ToArray(), store, factory));
        StringAssert.Contains(console.Error.ToString(), "--max-output-tokens <positive-tokens>");
        Assert.IsNull(await store.LoadAsync());
        Assert.AreEqual(0, factory.DiscoveryCalls);
        await store.SaveAsync(new() { Provider = Provider.Anthropic, ModelId = "saved-id", ApiKey = "secret" });
        Assert.AreEqual(1, await Run(["run", "--generate-title"], store, factory));
        Assert.IsEmpty(factory.Client.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OrdinaryCloudOptions_ContainOnlyRequestedSettings(bool streaming)
    {
        Assert.IsNull(ChatApplication.CreateTurnOptions(Provider.OpenAI, streaming));
        ChatOptions options = ChatApplication.CreateTurnOptions(Provider.OpenAI, streaming, 123)!;
        Assert.AreEqual(123, options.MaxOutputTokens);
        Assert.IsNull(options.Reasoning);
        Assert.IsNull(options.ResponseFormat);
        Assert.IsNull(options.Temperature);
    }

    private static ChatSettingsStore Store(GgufTestFiles files) => new(Path.Combine(files.DirectoryPath, "settings.json"));

    private static Task<int> Run(string[] args, ChatSettingsStore store, SampleProviderFactory factory, params string?[] input)
    {
        Queue<string?> lines = new(input);
        return ChatApplication.RunAsync(args, store, factory, () => lines.TryDequeue(out string? line) ? line : null);
    }
}
