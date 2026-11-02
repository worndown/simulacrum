using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.LLama
{
    public sealed class LLamaChatClient : ChatClientBase, IChatClient
    {
        private readonly Func<ChatOptions?, ILlamaGenerationBackend> createBackend;
        private readonly IDisposable? modelResource;
        private readonly int contextSize;
        private readonly SemaphoreSlim generationGate = new(1, 1);
        private readonly CancellationTokenSource streamingDisposal = new();
        private int disposed;

        public LLamaChatClient(IModelInfo modelInfo, int contextSize, int gpuLayerCount = -1)
            : this(LoadModel(modelInfo, contextSize, gpuLayerCount), contextSize)
        {
        }

        private LLamaChatClient(LoadedModel loaded, int contextSize) : base(loaded.ModelInfo)
        {
            this.contextSize = contextSize;
            this.modelResource = new LlamaModelResources(loaded.Weights, loaded.Projector);
            this.createBackend = options => new LlamaNativeGenerationBackend(
                loaded.Weights, loaded.Parameters, LlamaConverter.CreateSamplingPipeline(loaded.Weights.Metadata, options),
                LlamaConverter.GetArchitecture(this.ModelInfo).Equals("gpt-oss", StringComparison.OrdinalIgnoreCase) ||
                    LlamaToolProfile.Get(this.ModelInfo) is { IsNative: true }, loaded.Projector?.Weights);
        }

        private static LoadedModel LoadModel(IModelInfo modelInfo, int contextSize, int gpuLayerCount)
        {
            ArgumentNullException.ThrowIfNull(modelInfo);
            if (modelInfo.Provider != Provider.LLama)
                throw new ArgumentException("The model must belong to the LLaMA provider.", nameof(modelInfo));
            ValidateContextSize(modelInfo, contextSize);
            ArgumentOutOfRangeException.ThrowIfLessThan(gpuLayerCount, -1);
            if (modelInfo.Properties is null || !modelInfo.Properties.TryGetValue("path", out object? path) || path is not string modelPath || string.IsNullOrWhiteSpace(modelPath))
                throw new InvalidOperationException("Model path metadata is missing or blank.");

            ModelParams modelParams = new(modelPath)
            {
                GpuLayerCount = gpuLayerCount,
                LoadMTP = false,
                ContextSize = (uint)contextSize,
                SeqMax = 1,
                SwaFull = false
            };
            LLamaWeights weights = LLamaWeights.LoadFromFile(modelParams);
            ILlamaProjector? projector = null;
            try
            {
                if (weights.NativeHandle.HasEncoder || !weights.NativeHandle.HasDecoder || weights.NativeHandle.IsDiffusion)
                    throw new NotSupportedException("LLaMA chat requires an autoregressive decoder model without an encoder.");
                LLamaTemplate template = new(weights) { AddAssistant = true };
                template.Add("user", "Hello");
                _ = template.Apply();
                IModelInfo effective = LlamaModelCapabilities.VerifyText(modelInfo, new(
                    weights.Metadata, weights.NativeHandle.ContextSize, weights.NativeHandle.HasEncoder,
                    weights.NativeHandle.HasDecoder, weights.NativeHandle.IsDiffusion, TemplateVerified: true));
                projector = LlamaProjector.Load(modelInfo, path =>
                {
                    MtmdContextParams parameters = MtmdContextParams.Default();
                    parameters.UseGpu = gpuLayerCount != 0;
                    parameters.Warmup = false;
                    return new LlamaProjector(MtmdWeights.LoadFromFile(path, weights, parameters));
                });
                effective = LlamaModelCapabilities.VerifyImages(effective, projector);
                ValidateContextSize(effective, contextSize);
                return new(effective, weights, modelParams, (LlamaProjector?)projector);
            }
            catch
            {
                new LlamaModelResources(weights, projector).Dispose();
                throw;
            }
        }

        private sealed record LoadedModel(IModelInfo ModelInfo, LLamaWeights Weights, ModelParams Parameters, LlamaProjector? Projector);

        internal LLamaChatClient(IModelInfo modelInfo, int contextSize, Func<ChatOptions?, ILlamaGenerationBackend> createBackend, IDisposable? modelResource = null)
            : base(modelInfo ?? throw new ArgumentNullException(nameof(modelInfo)))
        {
            ValidateContextSize(modelInfo, contextSize);
            this.contextSize = contextSize;
            this.createBackend = createBackend ?? throw new ArgumentNullException(nameof(createBackend));
            this.modelResource = modelResource;
        }

        private static void ValidateContextSize(IModelInfo modelInfo, int contextSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contextSize);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(contextSize, modelInfo.ContextLength);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref this.disposed, 1) != 0)
                return;
            // A suspended stream may be waiting for its consumer. Stop its worker
            // before waiting for native resources so disposal cannot deadlock.
            this.streamingDisposal.Cancel();
            // Generation resumes without a caller synchronization context, so
            // disposal can safely wait for its worker to release native resources.
            this.generationGate.Wait();
            try
            {
                this.modelResource?.Dispose();
                this.streamingDisposal.Dispose();
            }
            finally
            {
                // Keep the semaphore usable by queued calls: they must acquire
                // it, observe disposal, and fail without touching model weights.
                this.generationGate.Release();
            }
        }

        /// <summary>
        /// Sends chat messages and returns the response.
        /// </summary>
        /// <param name="messages">The sequence of chat messages to send.</param>
        /// <param name="options">The chat options with which to configure the request.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
        /// <returns>The response messages generated by the client.</returns>
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            this.ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            LlamaRequest request = LlamaRequest.Create(this.ModelInfo, messages, options, cancellationToken);

            await this.generationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                this.ThrowIfDisposed();
                LlamaGenerationResult result = await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using ILlamaGenerationBackend backend = this.createBackend(request.CreateBackendOptions());
                    return LlamaGeneration.Run(backend, request, this.contextSize, request.MaxOutputTokens, request.StopSequences, cancellationToken);
                }, cancellationToken).ConfigureAwait(false);

                string responseId = Guid.NewGuid().ToString("D");
                ChatMessage message = request.Tools is { } tools
                    ? tools.Parse(result.RawText, this.ModelInfo, responseId, result.AssistantPrefix)
                    : LlamaConverter.ResponseToChatMessage(result.RawText, this.ModelInfo, result.AssistantPrefix);
                ChatResponse response = new(message)
                {
                    ResponseId = responseId,
                    ModelId = this.ModelInfo.Id,
                    CreatedAt = DateTimeOffset.UtcNow,
                    Usage = result.ToUsageDetails(),
                    AdditionalProperties = result.ToAdditionalProperties(),
                    FinishReason = message.Contents.Any(c => c is FunctionCallContent) ? ChatFinishReason.ToolCalls : result.FinishReason
                };
                if (request.Tools is { } protocol)
                    response.AdditionalProperties["llama.tool_validation_only_constraints"] = protocol.ValidationOnlyConstraints;
                cancellationToken.ThrowIfCancellationRequested();
                return response;
            }
            finally
            {
                this.generationGate.Release();
            }
        }

        /// <summary>
        /// Sends chat messages and streams the response.
        /// </summary>
        /// <param name="messages">The sequence of chat messages to send.</param>
        /// <param name="options">The chat options with which to configure the request.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
        /// <returns>The response messages generated by the client.</returns>
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            this.ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            LlamaRequest request = LlamaRequest.Create(this.ModelInfo, messages, options, cancellationToken);
            return this.StreamResponseAsync(request, cancellationToken);
        }

        private async IAsyncEnumerable<ChatResponseUpdate> StreamResponseAsync(
            LlamaRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            this.ThrowIfDisposed();
            using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, this.streamingDisposal.Token);
            CancellationToken token = cancellation.Token;
            await this.generationGate.WaitAsync(token).ConfigureAwait(false);
            Task? worker = null;
            try
            {
                this.ThrowIfDisposed();
                Channel<ChatResponseUpdate> updates = Channel.CreateBounded<ChatResponseUpdate>(new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    SingleWriter = true
                });
                string responseId = Guid.NewGuid().ToString("D");
                DateTimeOffset createdAt = DateTimeOffset.UtcNow;
                worker = Task.Run(() =>
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        LlamaResponseParser? parser = null;
                        LlamaToolResponseParser? toolParser = null;
                        LlamaGenerationResult result;
                        using (ILlamaGenerationBackend backend = this.createBackend(request.CreateBackendOptions()))
                        {
                            result = LlamaGeneration.Run(backend, request, this.contextSize, request.MaxOutputTokens, request.StopSequences, token,
                                (text, prefix) =>
                                {
                                    if (request.Tools is { } tools)
                                    {
                                        toolParser ??= new(tools, this.ModelInfo, responseId, prefix, content => Write(CreateUpdate([content])));
                                        toolParser.Append(text);
                                    }
                                    else
                                    {
                                        parser ??= new(this.ModelInfo, prefix, content => Write(CreateUpdate([content])));
                                        parser.Append(text);
                                    }
                                });
                        }
                        ChatFinishReason finishReason = result.FinishReason;
                        string? toolRawResponse = null;
                        if (request.Tools is { } protocol)
                        {
                            toolParser ??= new(protocol, this.ModelInfo, responseId, result.AssistantPrefix, content => Write(CreateUpdate([content])));
                            ChatMessage message = toolParser.Complete(result.RawText);
                            toolRawResponse = message.RawRepresentation as string;
                            if (message.Contents.Any(c => c is FunctionCallContent)) finishReason = ChatFinishReason.ToolCalls;
                        }
                        else
                        {
                            parser ??= new(this.ModelInfo, result.AssistantPrefix, content => Write(CreateUpdate([content])));
                            parser.Complete();
                        }
                        string rawResponse = request.Tools is not null ? toolRawResponse! :
                            LlamaConverter.NormalizeRawResponse(result.RawText, this.ModelInfo, result.AssistantPrefix);
                        ChatResponseUpdate terminal = CreateUpdate([new UsageContent(result.ToUsageDetails())]);
                        // Response properties are scoped by the absence of MessageId.
                        terminal.MessageId = null;
                        terminal.FinishReason = finishReason;
                        terminal.RawRepresentation = rawResponse;
                        terminal.AdditionalProperties = result.ToAdditionalProperties();
                        terminal.AdditionalProperties[LlamaConverter.RawResponseProperty] = rawResponse;
                        if (request.Tools is { } toolProtocol)
                            terminal.AdditionalProperties["llama.tool_validation_only_constraints"] = toolProtocol.ValidationOnlyConstraints;
                        Write(terminal);
                        updates.Writer.TryComplete();
                    }
                    catch (Exception exception)
                    {
                        updates.Writer.TryComplete(exception);
                    }
                    finally
                    {
                        // The worker owns the gate once started. A consumer can
                        // remain suspended after cancellation or client disposal.
                        this.generationGate.Release();
                    }
                });

                await foreach (ChatResponseUpdate update in updates.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    yield return update;
                }

                ChatResponseUpdate CreateUpdate(List<AIContent> contents) => new(ChatRole.Assistant, contents)
                {
                    ResponseId = responseId,
                    MessageId = responseId,
                    CreatedAt = createdAt,
                    ModelId = this.ModelInfo.Id
                };

                void Write(ChatResponseUpdate update) => updates.Writer.WriteAsync(update, token).AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                cancellation.Cancel();
                if (worker is not null) await worker.ConfigureAwait(false);
                else this.generationGate.Release();
            }
        }

        /// <summary>
        /// Asks the chat client for an object of the specified type.</summary>
        /// <param name="serviceType">The type of object being requested.</param>
        /// <param name="serviceKey">An optional key that can be used to help identify the target service.</param>
        /// <returns>The found object, otherwise null.</returns>
        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            ArgumentNullException.ThrowIfNull(serviceType);
            if (serviceKey is not null) return null;
            if (serviceType == typeof(IModelInfo)) return this.ModelInfo;
            if (serviceType == typeof(LLamaCapabilityReport)) return LlamaModelCapabilities.GetReport(this.ModelInfo);
            return serviceType.IsInstanceOfType(this) ? this : null;
        }

        private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref this.disposed) != 0, this);
    }
}
