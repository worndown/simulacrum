using LLama;
using LLama.Common;
using LLama.Exceptions;
using LLama.Extensions;
using LLama.Native;
using LLama.Sampling;
using LLama.Transformers;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Implements chat prompt preparation, token evaluation, and sampling using LLamaSharp's native API.
/// </summary>
/// <remarks>
/// Owns the sampling pipeline and lazily created native context. The caller retains ownership of the model weights.
/// </remarks>
internal sealed class LLamaNativeGenerationBackend : ILLamaGenerationBackend, ILLamaMediaBackend
{
    /// <summary>
    /// The reusable batch populated for each native decode call.
    /// </summary>
    private readonly LLamaBatch batch = new();

    /// <summary>
    /// The incremental decoder that buffers incomplete characters across generated tokens.
    /// </summary>
    private readonly StreamingTokenDecoder decoder;

    /// <summary>
    /// The context settings and text encoding used by the backend.
    /// </summary>
    private readonly ModelParams modelParams;

    /// <summary>
    /// The multimodal projector.
    /// </summary>
    private readonly MtmdWeights? projector;

    /// <summary>
    /// The owned pipeline that selects tokens and maintains sampler state.
    /// </summary>
    private readonly ISamplingPipeline samplingPipeline;

    /// <summary>
    /// The caller-owned model weights used for templates, tokenization, and context creation.
    /// </summary>
    private readonly LLamaWeights weights;

    /// <summary>
    /// The owned native context, or <see langword="null"/> before its first use.
    /// </summary>
    private SafeLLamaContextHandle? context;

    /// <summary>
    /// Initializes a backend with model weights, context settings, and a sampling pipeline.
    /// </summary>
    /// <param name="weights">The model weights, whose lifetime must cover use of the backend.</param>
    /// <param name="modelParams">The settings used to create the native context and encode or decode text.</param>
    /// <param name="samplingPipeline">The sampling pipeline whose ownership is transferred to the backend.</param>
    /// <param name="decodeSpecialTokens">Whether generated special tokens are included in decoded text.</param>
    /// <param name="projector">The optional caller-owned vision projector used for media tokenization and evaluation.</param>
    public LLamaNativeGenerationBackend(LLamaWeights weights, ModelParams modelParams, ISamplingPipeline samplingPipeline, bool decodeSpecialTokens, MtmdWeights? projector = null)
    {
        this.weights = weights;
        this.modelParams = modelParams;
        this.samplingPipeline = samplingPipeline;
        this.projector = projector;
        this.decoder = new StreamingTokenDecoder(modelParams.Encoding, weights)
        {
            DecodeSpecialTokens = decodeSpecialTokens
        };
    }

    /// <summary>
    /// Gets the native context, creating it on first access with performance collection enabled.
    /// </summary>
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

    /// <summary>
    /// Gets the actual token capacity of the native context.
    /// </summary>
    public int ContextSize => checked((int)this.Context.ContextSize);

    /// <summary>
    /// Gets the maximum number of tokens accepted in a native decode batch.
    /// </summary>
    public int BatchSize => checked((int)this.Context.BatchSize);

    /// <summary>
    /// Prepares text, image, or PDF input as a caller-owned prompt for native evaluation.
    /// </summary>
    public ILLamaPreparedPrompt PreparePrompt(LLamaRequest request, CancellationToken cancellationToken)
        => request.HasPdfs
            ? LLamaPdfPreparedPrompt.Create(request, new LLamaPdfProcessor(request.InputOptions.MaxImagePixels), this.PrepareExpandedPrompt, cancellationToken)
            : this.PrepareExpandedPrompt(request, cancellationToken);

