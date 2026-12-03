using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Tests.Chat
{
    /// <summary>
    /// Test rig around a real <see cref="ConversationService"/>: a shared in-memory store, a
    /// controllable summarizer, and a frozen clock. Exposes <see cref="Service"/> as the concrete type
    /// (not <see cref="IConversationService"/>) so tests can call
    /// <see cref="ConversationService.DrainNamingTasksAsync"/> — the auto-naming synchronization seam
    /// that is deliberately kept off the interface — directly, without a cast.
    /// </summary>
    internal sealed class ConversationServiceHarness : IDisposable
    {
        private ConversationServiceHarness(
            ConversationService service,
            InMemoryConversationStore store,
            FakeSummarizer summarizer,
            FakeTimeProvider time)
        {
            this.Service = service;
            this.Store = store;
            this.Summarizer = summarizer;
            this.Time = time;
        }

        /// <summary>The system under test, concretely typed so the test-only drain seam is reachable.</summary>
        public ConversationService Service { get; }

        public InMemoryConversationStore Store { get; }

        public FakeSummarizer Summarizer { get; }

        public FakeTimeProvider Time { get; }

        /// <summary>
        /// Builds a harness. With <paramref name="withSummarizer"/> false the service is constructed
        /// without a summarizer, so auto-naming never triggers (mirrors a deployment that opts out of
        /// titling).
        /// </summary>
        public static ConversationServiceHarness Create(bool withSummarizer = true)
        {
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var store = new InMemoryConversationStore(time);
            var summarizer = new FakeSummarizer();

            var service = new ConversationService(
                store,
                time,
                new SharedStoreScopeFactory(store),
                NullLogger<ConversationService>.Instance,
                withSummarizer ? summarizer : null);

            return new ConversationServiceHarness(service, store, summarizer, time);
        }

        /// <summary>Seeds a conversation directly and returns its id.</summary>
        public Guid SeedConversation(string? name = null, IEnumerable<ChatMessage>? messages = null, string path = ConversationPath.Root)
            => this.Store.Seed(name, messages, path);

        /// <summary>Reads current metadata (name, flags, token) for assertions.</summary>
        public Task<ConversationMetadata?> GetMetadata(Guid id)
            => this.Store.GetConversationMetadataAsync(id);

        public void Dispose() => this.Service.Dispose();

        /// <summary>
        /// Minimal <see cref="IServiceScopeFactory"/> that hands every scope the one shared store —
        /// matching how the service resolves a fresh <see cref="IConversationStore"/> per naming task
        /// from a DI scope, without pulling in a real container.
        /// </summary>
        private sealed class SharedStoreScopeFactory : IServiceScopeFactory, IServiceScope, IServiceProvider
        {
            private readonly IConversationStore store;

            public SharedStoreScopeFactory(IConversationStore store) => this.store = store;

            public IServiceProvider ServiceProvider => this;

            public IServiceScope CreateScope() => this;

            public object? GetService(Type serviceType)
                => serviceType == typeof(IConversationStore) ? this.store : null;

            public void Dispose()
            {
            }
        }
    }
}
