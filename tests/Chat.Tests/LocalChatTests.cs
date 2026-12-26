using Chat;
using LLama.Native;
using Simulacrum.AI.LLama.Tests;

namespace Simulacrum.AI.Chat.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LocalChatTests
{
    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("10")]
    public async Task Config_LocalModel_SavesLocalSettings(string layers)
    {
        using GgufTestFiles files = new();
        string model = files.Model();
        files.Projector();
        using CapturedConsole console = new();
        ChatSettingsStore store = Store(files);
        SampleProviderFactory factory = new();
        Assert.AreEqual(0, await Run(Config(files, layers: layers), store, factory));
        ChatSettings settings = (await store.LoadAsync())!;
        Assert.AreEqual(Provider.LLama, settings.Provider);
        Assert.AreEqual(model, settings.ModelPath);
        Assert.AreEqual(files.DirectoryPath, settings.ModelsDirectoryPath);
        Assert.AreEqual(128, settings.ContextSize);
        Assert.AreEqual(int.Parse(layers), settings.GpuLayerCount);
        Assert.AreEqual(string.Empty, settings.ApiKey);
        Assert.IsNull(settings.Endpoint);
        Assert.IsEmpty(ChatSettingsValidator.Validate(settings));
        Assert.AreEqual(0, factory.ClientCreations);
        Assert.AreEqual(1, factory.Providers.Single().DisposeCalls);
        Assert.IsFalse(NativeLibraryConfig.LLama.LibraryHasLoaded);
        Assert.IsFalse(console.Output.ToString().Contains("API key:", StringComparison.Ordinal));
        Assert.IsFalse(console.Output.ToString().Contains("Endpoint:", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Picker_UsesEnvironmentAndClampsContext()
    {
        using GgufTestFiles files = new();
        files.Model("a.gguf", contextLength: 32768);
        string selected = files.Model("b.gguf", contextLength: 4096);
        files.Projector();
        string? prior = Environment.GetEnvironmentVariable("LLAMA_MODELS_PATH");
        Environment.SetEnvironmentVariable("LLAMA_MODELS_PATH", files.DirectoryPath);
        try
        {
            using CapturedConsole console = new();
            SampleProviderFactory factory = new();
            ChatSettingsStore store = Store(files);
            Assert.AreEqual(0, await Run(["config", "--provider", "llama"], store, factory, "", "2", "", ""));
            ChatSettings settings = (await store.LoadAsync())!;
            Assert.AreEqual(selected, settings.ModelPath);
            Assert.AreEqual(4096, settings.ContextSize);
            Assert.AreEqual(-1, settings.GpuLayerCount);
            StringAssert.Contains(console.Output.ToString(), "1. a");
            StringAssert.Contains(console.Output.ToString(), "2. b");
            Assert.IsFalse(console.Output.ToString().Contains("projector.gguf", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("LLAMA_MODELS_PATH", prior);
        }
    }

    [TestMethod]
    public async Task Config_LocalModel_KeepsSavedSettings()
    {
        using GgufTestFiles files = new();
        files.Model("a/model.gguf");
        string selected = files.Model("b/model.gguf");
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(Config(files, selected, "256", "7"), store, factory));
        Assert.AreEqual(0, await Run(["config", "--provider", "llama", "--models-path", files.DirectoryPath], store, factory, "", "", ""));
        ChatSettings settings = (await store.LoadAsync())!;
        Assert.AreEqual(selected, settings.ModelPath);
        Assert.AreEqual(256, settings.ContextSize);
        Assert.AreEqual(7, settings.GpuLayerCount);
    }

    [TestMethod]
    public async Task Config_AmbiguousId_RequiresRelativePath()
    {
        using GgufTestFiles files = new();
        files.Model("a/model.gguf");
        string selected = files.Model("b/model.gguf");
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(1, await Run(Config(files), store, factory));
        StringAssert.Contains(console.Error.ToString(), "ambiguous");
        Assert.IsNull(await store.LoadAsync());
        Assert.AreEqual(0, await Run(Config(files, "b/model.gguf"), store, factory));
        Assert.AreEqual(selected, (await store.LoadAsync())!.ModelPath);
    }

    [TestMethod]
    public async Task Config_NumericModel_SelectsById()
    {
        using GgufTestFiles files = new();
        string selected = files.Model("1.gguf");
        files.Model("0.gguf");
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(Config(files, "1"), store, factory));
        Assert.AreEqual(selected, (await store.LoadAsync())!.ModelPath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Session_LocalModel_ReplaysAndResets(bool streaming)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        files.Projector();
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(Config(files), store, factory));
        Queue<string?> input = new(["Remember ORCHID742", "Recall it", "/history", "/config", "/new", "new question", "/exit"]);
        int? initialized = null;
        Assert.AreEqual(0, await ChatApplication.RunAsync(streaming ? ["run", "--stream"] : ["run"], store, factory,
            () => input.TryDequeue(out string? line) ? line : null, initializeLocalBackend: value => initialized = value));
        Assert.AreEqual(0, initialized);
        Assert.AreEqual(128, factory.ContextSize);
        Assert.AreEqual(0, factory.GpuLayers);
        Assert.IsFalse(factory.LocalOptions[^1].ModelOverrides[path].EnableVision);
        Assert.HasCount(3, factory.Client.Requests);
        Assert.HasCount(3, factory.Client.Requests[1].Messages);
        Assert.AreEqual("raw-0", factory.Client.Requests[1].Messages[1].RawRepresentation);
        Assert.HasCount(1, factory.Client.Requests[2].Messages);
        Assert.IsTrue(factory.Client.Requests.All(request => request.Options!.Reasoning is null));
        Assert.AreEqual(1, factory.Client.DisposeCalls);
        Assert.IsTrue(factory.Providers.All(provider => provider.DisposeCalls == 1));
        StringAssert.Contains(console.Output.ToString(), "Started a new in-memory conversation.");
        StringAssert.Contains(console.Output.ToString(), "ORCHID742");
        Assert.AreEqual(string.Empty, console.Error.ToString());
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("context")]
    [DataRow("native")]
    public async Task Startup_Failure_SkipsInputAndDisposes(string failure)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(Config(files), store, factory));
        if (failure == "missing")
        {
            File.Delete(path);
        }

        if (failure == "context")
        {
            files.Model(contextLength: 32);
        }

        if (failure == "native")
        {
            factory.LoadFailure = new DllNotFoundException("Native backend is unavailable.");
        }

        Assert.AreEqual(1, await ChatApplication.RunAsync(["run"], store, factory,
            () => throw new AssertFailedException("Startup failed but input was read."), initializeLocalBackend: _ => { }));
        Assert.IsEmpty(factory.Client.Requests);
        Assert.IsTrue(factory.Providers.All(provider => provider.DisposeCalls == 1));
        StringAssert.Contains(console.Error.ToString(), "config");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Session_FailedTurn_RollsBackAndRecovers(bool streaming)
    {
        using GgufTestFiles files = new();
        files.Model();
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(Config(files), store, factory));
        factory.Client.Failure = index => index == 0 ? new InvalidOperationException("bad turn") : null;
        Assert.AreEqual(0, await Run(streaming ? ["run", "--stream"] : ["run"], store, factory, "bad", "retry", null));
        Assert.HasCount(1, factory.Client.Requests[1].Messages);
        Assert.AreEqual("retry", factory.Client.Requests[1].Messages[0].Text);
        Assert.AreEqual(1, factory.Client.DisposeCalls);
        StringAssert.Contains(console.Error.ToString(), "bad turn");
    }

    [TestMethod]
    [DataRow("directory")]
    [DataRow("model")]
    [DataRow("context")]
    public async Task Config_Eof_DoesNotSave(string step)
    {
        using GgufTestFiles files = new();
        files.Model();
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        string[] args = step == "directory" ? ["config", "--provider", "llama"]
            : step == "model" ? ["config", "--provider", "llama", "--models-path", files.DirectoryPath]
            : ["config", "--provider", "llama", "--models-path", files.DirectoryPath, "--model", "model"];
        Assert.AreEqual(1, await Run(args, store, factory));
        Assert.IsNull(await store.LoadAsync());
        StringAssert.Contains(console.Error.ToString(), "Input ended");
        Assert.IsTrue(factory.Providers.All(provider => provider.DisposeCalls == 1));
    }

    [TestMethod]
    public async Task Config_Failure_KeepsSavedSettings()
    {
        using GgufTestFiles files = new();
        files.Model(contextLength: 64);
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(Config(files, context: "32"), store, factory));
        string before = File.ReadAllText(store.SettingsPath);
        Assert.AreEqual(1, await Run(Config(files, context: "65"), store, factory));
        Assert.AreEqual(before, File.ReadAllText(store.SettingsPath));
    }

    [TestMethod]
    public async Task Picker_InvalidInput_Reprompts()
    {
        using GgufTestFiles files = new();
        files.Model(contextLength: 64);
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(["config", "--provider", "llama", "--models-path", files.DirectoryPath], store, factory,
            "unknown", "1", "bad", "65", "32", "-2", "0"));
        ChatSettings settings = (await store.LoadAsync())!;
        Assert.AreEqual(32, settings.ContextSize);
        Assert.AreEqual(0, settings.GpuLayerCount);
        Assert.AreEqual(0, factory.ClientCreations);
    }

    [TestMethod]
    [DataRow("missing-directory")]
    [DataRow("empty-directory")]
    [DataRow("projectors-only")]
    [DataRow("sidecar")]
    public async Task Config_InvalidCatalog_DoesNotSaveOrLoad(string scenario)
    {
        using GgufTestFiles files = new();
        if (scenario == "projectors-only")
        {
            files.Projector();
        }

        if (scenario == "sidecar")
        {
            string model = files.Model();
            File.WriteAllText(model + ".simulacrum.json", "{\"schemaVersion\":99}");
        }

        using CapturedConsole console = new();
        ChatSettingsStore store = Store(files);
        SampleProviderFactory factory = new();
        string directory = scenario == "missing-directory" ? Path.Combine(files.DirectoryPath, "missing") : files.DirectoryPath;
        Assert.AreEqual(1, await Run(["config", "--provider", "llama", "--models-path", directory], store, factory));
        Assert.IsNull(await store.LoadAsync());
        Assert.AreEqual(0, factory.ClientCreations);
        Assert.IsFalse(NativeLibraryConfig.LLama.LibraryHasLoaded);
        Assert.IsFalse(string.IsNullOrWhiteSpace(console.Error.ToString()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Session_Cancellation_DisposesResources(bool streaming)
    {
        using GgufTestFiles files = new();
        files.Model();
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        Assert.AreEqual(0, await Run(Config(files), store, factory));
        factory.Client.Failure = _ => new OperationCanceledException();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => Run(streaming ? ["run", "--stream"] : ["run"], store, factory, "hello"));
        Assert.AreEqual(1, factory.Client.DisposeCalls);
        Assert.IsTrue(factory.Providers.All(provider => provider.DisposeCalls == 1));
    }

    [TestMethod]
    public async Task ProviderSwitch_ClearsSettingsAndKeepsReasoning()
    {
        using GgufTestFiles files = new();
        files.Model();
        using CapturedConsole console = new();
        SampleProviderFactory factory = new();
        ChatSettingsStore store = Store(files);
        await store.SaveAsync(new ChatSettings { Provider = Provider.Azure, ModelId = "gpt-5.4-mini", ApiKey = "old-secret", Endpoint = "https://example.test" });
        Assert.AreEqual(0, await Run(Config(files), store, factory));
        Assert.AreEqual(string.Empty, (await store.LoadAsync())!.ApiKey);
        Assert.AreEqual(0, await Run(["config", "--provider", "google", "--model", ChatModelCatalog.GetSuggestedModelId(Provider.Google), "--api-key", "new-secret"], store, factory));
        ChatSettings cloud = (await store.LoadAsync())!;
        Assert.IsNull(cloud.ModelsDirectoryPath);
        Assert.IsNull(cloud.ModelPath);
        Assert.IsNull(cloud.ContextSize);
        Assert.IsNull(cloud.GpuLayerCount);
        Assert.IsFalse(File.ReadAllText(store.SettingsPath).Contains("modelPath", StringComparison.Ordinal));
        Assert.AreEqual(0, await Run(["run", "--stream"], store, factory, "hello", "/exit"));
        Assert.IsNotNull(factory.Client.Requests.Single().Options!.Reasoning);
        Assert.AreEqual("new-secret", factory.CloudOptions.Single().ApiKey);
        Assert.IsNull(factory.ContextSize);
    }

    [TestMethod]
    [DataRow("--api-key")]
    [DataRow("--endpoint")]
    public async Task Config_LocalProvider_RejectsCloudOptions(string option)
    {
        using GgufTestFiles files = new();
        using CapturedConsole console = new();
        Assert.AreEqual(1, await Run(["config", "--provider", "llama", option, "unused"], Store(files), new SampleProviderFactory()));
        StringAssert.Contains(console.Error.ToString(), "cloud-only");
    }

    [TestMethod]
    [DataRow("--models-path", "unused")]
    [DataRow("--context-size", "128")]
    [DataRow("--gpu-layers", "0")]
    public async Task Config_CloudProvider_RejectsLocalOptions(string option, string value)
    {
        using GgufTestFiles files = new();
        using CapturedConsole console = new();
        Assert.AreEqual(1, await Run(["config", "--provider", "openai", option, value], Store(files), new SampleProviderFactory()));
        StringAssert.Contains(console.Error.ToString(), "require --provider llama");
    }

    private static ChatSettingsStore Store(GgufTestFiles files) => new(Path.Combine(files.DirectoryPath, "settings.json"));

    private static string[] Config(GgufTestFiles files, string model = "model", string context = "128", string layers = "0") =>
        ["config", "--provider", "llama", "--models-path", files.DirectoryPath, "--model", model, "--context-size", context, "--gpu-layers", layers];

    private static Task<int> Run(string[] args, ChatSettingsStore store, SampleProviderFactory factory, params string?[] input)
    {
        Queue<string?> lines = new(input);
        return ChatApplication.RunAsync(args, store, factory, () => lines.TryDequeue(out string? line) ? line : null,
            initializeLocalBackend: _ => { });
    }
}