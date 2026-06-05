using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Extensions
{
    /// <summary>
    /// Registration entry point for the conversation domain/service layer (no persistence)
    /// </summary>
    public static class ServiceCollection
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

                services.AddScoped<IConversationService>(sp => new ConversationService(
                    sp.GetRequiredService<IConversationStore>(),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<ILogger<ConversationService>>(),
                    sp.GetService<ISummarizer>(),
                    sp.GetService<IChatContextBuilder>()));

                return services;
            }
        }

    }
}