using System.Text;
using LLama.Common;
using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Provides prompt preparation, token evaluation, sampling, and performance measurements for chat generation.
/// </summary>
/// <remarks>
/// Keeps native operations behind a boundary so generation and resource ownership can be tested
/// with scripted tokens without requiring a model or GPU. The caller is responsible for disposing the backend.
/// </remarks>
internal interface ILLamaGenerationBackend : IDisposable
{
    /// <summary>
    /// Gets the actual token capacity of the backend's context.
    /// </summary>
    int ContextSize { get; }

    /// <summary>
    /// Gets the maximum number of tokens accepted in one decode batch.
    /// </summary>
    int BatchSize { get; }

    /// <summary>
    /// Prepares a caller-owned prompt. Preparation must release partial resources if it fails.
    /// </summary>
    ILLamaPreparedPrompt PreparePrompt(LLamaRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Renders chat messages as a model prompt with an assistant generation prefix.
    /// </summary>
    /// <param name="history">The messages to render.</param>
    /// <returns>The rendered prompt and its assistant prefix.</returns>
    LLamaPrompt FormatPrompt(ChatHistory history);

    /// <summary>
    /// Converts a rendered prompt into the tokens required by the model.
    /// </summary>
    /// <param name="prompt">The rendered text to tokenize.</param>
    /// <returns>The prompt tokens, including any required beginning-of-sequence token.</returns>
    LLamaToken[] Tokenize(string prompt);

    /// <summary>
    /// Evaluates tokens at consecutive positions in the backend's context.
    /// </summary>
    /// <param name="tokens">The tokens to evaluate in a single batch.</param>
    /// <param name="position">The context position of the first token.</param>
    /// <param name="logitsLast">Whether to request logits for the final token in the batch.</param>
    void Decode(ReadOnlySpan<LLamaToken> tokens, int position, bool logitsLast);

    /// <summary>
    /// Selects the next token from the last available logits and updates sampler state.
    /// </summary>
    /// <returns>The sampled token.</returns>
    LLamaToken Sample();

    /// <summary>
    /// Determines whether a token marks the end of generation.
    /// </summary>
    /// <param name="token">The token to inspect.</param>
    /// <returns><see langword="true"/> if the token ends generation; otherwise, <see langword="false"/>.</returns>
    bool IsEndOfGeneration(LLamaToken token);

    /// <summary>
    /// Incrementally decodes a generated token into newly available text.
    /// </summary>
    /// <param name="token">The token to decode.</param>
    /// <returns>The decoded text, which may be empty while an incomplete character is buffered.</returns>
    string ReadToken(LLamaToken token);

    /// <summary>
    /// Resets performance timings and evaluation counters before generation begins.
    /// </summary>
    void ResetTimings();

    /// <summary>
    /// Retrieves performance measurements after pending evaluation work has completed.
    /// </summary>
    /// <returns>The backend's loading and evaluation timings and counters.</returns>
    LLamaPerformance GetPerformance();
}

/// <summary>
/// Contains a rendered chat prompt and the assistant prefix needed to interpret generated text.
/// </summary>
/// <param name="Text">The full prompt to tokenize, including the assistant generation prefix.</param>
/// <param name="AssistantPrefix">The assistant prefix appended by the template, or an empty string if it cannot be isolated.</param>
internal sealed record LLamaPrompt(string Text, string AssistantPrefix);

/// <summary>
/// Contains native context timings and evaluation counters for a generation request.
/// </summary>
/// <param name="Loading">The model loading duration reported by the context.</param>
/// <param name="PromptEvaluation">The duration of prompt evaluation in batches containing multiple tokens.</param>
/// <param name="Evaluation">The duration of single-token evaluation.</param>
/// <param name="PromptTokensEvaluated">The number of tokens evaluated in batches containing multiple tokens.</param>
/// <param name="EvaluationCalls">The number of single-token evaluation calls.</param>
/// <remarks>
/// Native counters measure evaluation work and can differ from input and output token usage.
/// </remarks>
internal sealed record LLamaPerformance(
    TimeSpan Loading,
    TimeSpan PromptEvaluation,
    TimeSpan Evaluation,
    long PromptTokensEvaluated,
    long EvaluationCalls);

/// <summary>
/// Contains generated text, token usage, the stopping reason, and backend performance measurements.
/// </summary>
/// <param name="RawText">The decoded output after removing a matched stop sequence and any following text.</param>
/// <param name="AssistantPrefix">The prompt's assistant prefix, stored separately from the generated text.</param>
/// <param name="InputTokens">The number of tokens in the rendered prompt.</param>
/// <param name="OutputTokens">The number of sampled tokens, including end-of-generation tokens and tokens that produce no visible text.</param>
/// <param name="FinishReason">Whether generation stopped on a marker or stop sequence, or exhausted its token budget.</param>
/// <param name="Performance">The backend's performance measurements after generation completes.</param>
internal sealed record LLamaGenerationResult(
    string RawText,
    string AssistantPrefix,
    int InputTokens,
    int OutputTokens,
    ChatFinishReason FinishReason,
    LLamaPerformance Performance)
{
    /// <summary>
    /// Converts generation token counts and native evaluation counters into response usage details.
    /// </summary>
    /// <returns>Input, output, and total token usage, with native evaluation counters in additional counts.</returns>
    /// <remarks>
    /// Cached input usage is zero. Native evaluation counters remain separate from input and output usage.
    /// </remarks>
    public UsageDetails ToUsageDetails() => new()
    {
        InputTokenCount = this.InputTokens,
        OutputTokenCount = this.OutputTokens,
        TotalTokenCount = (long)this.InputTokens + this.OutputTokens,
        CachedInputTokenCount = 0,

        // Native evaluation counters describe decode work, not input/output usage.
        AdditionalCounts = new AdditionalPropertiesDictionary<long>
        {
            ["llama.prompt_eval_tokens"] = this.Performance.PromptTokensEvaluated,
            ["llama.eval_calls"] = this.Performance.EvaluationCalls
        }
    };

    /// <summary>
    /// Converts native loading and evaluation durations into additional response properties.
    /// </summary>
    /// <returns>The durations under the llama.load_duration, llama.prompt_eval_duration, and llama.eval_duration keys.</returns>
    public AdditionalPropertiesDictionary ToAdditionalProperties() => new()
    {
        ["llama.load_duration"] = this.Performance.Loading,
        ["llama.prompt_eval_duration"] = this.Performance.PromptEvaluation,
        ["llama.eval_duration"] = this.Performance.Evaluation
    };
}

/// <summary>
/// Coordinates prompt evaluation and token sampling within context and output limits.
/// </summary>
internal static class LLamaGeneration
{
    /// <summary>
    /// Evaluates a chat prompt in batches and generates text until a stopping condition or token limit is reached.
    /// </summary>
    /// <param name="backend">The caller-owned backend used to prepare the prompt and generate tokens.</param>
    /// <param name="request">The immutable chat request to prepare and evaluate.</param>
    /// <param name="requestedContextSize">The requested total token capacity, capped at the backend's context size.</param>
    /// <param name="maxOutputTokens">The maximum number of sampled tokens, or <see langword="null"/> to use the remaining context capacity.</param>
    /// <param name="stopSequences">The text sequences that stop generation and are removed from the output when matched.</param>
    /// <param name="cancellationToken">The token monitored before and between backend operations.</param>
    /// <param name="onText">An optional callback receiving generated text deltas and the assistant prefix. Matched stop sequences are never emitted.</param>
    /// <returns>The generated text, assistant prefix, token counts, finish reason, and performance measurements.</returns>
    /// <remarks>
    /// The prompt is evaluated even when the output budget is zero. Every sampled token counts toward output usage,
    /// including end-of-generation tokens and tokens that produce no text. Stop sequences can span decoded chunks.
    /// The backend remains owned by the caller and is not disposed by this method.
    /// </remarks>
    public static LLamaGenerationResult Run(
        ILLamaGenerationBackend backend,
        LLamaRequest request,
        int requestedContextSize,
        int? maxOutputTokens,
        IReadOnlyList<string> stopSequences,
        CancellationToken cancellationToken,
        Action<string, string>? onText = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using ILLamaPreparedPrompt prompt = backend.PreparePrompt(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        int capacity = Math.Min(requestedContextSize, backend.ContextSize);
        if (prompt.InputTokenCount == 0)
        {
            throw new ArgumentException("The rendered prompt contains no tokens.", nameof(request));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(prompt.InputTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(prompt.ContextTokenCount);
        if (prompt.ContextTokenCount > capacity)
        {
            throw new ContextOverflowException($"The prompt consumes {prompt.ContextTokenCount} context tokens, exceeding the configured context of {capacity} tokens.");
        }

        int budget = Math.Min(maxOutputTokens ?? int.MaxValue, capacity - prompt.ContextTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegative(budget);

        backend.ResetTimings();
        int position = prompt.Evaluate(cancellationToken);
        ArgumentOutOfRangeException.ThrowIfNegative(position);

        StringBuilder output = new(1024);
        ChatFinishReason finishReason = ChatFinishReason.Length;
        int outputTokens = 0;
        int emittedCharacters = 0;
        int longestStop = stopSequences.Count == 0 ? 0 : stopSequences.Max(s => s.Length);
        while (outputTokens < budget)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LLamaToken token = backend.Sample();
            outputTokens++; // Include EOG and tokens that produce no visible text.
            if (backend.IsEndOfGeneration(token))
            {
                // Native tool protocols need the terminal handoff/EOG piece to validate
                // framing. Count it once, without decoding it into the KV cache.
                if (request.Tools is { Profile.IsNative: true })
                {
                    output.Append(backend.ReadToken(token));
                }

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

            // Retain enough text to recognize a stop that spans future tokens.
            // Emitted text cannot be retracted from a streaming response.
            EmitThrough(Math.Max(0, output.Length - Math.Max(0, longestStop - 1)));

            // The last sample needs no evaluation: there will be no next sample.
            // Accounting therefore cannot be based on the context position.
            if (outputTokens < budget)
            {
                cancellationToken.ThrowIfCancellationRequested();
                backend.Decode([token], position, logitsLast: true);
                position = checked(position + 1);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        LLamaPerformance performance = backend.GetPerformance();
        cancellationToken.ThrowIfCancellationRequested();
        EmitThrough(output.Length);
        return new LLamaGenerationResult(output.ToString(), prompt.AssistantPrefix, prompt.InputTokenCount, outputTokens, finishReason, performance);

        void EmitThrough(int length)
        {
            if (onText is not null && length > emittedCharacters)
            {
                // Stop lookbehind counts UTF-16 code units. Keep surrogate pairs
                // together so each individual delta contains valid text.
                if (length < output.Length && char.IsHighSurrogate(output[length - 1]) && char.IsLowSurrogate(output[length]))
                {
                    length--;
                }

                if (length == emittedCharacters)
                {
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();
                onText(output.ToString(emittedCharacters, length - emittedCharacters), prompt.AssistantPrefix);
                emittedCharacters = length;
            }
        }
    }

    /// <summary>
    /// Prepends a required beginning-of-sequence token when it is absent from the prompt.
    /// </summary>
    /// <param name="tokens">The tokenized prompt.</param>
    /// <param name="shouldAddBos">Whether the model's vocabulary requires a beginning-of-sequence token.</param>
    /// <param name="bos">The vocabulary's beginning-of-sequence token, or <see langword="null"/> if none is defined.</param>
    /// <returns>The original array if no insertion is needed; otherwise, a new array with the required token prepended.</returns>
    internal static LLamaToken[] NormalizePromptTokens(LLamaToken[] tokens, bool shouldAddBos, LLamaToken? bos)
    {
        if (!shouldAddBos)
        {
            return tokens;
        }

        if (bos is null)
        {
            throw new InvalidOperationException("The vocabulary requires BOS but has no BOS token.");
        }

        return tokens.Length > 0 && tokens[0] == bos.Value ? tokens : [bos.Value, .. tokens];
    }

    /// <summary>
    /// Finds the earliest ordinal match for any stop sequence in the specified suffix of the output.
    /// </summary>
    /// <param name="output">The accumulated generated text.</param>
    /// <param name="start">The zero-based character index at which to begin searching.</param>
    /// <param name="stops">The stop sequences to search for.</param>
    /// <returns>The absolute character index of the earliest match, or -1 if no stop sequence matches.</returns>
    private static int FindStop(StringBuilder output, int start, IReadOnlyList<string> stops)
    {
        if (stops.Count == 0)
        {
            return -1;
        }

        string window = output.ToString(start, output.Length - start);
        int earliest = -1;
        foreach (string stop in stops)
        {
            int index = window.IndexOf(stop, StringComparison.Ordinal);
            if (index >= 0 && (earliest < 0 || index < earliest))
            {
                earliest = index;
            }
        }

        return earliest < 0 ? -1 : start + earliest;
    }
}