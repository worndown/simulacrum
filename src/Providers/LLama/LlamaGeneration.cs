using System.Text;
using LLama.Common;
using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Providers;

// Keep native calls at this boundary so generation and resource ownership can be
// exercised with scripted tokens, without requiring a model or GPU.
internal interface ILlamaGenerationBackend : IDisposable
{
    int ContextSize { get; }
    int BatchSize { get; }
    LlamaPrompt FormatPrompt(ChatHistory history);
    LLamaToken[] Tokenize(string prompt);
    void Decode(ReadOnlySpan<LLamaToken> tokens, int position, bool logitsLast);
    LLamaToken Sample();
    bool IsEndOfGeneration(LLamaToken token);
    string ReadToken(LLamaToken token);
    void ResetTimings();
    LlamaPerformance GetPerformance();
}

internal sealed record LlamaPrompt(string Text, string AssistantPrefix);

internal sealed record LlamaPerformance(
    TimeSpan Loading,
    TimeSpan PromptEvaluation,
    TimeSpan Evaluation,
    long PromptTokensEvaluated,
    long EvaluationCalls);

internal sealed record LlamaGenerationResult(
    string RawText,
    string AssistantPrefix,
    int InputTokens,
    int OutputTokens,
    ChatFinishReason FinishReason,
    LlamaPerformance Performance)
{
    public UsageDetails ToUsageDetails() => new()
    {
        InputTokenCount = this.InputTokens,
        OutputTokenCount = this.OutputTokens,
        TotalTokenCount = (long)this.InputTokens + this.OutputTokens,
        CachedInputTokenCount = 0,
        // Native evaluation counters describe decode work, not input/output usage.
        AdditionalCounts = new()
        {
            ["llama.prompt_eval_tokens"] = this.Performance.PromptTokensEvaluated,
            ["llama.eval_calls"] = this.Performance.EvaluationCalls
        }
    };

    public AdditionalPropertiesDictionary ToAdditionalProperties() => new()
    {
        ["llama.load_duration"] = this.Performance.Loading,
        ["llama.prompt_eval_duration"] = this.Performance.PromptEvaluation,
        ["llama.eval_duration"] = this.Performance.Evaluation
    };
}

internal static class LlamaGeneration
{
    public static LlamaGenerationResult Run(
        ILlamaGenerationBackend backend,
        ChatHistory history,
        int requestedContextSize,
        int? maxOutputTokens,
        IReadOnlyList<string> stopSequences,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LlamaPrompt prompt = backend.FormatPrompt(history);
        LLamaToken[] tokens = backend.Tokenize(prompt.Text);
        int capacity = Math.Min(requestedContextSize, backend.ContextSize);
        if (tokens.Length == 0)
            throw new ArgumentException("The rendered prompt contains no tokens.", nameof(history));
        if (tokens.Length > capacity)
            throw new ContextOverflowException($"The prompt contains {tokens.Length} tokens, exceeding the configured context of {capacity} tokens.");

        int batchSize = backend.BatchSize;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        int budget = Math.Min(maxOutputTokens ?? int.MaxValue, capacity - tokens.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(budget);

        backend.ResetTimings();
        for (int offset = 0; offset < tokens.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(batchSize, tokens.Length - offset);
            backend.Decode(tokens.AsSpan(offset, count), offset, logitsLast: offset + count == tokens.Length);
            offset += count;
        }

        StringBuilder output = new(1024);
        ChatFinishReason finishReason = ChatFinishReason.Length;
        int outputTokens = 0;
        int longestStop = stopSequences.Count == 0 ? 0 : stopSequences.Max(s => s.Length);
        while (outputTokens < budget)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LLamaToken token = backend.Sample();
            outputTokens++; // Include EOG and tokens that produce no visible text.
            if (backend.IsEndOfGeneration(token))
            {
                finishReason = ChatFinishReason.Stop;
                break;
            }

            int searchStart = Math.Max(0, output.Length - longestStop + 1);
            output.Append(backend.ReadToken(token));
            int stopIndex = FindStop(output, searchStart, stopSequences);
            if (stopIndex >= 0)
            {
                output.Length = stopIndex;
                finishReason = ChatFinishReason.Stop;
                break;
            }

            // The last sample needs no evaluation: there will be no next sample.
            // Accounting therefore cannot be based on the context position.
            if (outputTokens < budget)
            {
                cancellationToken.ThrowIfCancellationRequested();
                backend.Decode([token], tokens.Length + outputTokens - 1, logitsLast: true);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        LlamaPerformance performance = backend.GetPerformance();
        cancellationToken.ThrowIfCancellationRequested();
        return new(output.ToString(), prompt.AssistantPrefix, tokens.Length, outputTokens, finishReason, performance);
    }

    internal static LLamaToken[] NormalizePromptTokens(LLamaToken[] tokens, bool shouldAddBos, LLamaToken? bos)
    {
        if (!shouldAddBos)
            return tokens;
        if (bos is null)
            throw new InvalidOperationException("The vocabulary requires BOS but has no BOS token.");
        return tokens.Length > 0 && tokens[0] == bos.Value ? tokens : [bos.Value, .. tokens];
    }

    private static int FindStop(StringBuilder output, int start, IReadOnlyList<string> stops)
    {
        if (stops.Count == 0)
            return -1;
        string window = output.ToString(start, output.Length - start);
        int earliest = -1;
        foreach (string stop in stops)
        {
            int index = window.IndexOf(stop, StringComparison.Ordinal);
            if (index >= 0 && (earliest < 0 || index < earliest))
                earliest = index;
        }
        return earliest < 0 ? -1 : start + earliest;
    }
}
