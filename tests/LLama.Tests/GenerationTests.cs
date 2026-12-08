using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class GenerationTests
{
    [TestMethod]
    public void TokenLimit_CountsLastUnevaluatedToken()
    {
        using ScriptedBackend backend = new()
        {
            Tokens = Enumerable.Range(0, 10).Select(_ => new ScriptedToken("x")).ToArray()
        };
        LLamaGenerationResult result = Run(backend, 10);
        Assert.AreEqual(ChatFinishReason.Length, result.FinishReason);
        Assert.AreEqual(100, result.InputTokens);
        Assert.AreEqual(10, result.OutputTokens);
        Assert.AreEqual("xxxxxxxxxx", result.RawText);
        Assert.AreEqual(109, backend.Evaluations.Sum(e => e.Tokens.Length));
        Assert.AreEqual(108, backend.Evaluations[^1].Position);
        UsageDetails usage = result.ToUsageDetails();
        Assert.AreEqual(100L, usage.InputTokenCount);
        Assert.AreEqual(10L, usage.OutputTokenCount);
        Assert.AreEqual(110L, usage.TotalTokenCount);
        Assert.AreEqual(0L, usage.CachedInputTokenCount);
        Assert.IsNull(usage.ReasoningTokenCount);
        Assert.AreEqual(999L, usage.AdditionalCounts!["llama.prompt_eval_tokens"]);
        Assert.AreEqual(TimeSpan.FromMilliseconds(3), result.ToAdditionalProperties()["llama.prompt_eval_duration"]);
        Assert.IsTrue(backend.TimingsReset && backend.PerformanceRead);
    }

    [TestMethod]
    public void PromptBatches_RequestOnlyFinalLogits()
    {
        using ScriptedBackend backend = new() { PromptLength = 65, BatchSize = 32, Tokens = [new ScriptedToken("", true)] };
        Run(backend, 1);
        CollectionAssert.AreEqual(new[] { 32, 32, 1 }, backend.Evaluations.Select(e => e.Tokens.Length).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 32, 64 }, backend.Evaluations.Select(e => e.Position).ToArray());
        CollectionAssert.AreEqual(new[] { false, false, true }, backend.Evaluations.Select(e => e.LogitsLast).ToArray());
    }

    [TestMethod]
    public void ImmediateEog_CountsOneTokenWithoutText()
    {
        using ScriptedBackend backend = new() { Tokens = [new ScriptedToken("must not decode EOG", true)] };
        LLamaGenerationResult result = Run(backend, 1);
        Assert.AreEqual(ChatFinishReason.Stop, result.FinishReason);
        Assert.AreEqual(1, result.OutputTokens);
        Assert.AreEqual(string.Empty, result.RawText);
    }

    [TestMethod]
    public void FinalSample_EogTakesPrecedenceOverLength()
    {
        using ScriptedBackend backend = new() { Tokens = [new ScriptedToken("answer"), new ScriptedToken("", true)] };
        LLamaGenerationResult result = Run(backend, 2);
        Assert.AreEqual(ChatFinishReason.Stop, result.FinishReason);
        Assert.AreEqual(2, result.OutputTokens);
    }

    [TestMethod]
    public void InvisibleTokens_CountTowardLimit()
    {
        using ScriptedBackend backend = new() { Tokens = [new ScriptedToken(""), new ScriptedToken(""), new ScriptedToken("answer")] };
        LLamaGenerationResult result = Run(backend, 3);
        Assert.AreEqual(3, result.OutputTokens);
        Assert.AreEqual("answer", result.RawText);
    }

    [TestMethod]
    public void ContextBudget_BoundsUnlimitedGeneration()
    {
        using ScriptedBackend backend = new() { ContextSize = 104, Tokens = [new ScriptedToken("1"), new ScriptedToken("2"), new ScriptedToken("3"), new ScriptedToken("4")] };
        LLamaGenerationResult result = Run(backend);
        Assert.AreEqual(ChatFinishReason.Length, result.FinishReason);
        Assert.AreEqual(4, result.OutputTokens);
        Assert.IsTrue(backend.Evaluations.All(e => e.Position + e.Tokens.Length <= 104));
    }

    [TestMethod]
    public void RequestedCapacity_IsHonoredWhenNativeCapacityIsLarger()
    {
        using ScriptedBackend backend = new() { ContextSize = 4096, Tokens = [new ScriptedToken("1"), new ScriptedToken("2")] };
        LLamaGenerationResult result = Run(backend, contextSize: 102);
        Assert.AreEqual(2, result.OutputTokens);
        Assert.AreEqual(ChatFinishReason.Length, result.FinishReason);
    }

    [TestMethod]
    public void ZeroBudgetAndFullContext_EvaluatePromptWithoutSampling()
    {
        using ScriptedBackend zero = new();
        using ScriptedBackend full = new() { ContextSize = 100 };
        foreach (LLamaGenerationResult result in new[] { Run(zero, 0), Run(full) })
        {
            Assert.AreEqual(0, result.OutputTokens);
            Assert.AreEqual(ChatFinishReason.Length, result.FinishReason);
            Assert.AreEqual(string.Empty, result.RawText);
        }

        Assert.AreEqual(0, zero.Samples);
        Assert.AreEqual(0, full.Samples);
        Assert.AreEqual(100, full.Evaluations.Sum(e => e.Tokens.Length));
    }

    [TestMethod]
    public void OversizedAndEmptyPrompts_FailBeforeEvaluation()
    {
        using ScriptedBackend oversized = new() { ContextSize = 99 };
        using ScriptedBackend empty = new() { PromptLength = 0 };
        Assert.ThrowsExactly<ContextOverflowException>(() => Run(oversized));
        Assert.ThrowsExactly<ArgumentException>(() => Run(empty));
        Assert.HasCount(0, oversized.Evaluations);
        Assert.HasCount(0, empty.Evaluations);
    }

    [TestMethod]
    public void StopSequences_SpanTokensAndWinAtOutputLimit()
    {
        using ScriptedBackend backend = new() { Tokens = [new ScriptedToken("answer <E"), new ScriptedToken("ND>discarded")] };
        LLamaGenerationResult result = Run(backend, 2, ["<END>"]);
        Assert.AreEqual("answer ", result.RawText);
        Assert.AreEqual(ChatFinishReason.Stop, result.FinishReason);
        Assert.AreEqual(2, result.OutputTokens);
    }

    [TestMethod]
    public void EarliestStop_WinsRegardlessOfListOrder()
    {
        using ScriptedBackend backend = new() { Tokens = [new ScriptedToken("answer STOP then END")] };
        LLamaGenerationResult result = Run(backend, 1, ["END", "STOP", "STOP then"]);
        Assert.AreEqual("answer ", result.RawText);
        Assert.AreEqual(ChatFinishReason.Stop, result.FinishReason);
    }

    [TestMethod]
    public void PartialStopsAndRoleLabels_ArePreserved()
    {
        using ScriptedBackend backend = new() { Tokens = [new ScriptedToken("User: Alice; Assistant: Bob <EN")] };
        LLamaGenerationResult result = Run(backend, 1, ["<END>"]);
        Assert.AreEqual("User: Alice; Assistant: Bob <EN", result.RawText);
        Assert.AreEqual(ChatFinishReason.Length, result.FinishReason);
    }

    [TestMethod]
    public void PrefillAndSamplingCancellation_NeverReturnSuccess()
    {
        using CancellationTokenSource prefillCancellation = new();
        using CancellationTokenSource sampleCancellation = new();
        using ScriptedBackend prefill = new() { OnDecode = prefillCancellation.Cancel };
        using ScriptedBackend sample = new() { OnSample = sampleCancellation.Cancel };
        Assert.ThrowsExactly<OperationCanceledException>(() => Run(prefill, token: prefillCancellation.Token));
        Assert.ThrowsExactly<OperationCanceledException>(() => Run(sample, token: sampleCancellation.Token));
        Assert.AreEqual(0, prefill.Samples);
    }

    [TestMethod]
    public void TimingReadCancellation_NeverReturnsSuccess()
    {
        using CancellationTokenSource cancellation = new();
        using ScriptedBackend backend = new() { OnPerformance = cancellation.Cancel };
        Assert.ThrowsExactly<OperationCanceledException>(() => Run(backend, token: cancellation.Token));
    }

    [TestMethod]
    public void BosNormalization_AddsExactlyOneRequiredToken()
    {
        LLamaToken[] alreadyPresent = [1, 2];
        CollectionAssert.AreEqual(new LLamaToken[] { 1, 2 }, LLamaGeneration.NormalizePromptTokens([2], true, 1));
        Assert.AreSame(alreadyPresent, LLamaGeneration.NormalizePromptTokens(alreadyPresent, true, 1));
        CollectionAssert.AreEqual(new LLamaToken[] { 2 }, LLamaGeneration.NormalizePromptTokens([2], false, 1));
        Assert.ThrowsExactly<InvalidOperationException>(() => LLamaGeneration.NormalizePromptTokens([2], true, null));
    }

    private static LLamaGenerationResult Run(ScriptedBackend backend, int? maximum = null, string[]? stops = null, int contextSize = 4096, CancellationToken token = default)
        => LLamaGeneration.Run(backend, LlamaTestSupport.Request(), contextSize, maximum, stops ?? [], token);
}