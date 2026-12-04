using System.Text.Json.Nodes;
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
    public void MetadataOnlyFixtures_AreDiscoveredWithoutTensors()
    {
        using GgufTestFiles files = new();
        string path = files.Model("renamed.GGUF", architecture: "qwen35");
        using IAIProvider provider = AIProviderFactory.Default.CreateLLamaProvider(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath });
        IModelInfo model = provider.SupportedModels.Single();
        Assert.AreEqual("renamed", model.Id);
        Assert.AreEqual(ModelPublishers.Unknown, model.Publisher);
        Assert.AreEqual("Test Model : BF16", model.Name);
        Assert.AreEqual(4096, model.ContextLength);
        Assert.AreEqual(4096, model.MaxTokens);
        Assert.AreEqual("qwen35", model.Properties!["arch"]);
        Assert.AreEqual(Path.GetFullPath(path), model.Properties["path"]);
        Assert.AreEqual(Features.None, model.Features);
        Assert.AreEqual(Modalities.Text | Modalities.Pdf, model.InputModality);
        Assert.AreEqual(Modalities.Text, model.OutputModality);
        LLamaCapabilityReport report = Report(model);
        Assert.IsTrue(report.Text.IsSupported);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Text.Verification);
    }

    [TestMethod]
    public void OrganizationMetadata_IsPreservedByCacheAndRuntimeCapabilitySnapshots()
    {
        using GgufTestFiles files = new();
        files.Write("authored.gguf", String("general.architecture", "llama"), Int("llama.context_length", 4096),
            String("general.organization", "Example Developer"), String("tokenizer.chat_template", "{{ messages }}"));
        using (LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory))
        {
            Assert.AreEqual("Example Developer", provider.SupportedModels.Single().Publisher);
        }

        using LLamaProvider restored = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        IModelInfo model = restored.SupportedModels.Single();
        IModelInfo effective = LlamaModelCapabilities.VerifyText(model, new LlamaLoadedModelChecks(
            new Dictionary<string, string> { ["general.architecture"] = "llama" }, 2048, false, true, false, true));
        Assert.AreEqual(model.Publisher, effective.Publisher);
        Assert.IsTrue(model.Equals(effective));
    }

    [TestMethod]
    public void OlderSnapshots_RediscoverPreviouslyDiscardedAuthorMetadata()
    {
        using GgufTestFiles files = new();
        files.Write("authored.gguf", String("general.architecture", "llama"), Int("llama.context_length", 4096),
            String("general.organization", "Example Developer"));
        using (LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory))
        {
            Assert.AreEqual("Example Developer", provider.SupportedModels.Single().Publisher);
        }

        string cacheFile = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cacheFile))!;
        JsonNode payload = envelope["payload"]!;
        payload.AsObject().Remove("version");
        payload["models"]![0]!["model"]!["metadata"]!.AsObject().Remove("general.author");
        File.WriteAllText(cacheFile, envelope.ToJsonString());

        using LLamaProvider restored = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        Assert.AreEqual("Example Developer", restored.SupportedModels.Single().Publisher);
    }

    [TestMethod]
    [DataRow(0u, "ALL_F32")]
    [DataRow(1u, "F16")]
    [DataRow(7u, "Q8_0")]
    [DataRow(15u, "Q4_K_M")]
    [DataRow(32u, "BF16")]
    [DataRow(38u, "MXFP4_MOE")]
    [DataRow(1024u, "GUESSED")]
    public void WeightFormat_PreservesDisplay(uint fileType, string label)
    {
        using GgufTestFiles files = new();
        files.Model(fileType: fileType);
        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        Assert.AreEqual("Test Model : " + label, provider.SupportedModels.Single().Name);
    }

    [TestMethod]
    public void MissingMetadata_UsesFilenameAndGuessedWeightFormat()
    {
        using GgufTestFiles files = new();
        files.Model("no-options.gguf", name: null, fileType: null, template: null);
        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        IModelInfo model = provider.SupportedModels.Single();
        Assert.AreEqual("no-options : GUESSED", model.Name);
        Assert.AreEqual(LLamaSupportState.Unknown, Report(model).Text.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, Report(model).Text.Verification);
    }

    [TestMethod]
    public void Projectors_AreExcludedDespiteChatMetadata()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Projector("renamed-llama-instruct.gguf");
        files.Projector("audio.gguf", vision: false, audio: true);
        files.Write("projector-type.gguf", String("general.architecture", "llama"), Int("llama.context_length", 4096),
            String("general.type", "projector"));
        files.Write("projector-flags.gguf", String("general.architecture", "llama"), Int("llama.context_length", 4096),
            Bool("clip.has_vision_encoder", false));
        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        Assert.HasCount(1, provider.SupportedModels);
        Assert.AreEqual("model", provider.SupportedModels[0].Id);
    }

    [TestMethod]
    public void InvalidFiles_AreSkippedWithoutHidingKnownModels()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Model("zero-context.gguf", contextLength: 0);
        files.Write("no-arch.gguf", Int("llama.context_length", 4096));
        File.WriteAllBytes(Path.Combine(files.DirectoryPath, "truncated.gguf"), [0x47, 0x47]);
        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        Assert.AreEqual("model", provider.SupportedModels.Single().Id);
    }

    [TestMethod]
    public void UniqueSiblingPair_InfersVisionAndKeepsUnsupportedPathsDisabled()
    {
        using GgufTestFiles files = new();
        files.Model();
        string projector = files.Projector(audio: true);
        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        IModelInfo model = provider.SupportedModels.Single();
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
        Assert.AreEqual(Features.None, model.Features);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AmbiguousDirectories_DoNotPairAutomatically(bool multipleModels)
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

        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        foreach (IModelInfo model in provider.SupportedModels)
        {
            Assert.IsNull(Options(model).ProjectorPath);
            Assert.AreEqual(LLamaSupportState.Unknown, Report(model).Image.ModelSupport);
        }
    }

    [TestMethod]
    public void Pairing_RemainsLocalToEachDirectory()
    {
        using GgufTestFiles files = new();
        files.Model("one/model.gguf");
        string projector = files.Projector("two/projector.gguf");
        files.Model("two/model.gguf");
        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        IModelInfo one = Find(provider, Path.Combine(files.DirectoryPath, "one/model.gguf"));
        IModelInfo two = Find(provider, Path.Combine(files.DirectoryPath, "two/model.gguf"));
        Assert.IsNull(Options(one).ProjectorPath);
        Assert.AreEqual(projector, Options(two).ProjectorPath);
    }

    [TestMethod]
    public void OverridePaths_ResolveFromSourceAndUseFieldwisePrecedence()
    {
        using GgufTestFiles files = new();
        string modelPath = files.Model("nested/model.gguf");
        string sidecarProjector = files.Projector("nested/projector.gguf");
        string overrideProjector = files.Projector("override.gguf");
        File.WriteAllText(modelPath + ".simulacrum.json",
            "{\"schemaVersion\":1,\"projectorPath\":\"projector.gguf\",\"toolProfile\":\"generic-json\",\"enableVision\":true}");
        using LLamaProvider inherited = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["nested/./model.gguf"] = new() { ToolProfile = "none" } }
        }, cacheDirectory: files.CacheDirectory);
        LLamaModelOptions inheritedOptions = Options(inherited.SupportedModels.Single());
        Assert.AreEqual(sidecarProjector, inheritedOptions.ProjectorPath);
        Assert.IsTrue(inheritedOptions.EnableVision!.Value);
        Assert.AreEqual("none", inheritedOptions.ToolProfile);

        using LLamaProvider overridden = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions>
                { [modelPath] = new() { ProjectorPath = "override.gguf", EnableVision = false } }
        }, cacheDirectory: files.CacheDirectory);
        IModelInfo model = overridden.SupportedModels.Single();
        Assert.AreEqual(overrideProjector, Options(model).ProjectorPath);
        Assert.IsFalse(Options(model).EnableVision!.Value);
        Assert.AreEqual("generic-json", Options(model).ToolProfile);
        Assert.AreEqual(LLamaSupportState.Unsupported, Report(model).Image.ModelSupport);
        Assert.IsFalse(Report(model).Image.IsSupported);
        Assert.IsTrue(Report(model).Image.Evidence.Any(e => e.Source == LLamaEvidenceSource.Configuration && e.Description.Contains("programmatic")));
    }

    [TestMethod]
    public void ExplicitProjector_CanBeOutsideDiscoveryDirectory()
    {
        using GgufTestFiles models = new();
        using GgufTestFiles projectors = new();
        models.Model();
        string projector = projectors.Projector();
        using LLamaProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = models.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ProjectorPath = projector } }
        }, cacheDirectory: models.CacheDirectory);
        Assert.AreEqual(projector, Options(provider.SupportedModels.Single()).ProjectorPath);
        Assert.AreEqual(LLamaSupportState.Supported, Report(provider.SupportedModels.Single()).Image.ModelSupport);
    }

    [TestMethod]
    public void IdenticalBasenames_HaveIndependentCanonicalOverrides()
    {
        using GgufTestFiles files = new();
        files.Model("one/same.gguf");
        files.Model("two/same.gguf");
        using LLamaProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions>
                { ["one/same.gguf"] = new() { ToolProfile = "none" }, ["two/same.gguf"] = new() { ToolProfile = "generic-json" } }
        }, cacheDirectory: files.CacheDirectory);
        Assert.HasCount(2, provider.SupportedModels);
        Assert.IsTrue(provider.SupportedModels.All(m => m.Id == "same"));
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
    public void InvalidSidecars_ReportActionableErrors(string json)
    {
        using GgufTestFiles files = new();
        string sidecar = files.Model() + ".simulacrum.json";
        File.WriteAllText(sidecar, json);
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(files.DirectoryPath, cacheDirectory: files.CacheDirectory));
        Assert.Contains(sidecar, error.Message);
    }

    [TestMethod]
    [DataRow("unrecognized")]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    [DataRow("")]
    public void UnsupportedNativeProfiles_FailWithoutClaimingCompatibility(string profile)
    {
        using GgufTestFiles files = new();
        files.Model(template: "tools <tool_call> architecture alone is insufficient");
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ToolProfile = profile } }
        }, cacheDirectory: files.CacheDirectory));
        Assert.Contains("toolProfile", error.Message);
        Assert.Contains("implemented", error.Message);
    }

    [TestMethod]
    public void TemplateKeywords_DoNotInferFunctionSupport()
    {
        using GgufTestFiles files = new();
        files.Model(template: "tools <tool_call>", architecture: "qwen35");
        using LLamaProvider provider = new(files.DirectoryPath, cacheDirectory: files.CacheDirectory);
        LLamaCapabilityReport report = Report(provider.SupportedModels.Single());
        Assert.AreEqual(LLamaSupportState.Unknown, report.Functions.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Functions.Verification);
        Assert.IsFalse(report.Functions.IsSupported);
    }

    [TestMethod]
    public void InvalidVisionConfiguration_FailsClearly()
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
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(new LLamaProviderOptions
            {
                ModelsDirectoryPath = files.DirectoryPath,
                ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = options }
            }, cacheDirectory: files.CacheDirectory));
            Assert.Contains("model.gguf", error.Message);
            Assert.IsTrue(error.Message.Contains("projectorPath") || error.Message.Contains("enableVision"));
        }
    }

    [TestMethod]
    public void DuplicateKeysAndUnknownOverrideTargets_Fail()
    {
        using GgufTestFiles files = new();
        string modelPath = files.Model();
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new(), [modelPath] = new() }
        }, cacheDirectory: files.CacheDirectory));
        Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["missing.gguf"] = new() }
        }, cacheDirectory: files.CacheDirectory));
    }

    [TestMethod]
    public void DiscoveryAndConfiguration_AreImmutableSnapshots()
    {
        using GgufTestFiles files = new();
        files.Model();
        Dictionary<string, LLamaModelOptions> overrides = new() { ["model.gguf"] = new LLamaModelOptions { ToolProfile = "generic-json" } };
        using LLamaProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath, ModelOverrides = overrides }, cacheDirectory: files.CacheDirectory);
        IModelInfo model = provider.SupportedModels.Single();
        overrides["model.gguf"] = new LLamaModelOptions { ToolProfile = "none" };
        Assert.AreEqual("generic-json", Options(model).ToolProfile);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)model.Properties!).Add("new", 1));
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)provider.SupportedModels).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<LLamaCapabilityEvidence>)Report(model).Text.Evidence).Clear());
    }

    [TestMethod]
    public void ClientAndCatalog_UseEffectiveSnapshotsAndCanonicalPaths()
    {
        using GgufTestFiles files = new();
        files.Model("one/same.gguf");
        files.Model("two/same.gguf");
        using LLamaProvider provider = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (model, context, layers) => new LLamaChatClient(
                LlamaModelCapabilities.VerifyText(model, new LlamaLoadedModelChecks(new Dictionary<string, string> { ["general.architecture"] = "llama" },
                    8192, false, true, false, true)), context, _ => new ScriptedBackend()), cacheDirectory: files.CacheDirectory);
        IReadOnlyList<IModelInfo> oldCatalog = provider.SupportedModels;
        IModelInfo original = Find(provider, Path.Combine(files.DirectoryPath, "one/same.gguf"));
        IModelInfo other = Find(provider, Path.Combine(files.DirectoryPath, "two/same.gguf"));
        using IChatClient client = provider.GetChatClient(original, 2048);
        IModelInfo effective = (IModelInfo)client.GetService(typeof(IModelInfo))!;
        LLamaCapabilityReport report = (LLamaCapabilityReport)client.GetService(typeof(LLamaCapabilityReport))!;
        Assert.AreSame(report, Report(effective));
        Assert.AreEqual(8192, effective.ContextLength);
        Assert.AreEqual(LLamaVerificationStatus.Verified, report.Text.Verification);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Image.Verification);
        Assert.IsTrue(report.Text.Evidence.Any(e => e.Source == LLamaEvidenceSource.Runtime));
        Assert.AreSame(effective, Find(provider, (string)original.Properties!["path"]));
        Assert.AreSame(other, Find(provider, (string)other.Properties!["path"]));
        Assert.AreNotSame(oldCatalog, provider.SupportedModels);
        Assert.AreSame(original, oldCatalog[0]);
        Assert.AreEqual(4096, original.ContextLength);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, Report(original).Text.Verification);
        Assert.IsNull(client.GetService(typeof(IModelInfo), "key"));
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
        IModelInfo original = LlamaTestSupport.Model();
        Assert.ThrowsExactly<NotSupportedException>(() => LlamaModelCapabilities.VerifyText(original,
            new LlamaLoadedModelChecks(new Dictionary<string, string>(), 4096, encoder, decoder, diffusion, template)));
        Assert.AreEqual(LLamaVerificationStatus.Unverified, LlamaModelCapabilities.GetReport(original).Text.Verification);
    }

    [TestMethod]
    public void LegacyProviderOverloads_PreserveDirectoryBehavior()
    {
        using GgufTestFiles files = new();
        files.Model();
        using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.LLama, files.DirectoryPath);
        Assert.AreEqual("model", provider.SupportedModels.Single().Id);
        IAIProviderFactory custom = new UnsupportedFactory();
        Assert.ThrowsExactly<NotSupportedException>(() => custom.CreateLLamaProvider(new LLamaProviderOptions()));
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaProvider((string)null!));
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaProvider(" "));
    }

    [TestMethod]
    public void OversizedSidecarsAndInvalidInputLimits_Fail()
    {
        using GgufTestFiles files = new();
        string modelPath = files.Model();
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaProvider(new LLamaProviderOptions
            { ModelsDirectoryPath = files.DirectoryPath, Input = new LLamaInputOptions { MaxAttachmentBytes = 0 } }, cacheDirectory: files.CacheDirectory));
        File.WriteAllText(modelPath + ".simulacrum.json", new string(' ', 65_537));
        Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(files.DirectoryPath, cacheDirectory: files.CacheDirectory));
    }

    private static IModelInfo Find(IAIProvider provider, string path) =>
        provider.SupportedModels.Single(m => LlamaConfiguration.PathComparer.Equals((string)m.Properties!["path"], Path.GetFullPath(path)));

    private static LLamaCapabilityReport Report(IModelInfo model) => (LLamaCapabilityReport)model.Properties!["llama.capabilities"];
    private static LLamaModelOptions Options(IModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];

    private sealed class UnsupportedFactory : IAIProviderFactory
    {
        public IAIProvider CreateProvider(Provider provider) => throw new NotSupportedException();
        public IAIProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null) => throw new NotSupportedException();
    }
}