using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients;
using Simulacrum.AI.Extensions;

namespace Simulacrum.AI.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ReasoningValidationTests
{
    [TestMethod]
    public void RegistryModelsAndPresetsSatisfyBothBases()
    {
        IEnumerable<IModelInfo> models = ModelRegistry.OpenAI.AllModels
            .Concat(ModelRegistry.AzureOpenAI.AllModels).Concat(ModelRegistry.Anthropic.AllModels)
            .Concat(ModelRegistry.Google.AllModels).Concat(ModelRegistry.DeepSeek.AllModels);
        foreach (IModelInfo model in models)
        {
            ReasoningEffort[] efforts = model.Reasoning.SupportedEfforts!;
            Assert.AreSame(model, new CloudProbe(model).ModelInfo);
            Assert.AreSame(model, new CoreProbe(model).ModelInfo);
            Assert.AreEqual(efforts.Contains(ReasoningEffort.None), model.Reasoning.CanDisable);
            foreach (ReasoningEffort effort in efforts)
            {
                CheckBoth(model, new() { Reasoning = new() { Effort = effort } });
            }
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(8)]
    [DataRow(9)]
    public void InvalidCapabilitiesAreRejectedByBothBases(int scenario)
    {
        ReasoningCapabilities capabilities = scenario switch
        {
            0 => new() { CanDisable = true },
            1 => new() { MinimalReasoning = true },
            2 => new() { MaxReasoning = true },
            3 => new() { SupportedEfforts = [ReasoningEffort.Low] },
            4 => new() { IsSupported = true, SupportedEfforts = [ReasoningEffort.Low, ReasoningEffort.Low] },
            5 => new() { IsSupported = true, SupportedEfforts = [(ReasoningEffort)999] },
            6 => new() { IsSupported = true, SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low] },
            7 => new() { IsSupported = true, CanDisable = true, SupportedEfforts = [ReasoningEffort.Low] },
            8 => new() { IsSupported = true, SupportedEfforts = [] },
            _ => new() { IsSupported = true, CanDisable = true, SupportedEfforts = [ReasoningEffort.None] }
        };
        IModelInfo model = ReasoningTestSupport.Model(capabilities);
        Assert.ThrowsExactly<ArgumentException>(() => new CloudProbe(model));
        Assert.ThrowsExactly<ArgumentException>(() => new CoreProbe(model));
    }

