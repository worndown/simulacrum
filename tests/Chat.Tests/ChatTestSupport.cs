using System.Net;
using System.Runtime.CompilerServices;
using Chat;
using LLama.Abstractions;
using LLama.Native;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat.Tests;

[TestClass]
public sealed class OfflineGuard
{
    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        NativeLibraryConfig.All.WithSelectingPolicy(new RejectNative());
        HttpClient.DefaultProxy = new RejectNetwork();
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        Assert.IsFalse(NativeLibraryConfig.LLama.LibraryHasLoaded);
        Assert.IsFalse(NativeLibraryConfig.Mtmd.LibraryHasLoaded);
    }

    private sealed class RejectNative : INativeLibrarySelectingPolicy
    {
        public IEnumerable<INativeLibrary> Apply(NativeLibraryConfig.Description description, SystemInfo systemInfo,
            NativeLogConfig.LLamaLogCallback? logCallback = null) => throw new InvalidOperationException("Chat unit tests must not load native models.");
    }

    private sealed class RejectNetwork : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public bool IsBypassed(Uri host) => false;
        public Uri GetProxy(Uri destination) => new("offline://network-disabled");
    }
}

internal sealed class CapturedConsole : IDisposable
{
    private readonly TextWriter originalError = Console.Error;
    private readonly TextWriter originalOutput = Console.Out;

    public CapturedConsole()
    {
        Console.SetOut(this.Output);
        Console.SetError(this.Error);
    }

    public StringWriter Output { get; } = new();
    public StringWriter Error { get; } = new();

    public void Dispose()
    {
        Console.SetOut(this.originalOutput);
        Console.SetError(this.originalError);
        this.Output.Dispose();
        this.Error.Dispose();
    }
}

internal sealed class SampleProviderFactory : IModelProviderFactory
{
    public List<LLamaProviderOptions> LocalOptions { get; } = [];
    public List<SampleProvider> Providers { get; } = [];
    public List<(Provider Provider, string ApiKey, Uri? Endpoint)> CloudOptions { get; } = [];
    public SampleClient Client { get; } = new();
    public Exception? LoadFailure { get; set; }
    public Exception? DiscoveryFailure { get; set; }
    public IReadOnlyList<ModelInfo> CloudModels { get; set; } = [];
    public int DiscoveryCalls { get; private set; }
    public List<CloudProviderOptions> ConnectionOptions { get; } = [];
    public List<string> ManualIds { get; } = [];
    public int? ContextSize { get; private set; }
    public int? GpuLayers { get; private set; }
    public int ClientCreations { get; private set; }

    public IModelProvider CreateLLamaProvider(LLamaProviderOptions options)
    {
        this.LocalOptions.Add(options);
        IModelProvider metadata = ModelProviderFactory.Default.CreateLLamaProvider(options);
        SampleProvider provider = new(this, Provider.LLama, [], metadata);
        this.Providers.Add(provider);
        return provider;
    }

    public IModelProvider CreateProvider(Provider provider) => throw new NotSupportedException();

    public IModelProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null)
    {
        this.CloudOptions.Add((provider, apiKey, endpoint));
        SampleProvider result = new(this, provider, this.CloudModels);
        this.Providers.Add(result);
        return result;
    }

    public IModelProvider CreateProvider(Provider provider, CloudProviderOptions options)
    {
        this.ConnectionOptions.Add(options);
        return this.CreateProvider(provider, options.ApiKey!, options.Endpoint);
    }

    internal sealed class SampleProvider(SampleProviderFactory owner, Provider type, IReadOnlyList<ModelInfo> models, IModelProvider? metadata = null) : IModelProvider
    {
        private readonly IReadOnlyList<ModelInfo> modelSnapshot = Array.AsReadOnly(models.ToArray());

        public int DisposeCalls { get; private set; }
        public Provider Type => type;
        public Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            owner.DiscoveryCalls++;
            if (metadata is null && owner.DiscoveryFailure is { } failure)
            {
                throw failure;
            }

            return metadata?.GetModelsAsync(refresh, cancellationToken) ?? Task.FromResult(this.modelSnapshot);
        }
        public IChatClient GetChatClient(string modelId)
        {
            owner.ManualIds.Add(modelId);
            return this.Create(new ModelInfo(modelId), null, null);
        }
        public IChatClient GetChatClient(ModelInfo modelInfo) => this.Create(modelInfo, null, null);
        public IChatClient GetChatClient(ModelInfo modelInfo, int contextSize, int gpuLayerCount) => this.Create(modelInfo, contextSize, gpuLayerCount);

        public void Dispose()
        {
            this.DisposeCalls++;
            metadata?.Dispose();
        }

        private IChatClient Create(ModelInfo model, int? context, int? layers)
        {
            owner.ClientCreations++;
            owner.ContextSize = context;
            owner.GpuLayers = layers;
            if (owner.LoadFailure is { } failure)
            {
                throw failure;
            }

            owner.Client.Model = model;
            owner.Client.Provider = type;
            return owner.Client;
        }
    }
}

internal sealed class SampleClient : IChatClient
{
    public ModelInfo? Model { get; set; }
    public Provider Provider { get; set; }
    public List<(ChatMessage[] Messages, ChatOptions? Options)> Requests { get; } = [];
    public Func<int, Exception?>? Failure { get; set; }
    public int DisposeCalls { get; private set; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(this.Respond(messages, options));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ChatResponse response = this.Respond(messages, options);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.Assistant, [])
        {
            ModelId = this.Model!.Id, FinishReason = ChatFinishReason.Stop,
            AdditionalProperties = new AdditionalPropertiesDictionary { ["llama.raw_response"] = response.Messages[0].RawRepresentation }
        };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ModelInfo) ? this.Model : null;
    public void Dispose() => this.DisposeCalls++;

    private ChatResponse Respond(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        int index = this.Requests.Count;
        this.Requests.Add((messages.ToArray(), options));
        if (this.Provider == Provider.LLama && options?.Reasoning is not null)
        {
            throw new NotSupportedException("Local reasoning controls are unsupported.");
        }

        if (this.Failure?.Invoke(index) is { } failure)
        {
            throw failure;
        }

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, index switch { 0 => "Hello", 1 => "ORCHID742", _ => "fresh" })
            { RawRepresentation = "raw-" + index }) { FinishReason = ChatFinishReason.Stop, ModelId = this.Model!.Id };
    }
}
