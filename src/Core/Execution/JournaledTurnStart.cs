using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// Contains the identity, persistence mode, and initial message state needed to begin a journaled turn.
/// </summary>
/// <param name="Identity">The turn, conversation, and owner identity.</param>
/// <param name="PersistenceMode">The persistence mode for the turn.</param>
/// <param name="History">The history preceding the new turn.</param>
/// <param name="InitialMessages">The messages that start the new turn.</param>
/// <param name="RequestHistory">The history to send to the model, or null to use the full history.</param>
/// <param name="BaseMessageCount">The persisted conversation message count before the turn, when applicable.</param>
internal sealed record JournaledTurnStart(
    JournaledTurnIdentity Identity,
    ExecutionPersistenceMode PersistenceMode,
    IReadOnlyList<ChatMessage> History,
    IReadOnlyList<ChatMessage> InitialMessages,
    IReadOnlyList<ChatMessage>? RequestHistory = null,
    int? BaseMessageCount = null);

/// <summary>
/// Contains detached completion evidence and the expected journal version for an atomic conversation commit.
/// </summary>
/// <param name="Identity">The identity of the turn being committed.</param>
/// <param name="ExpectedJournalVersion">The journal version required for the atomic commit.</param>
/// <param name="FinalSnapshot">The detached final transcript snapshot.</param>
/// <param name="Messages">The turn messages to persist in the conversation.</param>
/// <param name="Responses">The accepted model responses for the turn.</param>
/// <param name="ExchangeComplete">Whether the model and tool exchange is complete.</param>
internal sealed record PreparedTurnCompletion(
    JournaledTurnIdentity Identity,
    long ExpectedJournalVersion,
    TurnTranscriptSnapshot FinalSnapshot,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<ChatResponse> Responses,
    bool ExchangeComplete);