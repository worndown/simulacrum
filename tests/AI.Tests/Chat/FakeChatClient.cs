using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Simulacrum.AI;

namespace AI.Tests.Chat
{
    /// <summary>
    /// In-memory <see cref="IChatClient"/> that returns canned responses / streaming updates
    /// in FIFO order. Records the messages it was called with (snapshotted, since the caller
    /// passes a live list). Supports throwing at a chosen call to exercise rollback paths.
    /// </summary>
    internal sealed class FakeChatClient : IChatClient
    {
        private readonly Queue<Func<IReadOnlyList<ChatMessage>, ChatResponse>> responses = new();
        private readonly Queue<Func<IReadOnlyList<ChatMessage>, IAsyncEnumerable<ChatResponseUpdate>>> streams = new();

        /// <summary>Snapshot of the messages passed to each call, in call order.</summary>
        public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

        public int CallCount => this.Calls.Count;

        public string? ProviderName { get; set; } = "TestProvider";

        public string? DefaultModelId { get; set; } = "test-model";

        public IModelInfo? ModelInfo { get; set; }

        public FakeChatClient RespondWith(ChatResponse response)
        {
            this.responses.Enqueue(_ => response);
            return this;
        }

        public FakeChatClient RespondWith(Func<IReadOnlyList<ChatMessage>, ChatResponse> factory)
        {
            this.responses.Enqueue(factory);
            return this;
        }

        public FakeChatClient ThrowOnResponse(Exception exception)
        {
            this.responses.Enqueue(_ => throw exception);
            return this;
        }

        public FakeChatClient StreamWith(params ChatResponseUpdate[] updates)
        {
            this.streams.Enqueue(_ => Stream(updates, throwAfter: null));
            return this;
        }

        public FakeChatClient StreamThenThrow(IEnumerable<ChatResponseUpdate> updates, Exception exception)
        {
            var array = updates.ToArray();
            this.streams.Enqueue(_ => Stream(array, throwAfter: exception));
            return this;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            this.Calls.Add(messages.ToList());
            if (this.responses.Count == 0)
            {
                throw new InvalidOperationException("FakeChatClient: no queued response for this call.");
            }

            return Task.FromResult(this.responses.Dequeue()(this.Calls[^1]));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            this.Calls.Add(messages.ToList());
            if (this.streams.Count == 0)
            {
                throw new InvalidOperationException("FakeChatClient: no queued stream for this call.");
            }

            return this.streams.Dequeue()(this.Calls[^1]);
        }

        private static async IAsyncEnumerable<ChatResponseUpdate> Stream(
            ChatResponseUpdate[] updates,
            Exception? throwAfter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in updates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return update;
            }

            if (throwAfter is not null)
            {
                throw throwAfter;
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
            => serviceType == typeof(ChatClientMetadata)
                ? new ChatClientMetadata(this.ProviderName, providerUri: null, this.DefaultModelId)
                : serviceType == typeof(IModelInfo) ? this.ModelInfo : null;

        public void Dispose()
        {
        }
    }
}