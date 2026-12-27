using Chat;

namespace Simulacrum.AI.Chat.Tests;

[TestClass]
public sealed class ChatSettingsTests
{
    [TestMethod]
    public async Task SettingsStore_CloudJson_RemainsValid()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chat-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "settings.json");
            File.WriteAllText(path, """{"provider":"OpenAI","modelId":"gpt-5.4-mini","apiKey":"secret"}""");
            ChatSettings settings = ChatSettingsValidator.Normalize((await new ChatSettingsStore(path).LoadAsync())!);
            Assert.IsEmpty(ChatSettingsValidator.Validate(settings));
            Assert.IsNull(settings.ModelsDirectoryPath);
            Assert.IsNull(settings.ContextSize);
            Assert.IsNull(settings.GpuLayerCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ModelCatalog_ParsesLLamaCaseInsensitively()
    {
        Assert.IsTrue(ChatModelCatalog.TryParseProvider("LLama", out Provider provider));
        Assert.AreEqual(Provider.LLama, provider);
        Assert.IsNull(ChatApplication.CreateTurnOptions(provider, streaming: true)!.Reasoning);
        Assert.IsNull(ChatApplication.CreateTurnOptions(Provider.OpenAI, streaming: false));
    }

    [TestMethod]
    public async Task SettingsStore_RoundTripsJson()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chat-tests-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "settings.json");
        ChatSettingsStore store = new(path);
        ChatSettings settings = new()
        {
            Provider = Provider.OpenAI,
            ModelId = "gpt-5.4-mini",
            ApiKey = "secret",
            Endpoint = "https://example.test"
        };

        await store.SaveAsync(settings);
        ChatSettings? loaded = await store.LoadAsync();

        Assert.IsNotNull(loaded);
        Assert.AreEqual(settings.Provider, loaded.Provider);
        Assert.AreEqual(settings.ModelId, loaded.ModelId);
        Assert.AreEqual(settings.ApiKey, loaded.ApiKey);
        Assert.AreEqual(settings.Endpoint, loaded.Endpoint);

        Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public void Validate_AzureWithoutEndpoint_Fails()
    {
        ChatSettings settings = new()
        {
            Provider = Provider.Azure,
            ModelId = "gpt-5.4-mini",
            ApiKey = "secret"
        };

        IReadOnlyList<string> errors = ChatSettingsValidator.Validate(settings);

        CollectionAssert.Contains(errors.ToArray(), "Endpoint is required for Azure.");
    }

    [TestMethod]
    public void Normalize_GoogleClearsEndpoint()
    {
        ChatSettings settings = new()
        {
            Provider = Provider.Google,
            ModelId = "gemini-3.5-flash",
            ApiKey = "secret",
            Endpoint = "https://example.test"
        };

        ChatSettings normalized = ChatSettingsValidator.Normalize(settings);

        Assert.IsNull(normalized.Endpoint);
    }

    [TestMethod]
    public void Validate_ManualCloudModel_DoesNotRequireRegistryMembership()
    {
        Assert.IsEmpty(ChatSettingsValidator.Validate(new ChatSettings
        {
            Provider = Provider.OpenAI, ModelId = "future-model", ApiKey = "secret"
        }));
    }

    [TestMethod]
    public void ModelCatalog_ParsesProviderAliases()
    {
        bool found = ChatModelCatalog.TryParseProvider("azure-openai", out Provider provider);

        Assert.IsTrue(found);
        Assert.AreEqual(Provider.Azure, provider);
    }
}
