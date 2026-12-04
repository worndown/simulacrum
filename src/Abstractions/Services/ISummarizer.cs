using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Services;

/// <summary>
/// Generates summaries from chat messages.
/// </summary>
public interface ISummarizer
{
    /// <summary>
    /// Generates conversation name from user message.
    /// </summary>
    /// <param name="userMessage">User message to summarize.</param>
    /// <returns>Generated conversation name.</returns>
    Task<SummaryResponse<string>> GenerateConversationNameAsync(ChatMessage userMessage);
}
