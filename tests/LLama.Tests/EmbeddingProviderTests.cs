using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingProviderTests
{
    [TestMethod]
    public async Task LoadedEmbeddingProjector_VerifiesVisionWithoutChangingTheStringContract()
    {
        using GgufTestFiles files = new();
        files.Embedding();
        string path = files.Projector(audio: true);
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo discovered = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();

        using ILLamaProjector projector = LLamaProjector.Load(discovered, candidate =>
        {
            Assert.AreEqual(path, candidate);
            return new ScriptedProjector { SupportsAudio = true };
        })!;
        ModelInfo verified = LLamaModelCapabilities.VerifyEmbeddingProjector(discovered, projector);

        LLamaCapabilityReport report = LLamaModelCapabilities.GetReport(verified);
        Assert.AreEqual(LLamaSupportState.Supported, report.Image.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Image.Verification);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Audio.Verification);
        Assert.IsFalse(report.Image.IsSupported);
        Assert.IsFalse(report.Audio.IsSupported);
        Assert.AreEqual(Modalities.Text, verified.InputModality);
        Assert.AreEqual(discovered.Embedding!.DefaultDimensions!.Value, verified.Embedding!.DefaultDimensions!.Value);
        Assert.IsTrue(discovered.Embedding?.SupportsDimensionReduction);
        Assert.IsTrue(verified.Embedding?.SupportsDimensionReduction);
        Assert.AreEqual(discovered.Properties!["path"], verified.Properties!["path"]);
        Assert.AreSame(discovered.Properties["llama.options"], verified.Properties["llama.options"]);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, LLamaModelCapabilities.GetReport(discovered).Image.Verification);
    }

    [TestMethod]
    public async Task Factories_ValidateEmbeddingSettingsWithoutCreatingChatClientOrLoadingWeights()
    {
        using GgufTestFiles files = new();
        files.Model();
        int clientCreations = 0;
        using LLamaModelProvider concrete = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (_, _, _) =>
            {
                clientCreations++;
                throw new AssertFailedException("Embedding factories must not create a chat client.");
            });
        IModelProvider provider = concrete;
        ModelInfo model = new ModelInfo("missing-path")
        {
            Publisher = "Unrelated publisher",
            Name = "Embedding",
            ContextLength = 1,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };
        LLamaEmbeddingOptions invalidOptions = new()
        {
            ContextSize = 0, GpuLayerCount = -2, BatchSize = -1, MicroBatchSize = 0
        };
        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());

        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetEmbeddingGenerator(model));
        Assert.ThrowsExactly<ArgumentNullException>(() => provider.GetEmbeddingGenerator((ModelInfo)null!));
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetEmbeddingGenerator(model, new LLamaEmbeddingOptions()));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => provider.GetEmbeddingGenerator(model, invalidOptions));
        Assert.ThrowsExactly<ArgumentNullException>(() => provider.GetEmbeddingGenerator(null!, null!));
        Assert.AreEqual(0, clientCreations);
    }

    [TestMethod]
    public async Task VerifiedChatUpdate_PreservesOtherModelsAndPreviouslyReturnedSnapshot()
    {
        using GgufTestFiles files = new();
        string chatPath = files.Model("one/same.gguf");
        files.Model("two/same.gguf");
        files.Embedding();
        files.Embedding("rank.gguf", pooling: 4);
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (model, context, _) => new LLamaChatClient(
                LLamaModelCapabilities.VerifyText(model, new LLamaLoadedModelChecks(
                    new Dictionary<string, string> { ["general.architecture"] = "llama" }, 8192, false, true, false, true)),
                context, _ => new ScriptedBackend()));
        IReadOnlyList<ModelInfo> previous = await provider.GetModelsAsync();
        ModelInfo discovery = previous.Single(model => (string)model.Properties!["path"] == chatPath);
        using IChatClient client = provider.GetChatClient(discovery, 2048);
        ModelInfo effective = (ModelInfo)client.GetService(typeof(ModelInfo))!;
        IReadOnlyList<ModelInfo> current = await provider.GetModelsAsync();
        Assert.AreNotSame(previous, current);
        Assert.AreSame(effective, current.Single(model => (string)model.Properties!["path"] == chatPath));
        Assert.AreEqual(8192, effective.ContextLength!.Value);
        Assert.AreEqual(LLamaVerificationStatus.Verified, LLamaModelCapabilities.GetReport(effective).Text.Verification);
        Assert.HasCount(1, current.Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(1, current.Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        for (int index = 0; index < previous.Count; index++)
        {
            Assert.AreSame(ReferenceEquals(previous[index], discovery) ? effective : previous[index], current[index]);
        }
        Assert.AreEqual(LLamaVerificationStatus.Unverified, LLamaModelCapabilities.GetReport(discovery).Text.Verification);
        IReadOnlyList<ModelInfo> refreshed = await provider.GetModelsAsync(refresh: true);
        Assert.AreEqual(LLamaVerificationStatus.Unverified,
            LLamaModelCapabilities.GetReport(refreshed.Single(model => (string)model.Properties!["path"] == chatPath)).Text.Verification);
    }

    [TestMethod]
    public async Task ClientCreationBeforeDiscovery_DoesNotSuppressTheFirstScan()
    {
        using GgufTestFiles files = new();
        files.Model();
        using LLamaModelProvider source = files.Discover();
        ModelInfo known = (await source.GetModelsAsync()).Single();
        int clientCreations = 0;
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (model, context, _) =>
            {
                clientCreations++;
                return new LLamaChatClient(model, context, _ => new ScriptedBackend());
            });
        using IChatClient client = provider.GetChatClient(known, 2048);
        files.Model("added.gguf");
        files.Embedding();
        files.Embedding("rank.gguf", pooling: 4);
        IReadOnlyList<ModelInfo> discovered = await provider.GetModelsAsync();
        Assert.HasCount(4, discovered);
        Assert.HasCount(2, discovered.Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(1, discovered.Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(1, discovered.Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        Assert.AreSame(discovered, await provider.GetModelsAsync());
        Assert.AreEqual(1, clientCreations);
    }
}
