using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Services;
using Simulacrum.AI.Execution;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registration entry point for the conversation domain/service layer (no persistence)
/// </summary>
public static class ConversationServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers <see cref="IConversationService"/> (scoped), plus <see cref="TimeProvider"/> and a
        /// default <see cref="IChatContextBuilder"/> (strips reasoning from prior turns) as singletons when
        /// not already registered. Does <b>not</b> register an <see cref="IConversationStore"/> — the caller
        /// must supply one (e.g. via <c>AddConversationData</c>) — nor <c>IChatClient</c>/<c>ISummarizer</c>.
        /// Pre-register a custom <see cref="IChatContextBuilder"/> to change how outbound context is shaped.
        /// </summary>
        public IServiceCollection AddConversations()
        {
            services.TryAddSingleton(TimeProvider.System);

            // Default outbound-context pipeline: drop prior-turn reasoning (no across-turn value, and
            // resending stale reasoning signatures risks provider errors). Overridable by the caller.
            services.TryAddSingleton<IChatContextBuilder>(_ => new ContextBuilder([new StripReasoningProcessor()]));

            services.AddScoped<IConversationService>(sp =>
            {
                TimeProvider time = sp.GetRequiredService<TimeProvider>();
                ToolExecutionJournalOptions options = (sp.GetService<ToolExecutionJournalOptions>() ?? new()) with { };
                return new ConversationService(
                    sp.GetRequiredService<IConversationStore>(), time,
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<ILogger<ConversationService>>(),
                    new ConversationJournalDependencies(new ToolExecutor(time, options), sp.GetService<ToolExecutionJournal>(), options),
                    sp.GetService<ISummarizer>(), sp.GetService<IChatContextBuilder>());
            });

            return services;
        }
    }
}
