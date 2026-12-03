using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core;

/// <summary>
/// Provides additional chat roles used by model providers.
/// </summary>
public static class ChatRoles
{
    /// <summary>
    /// Gets the developer role for instructions supplied by the application developer.
    /// </summary>
    public static ChatRole Developer { get; } = new("developer");
}