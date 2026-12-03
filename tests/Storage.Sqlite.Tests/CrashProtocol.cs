namespace Simulacrum.AI.Storage.Sqlite.Tests;

// Shared wire DTOs only; no runtime failpoints or additional application APIs.
public enum CrashBoundary
{
    BeforeCheckpointCommit,
    AfterCheckpointCommit,
    AfterExternalEffect,
    BeforeOutcomeCommit,
    AfterOutcomeCommit,
    BeforeAtomicCommit,
    AfterAtomicCommit,
    DuringStream
}

public sealed record CrashInspection(
    Guid TurnId,
    Guid? ConversationId,
    string OwnerId,
    string Status,
    long Version,
    string[] Observations,
    string?[] Advisories,
    string?[] Results,
    string[] SnapshotText,
    int[] PartialUpdateCounts,
    bool[] StreamCompleted,
    int FolderCount,
    int ConversationCount,
    int MessageCount,
    int SearchCount,
    int RawSearchCount,
    int UsageCount,
    string[] Effects,
    string DurableRows);