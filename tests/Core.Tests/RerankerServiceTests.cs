using Microsoft.Extensions.AI;
using Moq;
using Simulacrum.AI.Core.Extensions;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankerServiceTests
{
    private static readonly ModelInfo Model = new ModelInfo("reranker")
    {
        Publisher = "Qwen",
        Name = "Reranker",
        ContextLength = 40960,
        Capabilities = new ModelCapabilities { Reranking = true, Functions = false },
        InputModality = Modalities.Text,
        OutputModality = Modalities.Scalar,
        Reasoning = ReasoningCapabilities.None
    };

    [TestMethod]
    public void ServiceDiscovery_ReturnsClientModelAndLocalHostingMetadata()
    {
        using TestReranker client = new(Model, Provider.LLama);
        IReranker reranker = client;

        foreach (Type type in new[] { typeof(TestReranker), typeof(RerankerBase), typeof(IReranker), typeof(IDisposable), typeof(object) })
        {
            Assert.AreSame(client, reranker.GetService(type));
        }

        Assert.AreSame(Model, client.ModelInfo);
        Assert.AreSame(Model, reranker.GetService(typeof(ModelInfo)));
        Assert.AreSame(Model, reranker.GetService(typeof(ModelInfo)));
        RerankerMetadata metadata = (RerankerMetadata)reranker.GetService(typeof(RerankerMetadata))!;
        Assert.AreSame(metadata, reranker.GetService(typeof(RerankerMetadata)));
        Assert.AreEqual("LLama", metadata.ProviderName);
        Assert.AreEqual(Model.Id, metadata.DefaultModelId);
        Assert.IsNull(metadata.ProviderUri);
        Assert.AreEqual(Provider.LLama, client.Provider);
    }

    [TestMethod]
    public void HostingMetadata_UsesProviderRatherThanModelPublisherAndRetainsEndpoint()
    {
        Uri endpoint = new("https://example.invalid/rerank");
        using TestReranker reranker = new(Model, Provider.OpenRouter, endpoint);
        RerankerMetadata metadata = reranker.GetRequiredService<RerankerMetadata>();

        Assert.AreEqual("OpenRouter", metadata.ProviderName);
        Assert.AreSame(endpoint, metadata.ProviderUri);
        Assert.AreEqual(Model.Id, metadata.DefaultModelId);
    }

    [TestMethod]
    public void HostingMetadata_HandlesUnknownProviderWithAndWithoutEndpoint()
    {
        using TestReranker unknown = new(Model);
        RerankerMetadata metadata = unknown.GetRequiredService<RerankerMetadata>();
        Assert.IsNull(metadata.ProviderName);
        Assert.IsNull(metadata.ProviderUri);
        Assert.AreEqual(Model.Id, metadata.DefaultModelId);
        Assert.IsNull(unknown.Provider);

        Uri endpoint = new("https://example.invalid/rerank");
        using TestReranker hosted = new(Model, providerUri: endpoint);
        Assert.AreEqual(endpoint.Host, hosted.GetRequiredService<RerankerMetadata>().ProviderName);
        Assert.AreSame(endpoint, hosted.GetRequiredService<RerankerMetadata>().ProviderUri);
    }

    [TestMethod]
    public void Constructor_RejectsNullModel()
    {
        ArgumentNullException exception = Assert.ThrowsExactly<ArgumentNullException>(() => new TestReranker(null!));
        Assert.AreEqual("modelInfo", exception.ParamName);
    }

    [TestMethod]
    public void ServiceDiscovery_RejectsNullTypeIncludingWithNonNullKey()
    {
        using TestReranker reranker = new(Model);
        foreach (object? key in new object?[] { null, "key" })
        {
            ArgumentNullException exception = Assert.ThrowsExactly<ArgumentNullException>(() => reranker.GetService(null!, key));
            Assert.AreEqual("serviceType", exception.ParamName);
        }
    }

    [TestMethod]
    public void ServiceDiscovery_ReturnsNullForUnknownTypesAndNonNullKeys()
    {
        using TestReranker reranker = new(Model);
        Assert.AreSame(Model, reranker.GetService(typeof(ModelInfo)));
        Assert.IsNull(reranker.GetService(typeof(IChatClient)));
        Assert.IsNull(reranker.GetService(typeof(string)));
        foreach (Type type in new[] { typeof(TestReranker), typeof(IReranker), typeof(ModelInfo), typeof(RerankerMetadata) })
        {
            Assert.IsNull(reranker.GetService(type, "key"));
            Assert.IsNull(reranker.GetService(type, new object()));
        }
    }

    [TestMethod]
    public void GenericExtensions_ReturnServicesAndIdentifyMissingRequiredService()
    {
        using TestReranker client = new(Model, Provider.LLama);
        IReranker reranker = client;
        Assert.AreSame(client, reranker.GetService<IReranker>());
        Assert.AreSame(client, reranker.GetRequiredService<TestReranker>());
        Assert.AreSame(Model, reranker.GetService<ModelInfo>());
        Assert.AreSame(Model, reranker.GetRequiredService<ModelInfo>());
        Assert.AreEqual("LLama", reranker.GetRequiredService<RerankerMetadata>().ProviderName);
        Assert.IsNull(reranker.GetService<string>());
        Assert.IsNull(reranker.GetService<IReranker>("key"));
        InvalidOperationException missing = Assert.ThrowsExactly<InvalidOperationException>(() => reranker.GetRequiredService<string>());
        StringAssert.Contains(missing.Message, typeof(string).ToString());
        Assert.ThrowsExactly<InvalidOperationException>(() => reranker.GetRequiredService<IReranker>("key"));
    }

    [TestMethod]
    public void GenericExtensions_RejectNullReranker()
    {
        IReranker reranker = null!;
        ArgumentNullException optional = Assert.ThrowsExactly<ArgumentNullException>(() => reranker.GetService<ModelInfo>());
        ArgumentNullException required = Assert.ThrowsExactly<ArgumentNullException>(() => reranker.GetRequiredService<ModelInfo>());
        Assert.AreEqual("reranker", optional.ParamName);
        Assert.AreEqual("reranker", required.ParamName);
    }

    [TestMethod]
    public void GenericExtensions_ForwardTypeAndKeyThroughInterfaceWrappers()
    {
        object key = new();
        Mock<IReranker> wrapper = new(MockBehavior.Strict);
        wrapper.Setup(reranker => reranker.GetService(typeof(ModelInfo), key)).Returns(Model);
        Assert.AreSame(Model, wrapper.Object.GetService<ModelInfo>(key));
        Assert.AreSame(Model, wrapper.Object.GetRequiredService<ModelInfo>(key));
        wrapper.Verify(reranker => reranker.GetService(typeof(ModelInfo), key), Times.Exactly(2));
    }

    [TestMethod]
    public void ServiceDiscovery_CanBeExtendedByDerivedRerankers()
    {
        using ExtendedReranker client = new(Model);
        IReranker reranker = client;
        Assert.AreSame(client.Service, reranker.GetRequiredService<AdditionalService>());
        Assert.IsNull(reranker.GetService<AdditionalService>("key"));
        Assert.AreSame(Model, reranker.GetRequiredService<ModelInfo>());
    }

    private class TestReranker(ModelInfo modelInfo, Provider? provider = null, Uri? providerUri = null)
        : RerankerBase(modelInfo, provider, providerUri)
    {
        internal Provider? Provider => this.HostingProvider;
        public override Task<RerankResponse> RerankAsync(string query, IEnumerable<string> documents,
            RerankOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public override void Dispose() { }
    }

    private sealed class AdditionalService;

    private sealed class ExtendedReranker(ModelInfo modelInfo) : TestReranker(modelInfo)
    {
        internal AdditionalService Service { get; } = new();
        public override object? GetService(Type serviceType, object? serviceKey = null)
            => serviceType == typeof(AdditionalService) && serviceKey is null
                ? this.Service
                : base.GetService(serviceType, serviceKey);
    }
}
