using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

internal sealed record JournaledTurnStart(
    JournaledTurnIdentity Identity, ExecutionPersistenceMode PersistenceMode,
    IReadOnlyList<ChatMessage> History, IReadOnlyList<ChatMessage> InitialMessages,
    IReadOnlyList<ChatMessage>? RequestHistory = null, int? BaseMessageCount = null);

internal sealed record PreparedTurnCompletion(
    JournaledTurnIdentity Identity, long ExpectedJournalVersion, TurnTranscriptSnapshot FinalSnapshot,
    IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ChatResponse> Responses, bool ExchangeComplete);
