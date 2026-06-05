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

        /// <inheritdoc />
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This conversation was created without a chat client.");

        /// <inheritdoc />
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This conversation was created without a chat client.");

        /// <inheritdoc />
        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}