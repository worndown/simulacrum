using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.GgufTestFiles;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class DiscoveryTests
{
    [TestMethod]
    public async Task MetadataOnlyFixtures_AreDiscoveredWithoutTensors()
    {
        using GgufTestFiles files = new();
        string path = files.Model("renamed.GGUF", architecture: "qwen35");
        using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath });
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual("renamed", model.Id);
        Assert.AreEqual(ModelPublishers.Unknown, model.Publisher);
        Assert.AreEqual("Test Model : BF16", model.Name);
        Assert.AreEqual(4096, model.ContextLength!.Value);
        Assert.AreEqual(4096, model.MaxOutputTokens);
        Assert.AreEqual("qwen35", model.Properties!["arch"]);
        Assert.AreEqual(Path.GetFullPath(path), model.Properties["path"]);
        Assert.IsTrue(model.Capabilities.Functions == false);
        Assert.AreEqual(Modalities.Text | Modalities.Pdf, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        LLamaCapabilityReport report = Report(model);
        Assert.IsTrue(report.Text.IsSupported);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Text.Verification);
    }

    [TestMethod]
    public async Task OrganizationMetadata_IsPreservedByDiscoveryAndRuntimeCapabilitySnapshots()
    {
        using GgufTestFiles files = new();
        files.Write("authored.gguf", String("general.architecture", "llama"), Int("llama.context_length", 4096),
            String("general.organization", "Example Developer"), String("tokenizer.chat_template", "{{ messages }}"));
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual("Example Developer", model.Publisher);
        ModelInfo effective = LLamaModelCapabilities.VerifyText(model, new LLamaLoadedModelChecks(
            new Dictionary<string, string> { ["general.architecture"] = "llama" }, 2048, false, true, false, true));
        Assert.AreEqual(model.Publisher, effective.Publisher);
        Assert.AreNotEqual(model, effective);
        Assert.IsTrue(ModelInfoEqualityComparer.Instance.Equals(model, effective));
    }

    [TestMethod]
    [DataRow(0u, "ALL_F32")]
    [DataRow(1u, "F16")]
    [DataRow(7u, "Q8_0")]
    [DataRow(15u, "Q4_K_M")]
    [DataRow(32u, "BF16")]
    [DataRow(38u, "MXFP4_MOE")]
    [DataRow(1024u, "GUESSED")]
    public async Task WeightFormat_PreservesDisplay(uint fileType, string label)
    {
        using GgufTestFiles files = new();
        files.Model(fileType: fileType);
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.AreEqual("Test Model : " + label, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Name);
    }

    [TestMethod]
    public async Task MissingMetadata_UsesFilenameAndGuessedWeightFormat()
    {
        using GgufTestFiles files = new();
        files.Model("no-options.gguf", name: null, fileType: null, template: null);
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual("no-options : GUESSED", model.Name);
        Assert.AreEqual(LLamaSupportState.Unknown, Report(model).Text.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, Report(model).Text.Verification);
    }

    [TestMethod]
    public async Task Projectors_AreExcludedDespiteChatMetadata()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Projector("renamed-llama-instruct.gguf");
        files.Projector("audio.gguf", vision: false, audio: true);
        files.Write("projector-type.gguf", String("general.architecture", "llama"), Int("llama.context_length", 4096),
            String("general.type", "projector"));
        files.Write("projector-flags.gguf", String("general.architecture", "llama"), Int("llama.context_length", 4096),
            Bool("clip.has_vision_encoder", false));
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreEqual("model", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray()[0].Id);
    }

    [TestMethod]
    public async Task InvalidFiles_AreSkippedWithoutHidingKnownModels()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Model("zero-context.gguf", contextLength: 0);
        files.Write("no-arch.gguf", Int("llama.context_length", 4096));
        File.WriteAllBytes(Path.Combine(files.DirectoryPath, "truncated.gguf"), [0x47, 0x47]);
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.AreEqual("model", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);
    }

    [TestMethod]
    public async Task UniqueSiblingPair_InfersVisionAndKeepsUnsupportedPathsDisabled()
    {
        using GgufTestFiles files = new();
        files.Model();
        string projector = files.Projector(audio: true);
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        LLamaCapabilityReport report = Report(model);
        Assert.AreEqual(LLamaSupportState.Supported, report.Image.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Image.Verification);
        Assert.AreEqual(LLamaSupportState.Supported, report.Audio.ModelSupport);
        Assert.IsTrue(report.Image.IsSupported);
        Assert.IsFalse(report.Audio.IsSupported);
        Assert.IsTrue(report.Pdf.IsSupported);
        Assert.IsFalse(report.Functions.IsSupported);
        Assert.AreEqual(Modalities.Text | Modalities.Image | Modalities.Pdf, model.InputModality);
        Assert.IsTrue(model.Capabilities.Functions == false);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AmbiguousDirectories_DoNotPairAutomatically(bool multipleModels)
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Projector();
        if (multipleModels)
        {
            files.Model("another.gguf");
        }
        else
        {
            files.Projector("another-projector.gguf");
        }

        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        foreach (ModelInfo model in (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray())
        {
            Assert.IsNull(Options(model).ProjectorPath);
            Assert.AreEqual(LLamaSupportState.Unknown, Report(model).Image.ModelSupport);
        }
    }

    [TestMethod]
    public async Task Pairing_RemainsLocalToEachDirectory()
    {
        using GgufTestFiles files = new();
        files.Model("one/model.gguf");
        string projector = files.Projector("two/projector.gguf");
        files.Model("two/model.gguf");
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo one = Find(provider, Path.Combine(files.DirectoryPath, "one/model.gguf"));
        ModelInfo two = Find(provider, Path.Combine(files.DirectoryPath, "two/model.gguf"));
        Assert.IsNull(Options(one).ProjectorPath);
        Assert.AreEqual(projector, Options(two).ProjectorPath);
    }

    [TestMethod]
    public async Task OverridePaths_ResolveFromSourceAndUseFieldwisePrecedence()
    {
        using GgufTestFiles files = new();
        string modelPath = files.Model("nested/model.gguf");
        string sidecarProjector = files.Projector("nested/projector.gguf");
        string overrideProjector = files.Projector("override.gguf");
        File.WriteAllText(modelPath + ".simulacrum.json",
            "{\"schemaVersion\":1,\"projectorPath\":\"projector.gguf\",\"toolProfile\":\"generic-json\",\"enableVision\":true}");
        using LLamaModelProvider inherited = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["nested/./model.gguf"] = new() { ToolProfile = "none" } }
        });
        await inherited.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        LLamaModelOptions inheritedOptions = Options((await inherited.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single());
        Assert.AreEqual(sidecarProjector, inheritedOptions.ProjectorPath);
        Assert.IsTrue(inheritedOptions.EnableVision!.Value);
        Assert.AreEqual("none", inheritedOptions.ToolProfile);

        using LLamaModelProvider overridden = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions>
                { [modelPath] = new() { ProjectorPath = "override.gguf", EnableVision = false } }
        });
        await overridden.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual(overrideProjector, Options(model).ProjectorPath);
        Assert.IsFalse(Options(model).EnableVision!.Value);
        Assert.AreEqual("generic-json", Options(model).ToolProfile);
        Assert.AreEqual(LLamaSupportState.Unsupported, Report(model).Image.ModelSupport);
        Assert.IsFalse(Report(model).Image.IsSupported);
        Assert.IsTrue(Report(model).Image.Evidence.Any(e => e.Source == LLamaEvidenceSource.Configuration && e.Description.Contains("programmatic")));
    }

    [TestMethod]
    public async Task ExplicitProjector_CanBeOutsideDiscoveryDirectory()
    {
        using GgufTestFiles models = new();
        using GgufTestFiles projectors = new();
        models.Model();
        string projector = projectors.Projector();
        using LLamaModelProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = models.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ProjectorPath = projector } }
        });
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.AreEqual(projector, Options((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single()).ProjectorPath);
        Assert.AreEqual(LLamaSupportState.Supported, Report((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single()).Image.ModelSupport);
    }

    [TestMethod]
    public async Task IdenticalBasenames_HaveIndependentCanonicalOverrides()
    {
        using GgufTestFiles files = new();
        files.Model("one/same.gguf");
        files.Model("two/same.gguf");
        using LLamaModelProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions>
                { ["one/same.gguf"] = new() { ToolProfile = "none" }, ["two/same.gguf"] = new() { ToolProfile = "generic-json" } }
        });
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsTrue((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).All(m => m.Id == "same"));
        Assert.AreEqual("none", Options(Find(provider, Path.Combine(files.DirectoryPath, "one/same.gguf"))).ToolProfile);
        Assert.AreEqual("generic-json", Options(Find(provider, Path.Combine(files.DirectoryPath, "two/same.gguf"))).ToolProfile);
    }

    [TestMethod]
    [DataRow("{\"schemaVersion\":2}")]
    [DataRow("{}")]
    [DataRow("null")]
    [DataRow("{\"schemaVersion\":1,\"enableVision\":\"true\"}")]
    [DataRow("{\"schemaVersion\":1,\"typo\":true}")]
    [DataRow("{")]
    public async Task InvalidSidecars_ReportActionableErrors(string json)
    {
        using GgufTestFiles files = new();
        string sidecar = files.Model() + ".simulacrum.json";
        File.WriteAllText(sidecar, json);
        using LLamaModelProvider invalid = new(files.DirectoryPath);
        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => invalid.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.Contains(sidecar, error.Message);
    }

    [TestMethod]
    [DataRow("unrecognized")]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    [DataRow("")]
    public async Task UnsupportedNativeProfiles_FailWithoutClaimingCompatibility(string profile)
    {
        using GgufTestFiles files = new();
        files.Model(template: "tools <tool_call> architecture alone is insufficient");
        using LLamaModelProvider invalid = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ToolProfile = profile } }
        });
        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => invalid.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.Contains("toolProfile", error.Message);
        Assert.Contains("implemented", error.Message);
    }

    [TestMethod]
    public async Task TemplateKeywords_DoNotInferFunctionSupport()
    {
        using GgufTestFiles files = new();
        files.Model(template: "tools <tool_call>", architecture: "qwen35");
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        LLamaCapabilityReport report = Report((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single());
        Assert.AreEqual(LLamaSupportState.Unknown, report.Functions.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Functions.Verification);
        Assert.IsFalse(report.Functions.IsSupported);
    }

    [TestMethod]
    public async Task InvalidVisionConfiguration_FailsClearly()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Projector(vision: false, audio: true);
        foreach (LLamaModelOptions options in new LLamaModelOptions[]
                 {
                     new() { EnableVision = true }, new() { ProjectorPath = "missing.gguf" },
                     new() { ProjectorPath = "model.gguf" }, new() { ProjectorPath = "projector.gguf" }, new() { ProjectorPath = " " }
                 })
        {
            using LLamaModelProvider invalid = new(new LLamaProviderOptions
            {
                ModelsDirectoryPath = files.DirectoryPath,
                ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = options }
            });
            InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => invalid.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
            Assert.Contains("model.gguf", error.Message);
            Assert.IsTrue(error.Message.Contains("projectorPath") || error.Message.Contains("enableVision"));
        }
    }

    [TestMethod]
    public async Task DuplicateKeysAndUnknownOverrideTargets_Fail()
    {
        using GgufTestFiles files = new();
        string modelPath = files.Model();
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaModelProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new(), [modelPath] = new() }
        }));
        using LLamaModelProvider invalid = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["missing.gguf"] = new() }
        });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => invalid.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
    }

    [TestMethod]
    public async Task DiscoveryAndConfiguration_AreImmutableSnapshots()
    {
        using GgufTestFiles files = new();
        files.Model();
        Dictionary<string, LLamaModelOptions> overrides = new() { ["model.gguf"] = new LLamaModelOptions { ToolProfile = "generic-json" } };
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath, ModelOverrides = overrides });
        overrides["model.gguf"] = new LLamaModelOptions { ToolProfile = "none" };
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual("generic-json", Options(model).ToolProfile);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)model.Properties!).Add("new", 1));
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ModelInfo>)provider.GetModelsAsync().GetAwaiter().GetResult()).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<LLamaCapabilityEvidence>)Report(model).Text.Evidence).Clear());
    }

    [TestMethod]
    public async Task ClientAndCatalog_UseEffectiveSnapshotsAndCanonicalPaths()
    {
        using GgufTestFiles files = new();
        files.Model("one/same.gguf");
        files.Model("two/same.gguf");
        using LLamaModelProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (model, context, layers) => new LLamaChatClient(
                LLamaModelCapabilities.VerifyText(model, new LLamaLoadedModelChecks(new Dictionary<string, string> { ["general.architecture"] = "llama" },
                    8192, false, true, false, true)), context, _ => new ScriptedBackend()));
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        IReadOnlyList<ModelInfo> oldCatalogSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> oldCatalog = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        ModelInfo original = Find(provider, Path.Combine(files.DirectoryPath, "one/same.gguf"));
        ModelInfo other = Find(provider, Path.Combine(files.DirectoryPath, "two/same.gguf"));
        using IChatClient client = provider.GetChatClient(original, 2048);
        ModelInfo effective = (ModelInfo)client.GetService(typeof(ModelInfo))!;
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        Assert.AreSame(report, Report(effective));
        Assert.AreEqual(8192, effective.ContextLength!.Value);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Text.Verification);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Image.Verification);
        Assert.IsTrue(report.Text.Evidence.Any(e => e.Source == LLamaEvidenceSource.Runtime));
        Assert.AreSame(effective, Find(provider, (string)original.Properties!["path"]));
        Assert.AreSame(other, Find(provider, (string)other.Properties!["path"]));
        Assert.AreNotSame(oldCatalogSnapshot, (await provider.GetModelsAsync()));
        Assert.AreSame(original, oldCatalog[0]);
        Assert.AreEqual(4096, original.ContextLength!.Value);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, Report(original).Text.Verification);
        Assert.IsNull(client.GetService(typeof(ModelInfo), "key"));
        Assert.IsNull(client.GetService(typeof(LLamaCapabilityReport), "key"));
        Assert.AreSame(client, client.GetService(typeof(IChatClient)));
    }

    [TestMethod]
    [DataRow(true, true, false, true)]
    [DataRow(false, false, false, true)]
    [DataRow(false, true, true, true)]
    [DataRow(false, true, false, false)]
    public void FailedRuntimeChecks_DoNotPublishVerifiedCapabilities(bool encoder, bool decoder, bool diffusion, bool template)
    {
        ModelInfo original = LlamaTestSupport.Model();
        Assert.ThrowsExactly<NotSupportedException>(() => LLamaModelCapabilities.VerifyText(original,
            new LLamaLoadedModelChecks(new Dictionary<string, string>(), 4096, encoder, decoder, diffusion, template)));
        Assert.AreEqual(LLamaVerificationStatus.Unverified, LLamaModelCapabilities.GetReport(original).Text.Verification);
    }

    [TestMethod]
    public async Task LegacyProviderOverloads_PreserveDirectoryBehavior()
    {
        using GgufTestFiles files = new();
        files.Model();
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama, files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.AreEqual("model", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);
        IModelProviderFactory custom = new UnsupportedFactory();
        Assert.ThrowsExactly<NotSupportedException>(() => custom.CreateLLamaProvider(new LLamaProviderOptions()));
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaModelProvider((string)null!));
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaModelProvider(" "));
    }

    [TestMethod]
    public async Task OversizedSidecarsAndInvalidInputLimits_Fail()
    {
        using GgufTestFiles files = new();
        string modelPath = files.Model();
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaModelProvider(new LLamaProviderOptions
            { ModelsDirectoryPath = files.DirectoryPath, Input = new LLamaInputOptions { MaxAttachmentBytes = 0 } }));
        File.WriteAllText(modelPath + ".simulacrum.json", new string(' ', 65_537));
        using LLamaModelProvider invalid = new(files.DirectoryPath);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => invalid.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
    }

    private static ModelInfo Find(IModelProvider provider, string path) =>
        provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => model.Supports(ModelOperations.Chat) == true).Single(m => LLamaConfiguration.PathComparer.Equals((string)m.Properties!["path"], Path.GetFullPath(path)));

    private static LLamaCapabilityReport Report(ModelInfo model) => (LLamaCapabilityReport)model.Properties!["llama.capabilities"];
    private static LLamaModelOptions Options(ModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];

    private sealed class UnsupportedFactory : IModelProviderFactory
    {
        public IModelProvider CreateProvider(Provider provider) => throw new NotSupportedException();
        public IModelProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null) => throw new NotSupportedException();
    }
}
