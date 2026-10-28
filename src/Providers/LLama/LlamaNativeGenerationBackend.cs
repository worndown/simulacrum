using LLama;
using LLama.Common;
using LLama.Extensions;
using LLama.Exceptions;
using LLama.Native;
using LLama.Sampling;
using LLama.Transformers;

namespace Simulacrum.AI.Providers;

internal sealed class LlamaNativeGenerationBackend : ILlamaGenerationBackend
{
    private readonly LLamaWeights weights;
    private readonly ModelParams modelParams;
    private readonly ISamplingPipeline samplingPipeline;
    private readonly StreamingTokenDecoder decoder;
    private readonly LLamaBatch batch = new();
    private SafeLLamaContextHandle? context;

    public LlamaNativeGenerationBackend(LLamaWeights weights, ModelParams modelParams, ISamplingPipeline samplingPipeline, bool decodeSpecialTokens)
    {
        this.weights = weights;
        this.modelParams = modelParams;
        this.samplingPipeline = samplingPipeline;
        this.decoder = new StreamingTokenDecoder(modelParams.Encoding, weights)
        {
            DecodeSpecialTokens = decodeSpecialTokens
        };
    }

    private SafeLLamaContextHandle Context
    {
        get
        {
            if (this.context is null)
            {
                this.modelParams.ToLlamaContextParams(out LLamaContextParams parameters);
                // IContextParams does not expose this setting; using the native
                // parameter conversion avoids depending on the native default.
                parameters.no_perf = false;
                this.context = SafeLLamaContextHandle.Create(this.weights.NativeHandle, parameters);
            }
            return this.context;
        }
    }

    public int ContextSize => checked((int)this.Context.ContextSize);
    public int BatchSize => checked((int)this.Context.BatchSize);

    public LlamaPrompt FormatPrompt(ChatHistory history)
    {
        ChatHistory templateHistory = history;
        List<(string Placeholder, string Response)> framedResponses = [];
        if (this.weights.Metadata.TryGetValue("general.architecture", out string? architecture) && architecture == "gpt-oss")
        {
            templateHistory = new ChatHistory();
            foreach (ChatHistory.Message message in history.Messages)
            {
                string content = message.Content;
                if (message.AuthorRole == AuthorRole.Assistant && content.StartsWith("<|start|>assistant", StringComparison.Ordinal))
                {
                    // Raw Harmony responses already contain assistant/channel
                    // frames. Render a placeholder to discover the template's
                    // outer frame, then replace that frame rather than nesting it.
                    string placeholder = "SIMULACRUM_ASSISTANT_" + Guid.NewGuid().ToString("N");
                    framedResponses.Add((placeholder, content));
                    content = placeholder;
                }
                templateHistory.AddMessage(message.AuthorRole, content);
            }
        }
        string prompt = new PromptTemplateTransformer(this.weights, withAssistant: true).HistoryToText(templateHistory);
        string withoutAssistant = new PromptTemplateTransformer(this.weights, withAssistant: false).HistoryToText(templateHistory);
        prompt = RestoreGptFrames(prompt, framedResponses);
        withoutAssistant = RestoreGptFrames(withoutAssistant, framedResponses);
        string prefix = prompt.StartsWith(withoutAssistant, StringComparison.Ordinal) ? prompt[withoutAssistant.Length..] : string.Empty;
        return new(prompt, prefix);
    }

    internal static string RestoreGptFrames(string prompt, IReadOnlyList<(string Placeholder, string Response)> responses)
    {
        foreach ((string placeholder, string response) in responses)
        {
            int content = prompt.IndexOf(placeholder, StringComparison.Ordinal);
            if (content < 0)
                throw new InvalidOperationException("The GPT-OSS template did not preserve the assistant placeholder.");
            int start = prompt.LastIndexOf("<|start|>assistant", content, StringComparison.Ordinal);
            int end = content + placeholder.Length;
            string closingMarker = prompt.AsSpan(end).StartsWith("<|return|>", StringComparison.Ordinal) ? "<|return|>" : "<|end|>";
            if (start < 0 || !prompt.AsSpan(end).StartsWith(closingMarker, StringComparison.Ordinal))
                throw new InvalidOperationException("The GPT-OSS template did not render the expected assistant frame.");

            string raw = response;
            int lastFrame = raw.LastIndexOf("<|start|>", StringComparison.Ordinal);
            if (lastFrame >= 0 && !raw.AsSpan(lastFrame).Contains("<|message|>", StringComparison.Ordinal))
                raw = lastFrame == 0 ? "<|start|>assistant<|message|>" : raw[..lastFrame];
            // A truncated response may end between Harmony messages. Close its
            // final message once, using the marker supplied by the template.
            if (raw.EndsWith("<|end|>", StringComparison.Ordinal)) raw = raw[..^7];
            else if (raw.EndsWith("<|return|>", StringComparison.Ordinal)) raw = raw[..^10];
            prompt = prompt[..start] + raw + closingMarker + prompt[(end + closingMarker.Length)..];
        }
        return prompt;
    }

    public LLamaToken[] Tokenize(string prompt)
    {
        // The native add_special flag (called addBos by LLamaSharp) can insert
        // both BOS and EOS. The chat template owns its end-of-message markers.
        LLamaToken[] tokens = this.weights.NativeHandle.Tokenize(prompt, addBos: false, special: true, this.modelParams.Encoding);
        return LlamaGeneration.NormalizePromptTokens(tokens, this.weights.Vocab.ShouldAddBOS, this.weights.Vocab.BOS);
    }

    public void Decode(ReadOnlySpan<LLamaToken> tokens, int position, bool logitsLast)
    {
        this.batch.Clear();
        this.batch.AddRange(tokens, position, LLamaSeqId.Zero, logitsLast);
        DecodeResult result = this.Context.Decode(this.batch);
        if (result != DecodeResult.Ok)
            throw new LLamaDecodeError(result);
    }

    // -1 selects the last available logits, independently of batch size.
    // Sample already accepts the token into the sampler; do not accept it twice.
    public LLamaToken Sample() => this.samplingPipeline.Sample(this.Context, -1);
    public bool IsEndOfGeneration(LLamaToken token) => token.IsEndOfGeneration(this.weights.Vocab);

    public string ReadToken(LLamaToken token)
    {
        this.decoder.Add(token);
        return this.decoder.Read();
    }

    public void ResetTimings() => this.Context.ResetTimings();

    public LlamaPerformance GetPerformance()
    {
        this.Context.Synchronize();
        LLamaPerfContextTimings timings = this.Context.GetTimings();
        return new(timings.Loading, timings.PromptEval, timings.Eval, timings.PrompTokensEvaluated, timings.TokensEvaluated);
    }

    public void Dispose()
    {
        try
        {
            this.samplingPipeline.Dispose();
        }
        finally
        {
            this.context?.Dispose();
        }
    }
}