    [TestMethod]
    public void NullAndUntrustedMetadataFailDeliberately()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new CloudProbe(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new CoreProbe(null!));
        foreach (IModelInfo model in new IModelInfo[]
        {
            new UntrustedModel { Id = " " }, new UntrustedModel { Name = "\t" },
            new UntrustedModel { Reasoning = null! }
        })
        {
            Assert.ThrowsExactly<ArgumentException>(() => new CloudProbe(model));
            Assert.ThrowsExactly<ArgumentException>(() => new CoreProbe(model));
        }
        foreach (IModelInfo model in new IModelInfo[]
        {
            new UntrustedModel { MaxTokens = 0 }, new UntrustedModel { MaxTokens = -1 },
            new UntrustedModel { ContextLength = 0 }, new UntrustedModel { ContextLength = -1 }
        })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CloudProbe(model));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CoreProbe(model));
        }
    }

    [TestMethod]
    public void NonReasoningModelsAcceptOrdinaryAndInertOptions()
    {
        foreach (ReasoningEffort[]? efforts in new ReasoningEffort[]?[] { null, [], [ReasoningEffort.None] })
        {
            IModelInfo model = ReasoningTestSupport.Model(new() { SupportedEfforts = efforts });
            foreach (ChatOptions? options in new ChatOptions?[]
            {
                null, new(), new() { Temperature = 0.7f }, new() { Reasoning = new() },
                new() { Reasoning = new() { Effort = ReasoningEffort.None, Output = ReasoningOutput.None } },
                new() { ReasoningEffortOverride = "" }
            })
            {
                CheckBoth(model, options);
                Assert.AreEqual(default, ReasoningValidation.ResolveOptions(model, options));
            }
            AssertUnsupportedBoth(model, new() { Reasoning = new() { Effort = ReasoningEffort.Low } });
            AssertUnsupportedBoth(model, new() { Reasoning = new() { Output = ReasoningOutput.Full } });
            AssertUnsupportedBoth(model, new() { ReasoningEffortOverride = "max" });
        }
    }

    [TestMethod]
    public void MandatoryModelsRejectDisablingButAcceptDefaultAndOutputOnlyRequests()
    {
        IModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.MandatoryMax);
        CheckBoth(model, null);
        CheckBoth(model, new() { Reasoning = new() });
        foreach (ReasoningOutput output in Enum.GetValues<ReasoningOutput>())
        {
            CheckBoth(model, new() { Reasoning = new() { Output = output } });
        }
        AssertUnsupportedBoth(model, new() { Reasoning = new() { Effort = ReasoningEffort.None } });
    }

    [TestMethod]
    public void UnknownEffortsAllowDefaultsAndOnlyConfirmedControls()
    {
        IModelInfo unknown = ReasoningTestSupport.Model(new() { IsSupported = true });
        CheckBoth(unknown, null);
        CheckBoth(unknown, new() { Reasoning = new() { Output = ReasoningOutput.Summary } });
        foreach (ReasoningEffort effort in Enum.GetValues<ReasoningEffort>())
        {
            AssertUnsupportedBoth(unknown, new() { Reasoning = new() { Effort = effort } });
        }
        IModelInfo confirmed = ReasoningTestSupport.Model(new()
        {
            IsSupported = true, CanDisable = true, MaxReasoning = true, MinimalReasoning = true
        });
        CheckBoth(confirmed, new() { Reasoning = new() { Effort = ReasoningEffort.None } });
        CheckBoth(confirmed, new() { ReasoningEffortOverride = "max" });
        CheckBoth(confirmed, new() { ReasoningEffortOverride = "minimal" });
    }

    [TestMethod]
    [DataRow("max")]
    [DataRow("minimal")]
    public void SupportedOverrideWinsWithoutMutatingOptions(string effortOverride)
    {
        IModelInfo model = ReasoningTestSupport.Model(new()
        {
            IsSupported = true, MaxReasoning = true, MinimalReasoning = true, SupportedEfforts = [ReasoningEffort.High]
        });
        ChatOptions options = new()
        {
            ReasoningEffortOverride = effortOverride,
            Reasoning = new() { Effort = ReasoningEffort.None, Output = ReasoningOutput.None }
        };
        CheckBoth(model, options);
        Assert.AreEqual(new ReasoningSelection(null, effortOverride, ReasoningOutput.None), ReasoningValidation.ResolveOptions(model, options));
        Assert.AreEqual(ReasoningEffort.None, options.Reasoning.Effort);
        Assert.AreEqual(effortOverride, options.ReasoningEffortOverride);
        CheckBoth(model, new() { ReasoningEffortOverride = effortOverride });
    }

    [TestMethod]
    public void NativeOnlyEffortsCanRepresentEnabledReasoning()
    {
        IModelInfo model = ReasoningTestSupport.Model(new() { IsSupported = true, MaxReasoning = true, SupportedEfforts = [] });
        CheckBoth(model, new() { ReasoningEffortOverride = "max" });
        AssertUnsupportedBoth(model, new() { Reasoning = new() { Effort = ReasoningEffort.High } });
    }

    [TestMethod]
    [DataRow(" ")]
    [DataRow("MAX")]
    [DataRow("high")]
    public void MalformedOverridesFailAsArguments(string value)
    {
        IModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax);
        ChatOptions options = new() { ReasoningEffortOverride = value };
        Assert.ThrowsExactly<ArgumentException>(() => new CloudProbe(model).Check(options));
        Assert.ThrowsExactly<ArgumentException>(() => new CoreProbe(model).Check(options));
    }

    [TestMethod]
    public void UndefinedOptionsAndWrongOverrideTypesAreRejected()
    {
        IModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax);
        foreach (ChatOptions options in new ChatOptions[]
        {
            new() { Reasoning = new() { Effort = (ReasoningEffort)999 } },
            new() { Reasoning = new() { Output = (ReasoningOutput)999 }, ReasoningEffortOverride = "max" }
        })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CloudProbe(model).Check(options));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CoreProbe(model).Check(options));
        }
        ChatOptions wrongType = new() { AdditionalProperties = new() { ["reasoning.effort.override"] = 5 } };
        Assert.ThrowsExactly<ArgumentException>(() => new CloudProbe(model).Check(wrongType));
        Assert.ThrowsExactly<ArgumentException>(() => new CoreProbe(model).Check(wrongType));
    }

    [TestMethod]
    public void CapabilityMutationCannotBypassValidation()
    {
        ReasoningEffort[] efforts = [ReasoningEffort.Low];
        IModelInfo model = ReasoningTestSupport.Model(new() { IsSupported = true, SupportedEfforts = efforts });
        CloudProbe cloud = new(model);
        CoreProbe core = new(model);
        efforts[0] = (ReasoningEffort)999;
        Assert.ThrowsExactly<ArgumentException>(() => cloud.Check(null));
        Assert.ThrowsExactly<ArgumentException>(() => core.Check(null));
    }

    private static void CheckBoth(IModelInfo model, ChatOptions? options)
    {
        new CloudProbe(model).Check(options);
        new CoreProbe(model).Check(options);
        new CoreProbe(model).CheckReasoning(options?.ReasoningEffortOverride is not null ? null : options?.Reasoning);
    }

    private static void AssertUnsupportedBoth(IModelInfo model, ChatOptions options)
    {
        SimulacrumException cloud = Assert.ThrowsExactly<SimulacrumException>(() => new CloudProbe(model).Check(options));
        SimulacrumException core = Assert.ThrowsExactly<SimulacrumException>(() => new CoreProbe(model).Check(options));
        Assert.AreEqual(cloud.Message, core.Message);
        StringAssert.Contains(cloud.Message, model.Id);
    }

    private sealed class CloudProbe(IModelInfo model) : ChatClientBase(model)
    {
        public void Check(ChatOptions? options) => this.ValidateOptions(options);
    }

    private sealed class CoreProbe(IModelInfo model) : ChatClientBase(model)
    {
        public void Check(ChatOptions? options) => this.ValidateOptions(options);
        public void CheckReasoning(ReasoningOptions? options) => this.ValidateReasoningOptions(options);
    }

    private sealed class UntrustedModel : IModelInfo
    {
        public string Id { get; init; } = "test";
        public string Name { get; init; } = "Test";
        public int MaxTokens { get; init; } = 100;
        public int ContextLength { get; init; } = 1000;
        public ReasoningCapabilities Reasoning { get; init; } = ReasoningCapabilities.None;
        public Provider Provider => Provider.OpenAI;
        public string Tokenizer => "";
        public IPricing? Pricing => null;
        public Features Features => Features.None;
        public Modalities InputModality => Modalities.Text;
        public Modalities OutputModality => Modalities.Text;
        public IReadOnlyDictionary<string, object>? Properties => null;
        public bool Equals(IModelInfo? other) => ReferenceEquals(this, other);
    }
}

internal static class ReasoningTestSupport
{
    public static ModelInfo Model(ReasoningCapabilities reasoning, Provider provider = Provider.OpenAI)
        => new(provider, "test-model", "Test Model", 100, 1000, Features.None,
            Modalities.Text, Modalities.Text, reasoning: reasoning);
}
