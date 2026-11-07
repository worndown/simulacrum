namespace Simulacrum.AI.Chat.Querying;

/// <summary>
/// Filter for querying usage statistics. All criteria are optional and combined with AND.
/// </summary>
public record UsageQuery
{
    /// <summary>
    /// Inclusive lower bound on <c>Timestamp</c>.
    /// </summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>
    /// Inclusive upper bound on <c>Timestamp</c>.
    /// </summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>
    /// Restrict to a single provider name.
    /// </summary>
    public string? Provider { get; init; }

    /// <summary>Restrict to a single model publisher.</summary>
    public string? Publisher { get; init; }

    /// <summary>
    /// Restrict to a single model identifier.
    /// </summary>
    public string? ModelId { get; init; }

    /// <summary>
    /// Restrict to a single conversation.
    /// </summary>
    public Guid? ConversationId { get; init; }

    /// <summary>
    /// Restrict to a single turn.
    /// </summary>
    public Guid? TurnId { get; init; }
}
