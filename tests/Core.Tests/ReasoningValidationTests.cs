using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Extensions;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ReasoningValidationTests
{
    [TestMethod]
    public void RegistryModelsAndPresets_AreValidForCloudAndCoreClients()
    {
        IEnumerable<ModelInfo> models = ModelRegistry.OpenAI.AllModels
            .Concat(ModelRegistry.Anthropic.AllModels)
            .Concat(ModelRegistry.Google.AllModels).Concat(ModelRegistry.DeepSeek.AllModels);
        foreach (ModelInfo model in models)
        {
            IReadOnlyList<ReasoningEffort> efforts = model.Reasoning.SupportedEfforts!;
            Assert.AreSame(model, new CloudProbe(model).ModelInfo);
            Assert.AreSame(model, new CoreProbe(model).ModelInfo);
            Assert.AreEqual(efforts.Contains(ReasoningEffort.None), model.Reasoning.CanDisable);
            foreach (ReasoningEffort effort in efforts)
            {
                CheckBoth(model, new ChatOptions { Reasoning = new ReasoningOptions { Effort = effort } });
            }
        }
    }

    [TestMethod]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(7)]
    public void InvalidCapabilities_AreRejectedByCloudAndCoreClients(int scenario)
    {
        ReasoningCapabilities capabilities = scenario switch
        {
            0 => new ReasoningCapabilities { CanDisable = true },
            1 => new ReasoningCapabilities { MinimalReasoning = true },
            2 => new ReasoningCapabilities { MaxReasoning = true },
            3 => new ReasoningCapabilities { SupportedEfforts = [ReasoningEffort.Low] },
            4 => new ReasoningCapabilities { IsSupported = true, SupportedEfforts = [ReasoningEffort.Low, ReasoningEffort.Low] },
            5 => new ReasoningCapabilities { IsSupported = true, SupportedEfforts = [(ReasoningEffort)999] },
            6 => new ReasoningCapabilities { IsSupported = true, SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low] },
            7 => new ReasoningCapabilities { IsSupported = true, CanDisable = true, SupportedEfforts = [ReasoningEffort.Low] },
            8 => new ReasoningCapabilities { IsSupported = true, SupportedEfforts = [] },
            _ => new ReasoningCapabilities { IsSupported = true, CanDisable = true, SupportedEfforts = [ReasoningEffort.None] }
        };
        ModelInfo model = ReasoningTestSupport.Model(capabilities);
        Assert.ThrowsExactly<ArgumentException>(() => new CloudProbe(model));
        Assert.ThrowsExactly<ArgumentException>(() => new CoreProbe(model));
    }

    [TestMethod]
    public void NullMetadata_IsRejectedAndPartialMetadataIsAccepted()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new CloudProbe(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new CoreProbe(null!));
        ModelInfo partial = new("test");
        Assert.AreSame(partial, new CloudProbe(partial).ModelInfo);
        Assert.AreSame(partial, new CoreProbe(partial).ModelInfo);
    }

    [TestMethod]
    public void NonReasoningModels_AcceptOrdinaryAndInertOptions()
    {
        foreach (ReasoningEffort[]? efforts in new ReasoningEffort[]?[] { null, [], [ReasoningEffort.None] })
        {
            ModelInfo model = ReasoningTestSupport.Model(new ReasoningCapabilities { IsSupported = false, SupportedEfforts = efforts });
            foreach (ChatOptions? options in new ChatOptions?[]
                     {
                         null, new(), new() { Temperature = 0.7f }, new() { Reasoning = new ReasoningOptions() },
                         new() { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None, Output = ReasoningOutput.None } },
                         new() { ReasoningEffortOverride = "" }
                     })
            {
                CheckBoth(model, options);
                Assert.AreEqual(default, ReasoningValidation.ResolveOptions(model, options));
            }

            AssertUnsupportedBoth(model, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low } });
            AssertUnsupportedBoth(model, new ChatOptions { Reasoning = new ReasoningOptions { Output = ReasoningOutput.Full } });
            AssertUnsupportedBoth(model, new ChatOptions { ReasoningEffortOverride = "max" });
        }
    }

    [TestMethod]
    public void MandatoryReasoning_RejectsDisablingButAcceptsOutputOnly()
    {
        ModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.MandatoryMax);
        CheckBoth(model, null);
        CheckBoth(model, new ChatOptions { Reasoning = new ReasoningOptions() });
        foreach (ReasoningOutput output in Enum.GetValues<ReasoningOutput>())
        {
            CheckBoth(model, new ChatOptions { Reasoning = new ReasoningOptions { Output = output } });
        }

        AssertUnsupportedBoth(model, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
    }

    [TestMethod]
    public void UnknownEfforts_AcceptDefaultsAndConfirmedControls()
    {
        ModelInfo unknown = ReasoningTestSupport.Model(new ReasoningCapabilities { IsSupported = true });
        CheckBoth(unknown, null);
        CheckBoth(unknown, new ChatOptions { Reasoning = new ReasoningOptions { Output = ReasoningOutput.Summary } });
        foreach (ReasoningEffort effort in Enum.GetValues<ReasoningEffort>())
        {
            AssertUnsupportedBoth(unknown, new ChatOptions { Reasoning = new ReasoningOptions { Effort = effort } });
        }

        ModelInfo confirmed = ReasoningTestSupport.Model(new ReasoningCapabilities
        {
            IsSupported = true, CanDisable = true, MaxReasoning = true, MinimalReasoning = true
        });
        CheckBoth(confirmed, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        CheckBoth(confirmed, new ChatOptions { ReasoningEffortOverride = "max" });
        CheckBoth(confirmed, new ChatOptions { ReasoningEffortOverride = "minimal" });
    }

    [TestMethod]
    [DataRow("max")]
    [DataRow("minimal")]
    public void SupportedOverride_TakesPrecedenceWithoutMutatingOptions(string effortOverride)
    {
        ModelInfo model = ReasoningTestSupport.Model(new ReasoningCapabilities
        {
            IsSupported = true, MaxReasoning = true, MinimalReasoning = true, SupportedEfforts = [ReasoningEffort.High]
        });
        ChatOptions options = new()
        {
            ReasoningEffortOverride = effortOverride,
            Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None, Output = ReasoningOutput.None }
        };
        CheckBoth(model, options);
        Assert.AreEqual(new ReasoningSelection(null, effortOverride, ReasoningOutput.None), ReasoningValidation.ResolveOptions(model, options));
        Assert.AreEqual(ReasoningEffort.None, options.Reasoning.Effort);
        Assert.AreEqual(effortOverride, options.ReasoningEffortOverride);
        CheckBoth(model, new ChatOptions { ReasoningEffortOverride = effortOverride });
    }

    [TestMethod]
    public void NativeOnlyEfforts_CanEnableReasoning()
    {
        ModelInfo model = ReasoningTestSupport.Model(new ReasoningCapabilities { IsSupported = true, MaxReasoning = true, SupportedEfforts = [] });
        CheckBoth(model, new ChatOptions { ReasoningEffortOverride = "max" });
        AssertUnsupportedBoth(model, new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High } });
    }

    [TestMethod]
    [DataRow(" ")]
    [DataRow("MAX")]
    [DataRow("high")]
    public void MalformedOverrides_ThrowArgumentExceptions(string value)
    {
        ModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax);
        ChatOptions options = new() { ReasoningEffortOverride = value };
        Assert.ThrowsExactly<ArgumentException>(() => new CloudProbe(model).Check(options));
        Assert.ThrowsExactly<ArgumentException>(() => new CoreProbe(model).Check(options));
    }

    [TestMethod]
    public void UndefinedOptionsAndWrongOverrideTypes_AreRejected()
    {
        ModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax);
        foreach (ChatOptions options in new ChatOptions[]
                 {
                     new() { Reasoning = new ReasoningOptions { Effort = (ReasoningEffort)999 } },
                     new() { Reasoning = new ReasoningOptions { Output = (ReasoningOutput)999 }, ReasoningEffortOverride = "max" }
                 })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CloudProbe(model).Check(options));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CoreProbe(model).Check(options));
        }

        ChatOptions wrongType = new() { AdditionalProperties = new AdditionalPropertiesDictionary { ["reasoning.effort.override"] = 5 } };
        Assert.ThrowsExactly<ArgumentException>(() => new CloudProbe(model).Check(wrongType));
        Assert.ThrowsExactly<ArgumentException>(() => new CoreProbe(model).Check(wrongType));
    }

    [TestMethod]
    public void CapabilityInputMutation_LeavesClientsUnchanged()
    {
        ReasoningEffort[] efforts = [ReasoningEffort.Low];
        ModelInfo model = ReasoningTestSupport.Model(new ReasoningCapabilities { IsSupported = true, SupportedEfforts = efforts });
        CloudProbe cloud = new(model);
        CoreProbe core = new(model);
        efforts[0] = (ReasoningEffort)999;
        cloud.Check(null);
        core.Check(null);
        Assert.AreEqual(ReasoningEffort.Low, model.Reasoning.SupportedEfforts![0]);
    }

    private static void CheckBoth(ModelInfo model, ChatOptions? options)
    {
        new CloudProbe(model).Check(options);
        new CoreProbe(model).Check(options);
        new CoreProbe(model).CheckReasoning(options?.ReasoningEffortOverride is not null ? null : options?.Reasoning);
    }

    private static void AssertUnsupportedBoth(ModelInfo model, ChatOptions options)
    {
        SimulacrumException cloud = Assert.ThrowsExactly<SimulacrumException>(() => new CloudProbe(model).Check(options));
        SimulacrumException core = Assert.ThrowsExactly<SimulacrumException>(() => new CoreProbe(model).Check(options));
        Assert.AreEqual(cloud.Message, core.Message);
        StringAssert.Contains(cloud.Message, model.Id);
    }

    private sealed class CloudProbe(ModelInfo model) : ChatClientBase(model)
    {
        public void Check(ChatOptions? options) => this.ValidateOptions(options);
    }

    private sealed class CoreProbe(ModelInfo model) : ChatClientBase(model)
    {
        public void Check(ChatOptions? options) => this.ValidateOptions(options);
        public void CheckReasoning(ReasoningOptions? options) => this.ValidateReasoningOptions(options);
    }

}

internal static class ReasoningTestSupport
{
    public static ModelInfo Model(ReasoningCapabilities reasoning, string publisher = ModelPublishers.OpenAI)
        => new ModelInfo("test-model")
        {
            Publisher = publisher,
            Name = "Test Model",
            MaxOutputTokens = 100,
            ContextLength = 1000,
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Reasoning = reasoning,
            Capabilities = new ModelCapabilities { Chat = true, Functions = false }
        };
}