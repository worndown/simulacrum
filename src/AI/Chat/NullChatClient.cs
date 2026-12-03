using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Placeholder client used only to satisfy <see cref="Conversation"/>'s required-client contract
    /// when creating an <b>empty</b> conversation (no initial turn). It is never used for completion.
    /// </summary>
    internal sealed class NullChatClient : IChatClient
    {
        public static readonly NullChatClient Instance = new();

        /// <summary>Prevents external instantiation; use <see cref="Instance"/>.</summary>
        private NullChatClient()
        {
        }

        /// <summary>
        /// Rejects response generation because the conversation has no chat client.
        /// </summary>
        /// <inheritdoc />
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This conversation was created without a chat client.");

        /// <summary>
        /// Rejects streaming response generation because the conversation has no chat client.
        /// </summary>
        /// <inheritdoc />
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This conversation was created without a chat client.");

        /// <summary>
        /// Returns <c>null</c> because the placeholder client provides no services.
        /// </summary>
        /// <inheritdoc />
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <summary>
        /// Completes disposal; the placeholder client owns no resources.
        /// </summary>
        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}