    /// <summary>
    /// Renders the chat history using the model's template and appends an assistant generation prefix.
    /// </summary>
    /// <param name="history">The messages to render.</param>
    /// <returns>
    /// The rendered prompt and the assistant prefix, or an empty prefix when it cannot be isolated.
    /// </returns>
    /// <remarks>
    /// For GPT-OSS, existing Harmony assistant frames replace template-generated frames to avoid nesting them.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The GPT-OSS template does not preserve a placeholder or render the expected assistant frame.
    /// </exception>
    public LLamaPrompt FormatPrompt(ChatHistory history)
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
        return new LLamaPrompt(prompt, prefix);
    }

    /// <summary>
    /// Tokenizes a rendered prompt, recognizing special tokens and adding a required beginning-of-sequence token if absent.
    /// </summary>
    /// <param name="prompt">The template-rendered text to tokenize.</param>
    /// <returns>The prompt tokens with the vocabulary's beginning-of-sequence requirement satisfied.</returns>
    /// <remarks>
    /// Automatic special-token insertion is disabled so the chat template controls end-of-message markers.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The vocabulary requires a beginning-of-sequence token but does not define one.
    /// </exception>
    public LLamaToken[] Tokenize(string prompt)
    {
        // The native add_special flag (called addBos by LLamaSharp) can insert
        // both BOS and EOS. The chat template owns its end-of-message markers.
        LLamaToken[] tokens = this.weights.NativeHandle.Tokenize(prompt, addBos: false, special: true, this.modelParams.Encoding);
        return LLamaGeneration.NormalizePromptTokens(tokens, this.weights.Vocab.ShouldAddBOS, this.weights.Vocab.BOS);
    }

    /// <summary>
    /// Evaluates a batch of tokens in sequence zero of the native context.
    /// </summary>
    /// <param name="tokens">The tokens to evaluate in a single batch.</param>
    /// <param name="position">The context position of the first token.</param>
    /// <param name="logitsLast">Whether to request logits for the final token in the batch.</param>
    /// <exception cref="LLamaDecodeError">Native evaluation returns a result other than success.</exception>
    public void Decode(ReadOnlySpan<LLamaToken> tokens, int position, bool logitsLast)
    {
        this.batch.Clear();
        this.batch.AddRange(tokens, position, LLamaSeqId.Zero, logitsLast);
        DecodeResult result = this.Context.Decode(this.batch);
        if (result != DecodeResult.Ok)
        {
            throw new LLamaDecodeError(result);
        }
    }

    /// <summary>
    /// Samples the next token from the last available logits and accepts it into the sampling pipeline.
    /// </summary>
    /// <returns>The selected token.</returns>
    /// <remarks>
    /// Uses logits index -1 independently of batch size. The caller must not accept the token into the sampler again.
    /// </remarks>
    public LLamaToken Sample() => this.samplingPipeline.Sample(this.Context, -1);

    /// <summary>
    /// Determines whether a token marks the end of generation in the model's vocabulary.
    /// </summary>
    /// <param name="token">The token to inspect.</param>
    /// <returns><see langword="true"/> if the token ends generation; otherwise, <see langword="false"/>.</returns>
    public bool IsEndOfGeneration(LLamaToken token) => token.IsEndOfGeneration(this.weights.Vocab);

    /// <summary>
    /// Adds a generated token to the incremental decoder and reads newly available text.
    /// </summary>
    /// <param name="token">The token to decode.</param>
    /// <returns>The decoded text, which may be empty while an incomplete character is buffered.</returns>
    public string ReadToken(LLamaToken token)
    {
        this.decoder.Add(token);
        return this.decoder.Read();
    }

    /// <summary>
    /// Resets the native context's performance timings and evaluation counters.
    /// </summary>
    public void ResetTimings() => this.Context.ResetTimings();

    /// <summary>
    /// Waits for pending native work to complete and retrieves the context's performance measurements.
    /// </summary>
    /// <returns>Loading and evaluation durations, the prompt token count, and the generation evaluation count.</returns>
    public LLamaPerformance GetPerformance()
    {
        this.Context.Synchronize();
        LLamaPerfContextTimings timings = this.Context.GetTimings();
        return new LLamaPerformance(timings.Loading, timings.PromptEval, timings.Eval, timings.PrompTokensEvaluated, timings.TokensEvaluated);
    }

    /// <summary>
    /// Disposes the sampling pipeline and releases the native context if it has been created.
    /// </summary>
    /// <remarks>
    /// Releases the context even if pipeline disposal throws. The caller-owned model weights remain available.
    /// </remarks>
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

    /// <summary>
    /// Gets the native MTMD marker used to represent media in prompt text.
    /// </summary>
    public string Marker => NativeApi.MtmdDefaultMarker() ?? throw new InvalidOperationException("MTMD media marker is unavailable.");

    /// <summary>
    /// Gets whether the loaded vocabulary requires a beginning-of-sequence token.
    /// </summary>
    public bool ShouldAddBos => this.weights.Vocab.ShouldAddBOS;

    /// <summary>
    /// Gets the loaded vocabulary's beginning-of-sequence token, if defined.
    /// </summary>
    public LLamaToken? Bos => this.weights.Vocab.BOS;

    /// <summary>
    /// Creates a caller-owned native media embedding from decoded RGB image pixels.
    /// </summary>
    public ILLamaMediaEmbedding CreateEmbedding(ILLamaImage image)
        => new NativeEmbedding(SafeMtmdEmbed.FromRgbBytes(checked((uint)image.Width), checked((uint)image.Height), image.RgbPixels.Span)
                               ?? throw new InvalidOperationException("MTMD failed to allocate an RGB embedding."));

    /// <summary>
    /// Tokenizes prompt text and native embeddings with the loaded projector into caller-owned chunks.
    /// </summary>
    public ILLamaMediaChunks Tokenize(string prompt, IReadOnlyList<ILLamaMediaEmbedding> embeddings)
    {
        MtmdWeights media = this.projector ?? throw new NotSupportedException("No vision projector is loaded.");
        SafeMtmdEmbed[] embeds = embeddings.Select(e => ((NativeEmbedding)e).Handle).ToArray();
        SafeMtmdInputChunks chunks = LLamaMtmdTokenizer.Tokenize(media, prompt, embeds);
        try
        {
            return new NativeChunks(this, chunks);
        }
        catch
        {
            chunks.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Replaces template-generated assistant frames containing placeholders with raw GPT-OSS Harmony responses.
    /// </summary>
    /// <param name="prompt">The rendered template text containing the placeholder frames.</param>
    /// <param name="responses">The placeholders and corresponding raw assistant responses to restore.</param>
    /// <returns>The prompt with each placeholder frame replaced by its response.</returns>
    /// <remarks>
    /// Removes an incomplete trailing frame header and closes the final message with the template's closing marker.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A placeholder is missing or is not enclosed by the expected assistant frame and closing marker.
    /// </exception>
    internal static string RestoreGptFrames(string prompt, IReadOnlyList<(string Placeholder, string Response)> responses)
    {
        foreach ((string placeholder, string response) in responses)
        {
            int content = prompt.IndexOf(placeholder, StringComparison.Ordinal);
            if (content < 0)
            {
                throw new InvalidOperationException("The GPT-OSS template did not preserve the assistant placeholder.");
            }

            int start = prompt.LastIndexOf("<|start|>assistant", content, StringComparison.Ordinal);
            int end = content + placeholder.Length;
            string closingMarker = prompt.AsSpan(end).StartsWith("<|return|>", StringComparison.Ordinal) ? "<|return|>" : "<|end|>";
            if (start < 0 || !prompt.AsSpan(end).StartsWith(closingMarker, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The GPT-OSS template did not render the expected assistant frame.");
            }

            string raw = response;
            int lastFrame = raw.LastIndexOf("<|start|>", StringComparison.Ordinal);
            if (lastFrame >= 0 && !raw.AsSpan(lastFrame).Contains("<|message|>", StringComparison.Ordinal))
            {
                raw = lastFrame == 0 ? "<|start|>assistant<|message|>" : raw[..lastFrame];
            }

            // A truncated response may end between Harmony messages. Close its
            // final message once, using the marker supplied by the template.
            if (raw.EndsWith("<|end|>", StringComparison.Ordinal))
            {
                raw = raw[..^7];
            }
            else if (raw.EndsWith("<|return|>", StringComparison.Ordinal))
            {
                raw = raw[..^10];
            }

            prompt = prompt[..start] + raw + closingMarker + prompt[(end + closingMarker.Length)..];
        }

        return prompt;
    }

    /// <summary>
    /// Prepares a request whose PDFs have been expanded, choosing text or image prompt processing.
    /// </summary>
    private ILLamaPreparedPrompt PrepareExpandedPrompt(LLamaRequest request, CancellationToken cancellationToken)
        => request.HasImages
            ? LLamaImagePreparedPrompt.Create(this, this, new LLamaImageProcessor(request.InputOptions.MaxImagePixels), request, cancellationToken)
            : LLamaTextPreparedPrompt.Create(this, request, cancellationToken);

    /// <summary>
    /// Owns the native handle for a media embedding.
    /// </summary>
    private sealed class NativeEmbedding(SafeMtmdEmbed handle) : ILLamaMediaEmbedding
    {
        /// <summary>
        /// Gets the native media embedding handle.
        /// </summary>
        public SafeMtmdEmbed Handle => handle;

        /// <summary>
        /// Releases the native media embedding.
        /// </summary>
        public void Dispose() => handle.Dispose();
    }

    /// <summary>
    /// Owns native text and media chunks and evaluates them with the generation backend.
    /// </summary>
    private sealed class NativeChunks : ILLamaMediaChunks
    {
        private readonly LLamaNativeGenerationBackend backend;
        private readonly SafeMtmdInputChunks chunks;

        /// <summary>
        /// Takes ownership of tokenized chunks and records their token count and initial text token.
        /// </summary>
        public NativeChunks(LLamaNativeGenerationBackend backend, SafeMtmdInputChunks chunks)
        {
            this.backend = backend;
            this.chunks = chunks;
            this.TokenCount = checked((int)chunks.CountTokens());
            this.Count = checked((int)chunks.Size);
            if (this.Count > 0)
            {
                using SafeMtmdInputChunk first = SafeMtmdInputChunk.Wrap(chunks.GetChunkPtr(0))!;
                if (first.Type == SafeMtmdInputChunk.SafeMtmdInputChunkType.Text && first.GetTextTokensSpan().Length > 0)
                {
                    this.FirstToken = (LLamaToken)first.GetTextTokensSpan()[0];
                }
            }
        }

        /// <summary>
        /// Gets the total token usage reported by the native chunks.
        /// </summary>
        public int TokenCount { get; }

        /// <summary>
        /// Gets the number of native chunks.
        /// </summary>
        public int Count { get; }

        /// <summary>
        /// Gets the first text token, or null when the initial chunk has no text tokens.
        /// </summary>
        public LLamaToken? FirstToken { get; }

        /// <summary>
        /// Evaluates a native chunk at the supplied decoder position and returns the updated position.
        /// </summary>
        public int EvaluateChunk(int index, int position, bool logitsLast)
        {
            int result = this.backend.projector!.NativeHandle.EvaluateChunk(this.chunks.GetChunkPtr((ulong)index),
                this.backend.Context, ref position, seqId: 0, this.backend.BatchSize, logitsLast);
            if (result != 0)
            {
                throw new InvalidOperationException($"MTMD chunk {index} evaluation failed (error {result}).");
            }

            return position;
        }

        /// <summary>
        /// Waits for pending context work and releases the native chunks.
        /// </summary>
        public void Dispose()
        {
            try
            {
                this.backend.context?.Synchronize();
            }
            finally
            {
                this.chunks.Dispose();
            }
        }
    }
}