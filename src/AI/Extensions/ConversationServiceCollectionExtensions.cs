using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Services;
using Simulacrum.AI.Execution;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registration entry point for the conversation domain/service layer (no persistence)
/// </summary>
public static class ConversationServiceCollectionExtensions
{
    /// <summary>
    /// Registers default time, journal options and tool executor services when they are not already registered.
    /// </summary>
    private static void AddExecutionDefaults(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ToolExecutionJournalOptions>();
        services.TryAddSingleton<IToolExecutor>(sp => new ToolExecutor(
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ToolExecutionJournalOptions>()));
    }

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
            ArgumentNullException.ThrowIfNull(services);
            AddExecutionDefaults(services);

            // Default outbound-context pipeline: drop prior-turn reasoning (no across-turn value, and
            // resending stale reasoning signatures risks provider errors). Overridable by the caller.
            services.TryAddSingleton<IChatContextBuilder>(_ => new ContextBuilder([new StripReasoningProcessor()]));

            services.AddScoped<IConversationService>(sp =>
            {
                TimeProvider time = sp.GetRequiredService<TimeProvider>();
                ToolExecutionJournalOptions options = sp.GetRequiredService<ToolExecutionJournalOptions>() with { };
                options.Validate();
                return new ConversationService(
                    sp.GetRequiredService<IConversationStore>(), time,
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<ILogger<ConversationService>>(),
                    new ConversationJournalDependencies(sp.GetRequiredService<IToolExecutor>(), sp.GetService<ToolExecutionJournal>(), options),
                    sp.GetService<ISummarizer>(), sp.GetService<IChatContextBuilder>());
            });

            return services;
        }

        /// <summary>
        /// Enables automatic non-streaming execution journaling before applying overrides. Requires a
        /// conversation backend with atomic history/journal completion, such as AddSqliteConversations.
        /// Existing facade, time provider and executor registrations are preserved; no store is created.
        /// </summary>
        public IServiceCollection AddToolExecutionJournaling(Action<ToolExecutionJournalOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(services);
            ToolExecutionJournalOptions options = new() { Enabled = true };
            configure?.Invoke(options);
            options.Validate();
            services.AddSingleton(options with { });
            AddExecutionDefaults(services);
            return services;
        }
    }
}
