using Microsoft.Extensions.AI;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Tests.Chat
{
    /// <summary>
    /// A controllable <see cref="ISummarizer"/> for service auto-naming tests.
    /// </summary>
    internal sealed class FakeSummarizer : ISummarizer
    {
        private int callCount;

        public string Title { get; set; } = "Generated Title";

        public ChatClientMetadata? ClientMetadata { get; set; }

        public Exception? FailWith { get; set; }

        public Task? DelayCompletion { get; set; }

        public int CallCount => Volatile.Read(ref this.callCount);

        public ChatMessage? LastMessage { get; private set; }

        public async Task<SummaryResponse<string>> GenerateConversationNameAsync(ChatMessage userMessage)
        {
            Interlocked.Increment(ref this.callCount);
            this.LastMessage = userMessage;

            if (this.DelayCompletion is not null)
            {
                await this.DelayCompletion.ConfigureAwait(false);
            }

            if (this.FailWith is not null)
            {
                throw this.FailWith;
            }

            var usage = new UsageDetails { InputTokenCount = 7, OutputTokenCount = 4 };
            return new SummaryResponse<string>(this.Title, usage, new FakeModelInfo(), this.ClientMetadata);
        }
    }
}