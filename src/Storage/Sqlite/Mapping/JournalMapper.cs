using System.Text.Json;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite.Entities;

namespace Simulacrum.AI.Storage.Sqlite.Mapping;

/// <summary>
/// Versioned JSON envelope for turn interruption details and cleanup diagnostics.
/// </summary>
/// <param name="PayloadVersion">Encoding version of the interruption payload.</param>
/// <param name="Interruption">Recorded interruption details.</param>
/// <param name="CleanupErrors">Errors observed while cleaning up the interrupted turn.</param>
internal sealed record InterruptionEnvelope(int PayloadVersion, TurnInterruption Interruption, IReadOnlyList<ToolErrorDiagnostic> CleanupErrors);

/// <summary>
/// Reconstructs execution journal records and reviews from persisted rows, preserving payload read diagnostics.
/// </summary>
internal static class JournalMapper
{
    /// <summary>
    /// Reconstructs a turn record, retaining diagnostics and fallback evidence for unreadable transcript or interruption payloads.
    /// </summary>
    public static ExecutionTurnRecord ToRecord(ExecutionTurnEntity entity)
    {
        List<EvidenceCaptureError> errors = [];
        IReadOnlyList<TurnTranscriptSnapshot> snapshots;
        try
        {
            snapshots = JournalCodec.DeserializeSnapshots(entity.TranscriptSnapshotsJson, entity.TranscriptPayloadVersion);
            if (snapshots[^1].Sequence != entity.LatestSnapshotSequence)
            {
                throw new JsonException("Snapshot sequence disagrees with scalar evidence.");
            }
        }
        catch (Exception error)
        {
            errors.Add(JournalCodec.CaptureDiagnostic("ReadTranscript", error));
            snapshots = [new TurnTranscriptSnapshot(JournalCodec.PayloadVersion, entity.LatestSnapshotSequence, entity.UpdatedAt, [], [], [])];
        }

        TurnInterruption? interruption = null;
        IReadOnlyList<ToolErrorDiagnostic> cleanup = [];
        if (entity.InterruptionReason is { } reason)
        {
            try
            {
                InterruptionEnvelope envelope = JournalCodec.Deserialize<InterruptionEnvelope>(entity.InterruptionJson ?? "null");
                JournalCodec.RequireVersion(envelope.PayloadVersion);
                interruption = envelope.Interruption ?? throw new JsonException("Missing interruption.");
                if (interruption.Reason != reason)
                {
                    throw new JsonException("Interruption disagrees with scalar evidence.");
                }

                cleanup = envelope.CleanupErrors ?? [];
            }
            catch (Exception error)
            {
                EvidenceCaptureError diagnostic = JournalCodec.CaptureDiagnostic("ReadInterruption", error);
                errors.Add(diagnostic);
                interruption = new TurnInterruption(reason, entity.UpdatedAt, CaptureError: diagnostic);
            }
        }

        if (errors.Count > 0)
        {
            snapshots = snapshots.Take(snapshots.Count - 1).Append(snapshots[^1] with
            {
                CaptureErrors = snapshots[^1].CaptureErrors.Concat(errors).ToArray()
            }).ToArray();
        }

        ExecutionReviewAcknowledgement? acknowledgement = entity.ReviewedExecutionVersion is { } reviewed
            ? new ExecutionReviewAcknowledgement(entity.ReviewerId!, entity.ReviewedAt!.Value, reviewed, entity.ReviewNote, entity.ReviewVersion)
            : null;
        return new ExecutionTurnRecord(new JournaledTurnIdentity(entity.TurnId, entity.ConversationId, entity.OwnerId), entity.PersistenceMode, entity.Status,
            entity.Version, entity.BaseMessageCount, entity.CreatedAt, entity.UpdatedAt, entity.CompletedAt,
            snapshots, interruption, acknowledgement, cleanup);
    }

    /// <summary>
    /// Reconstructs an invocation attempt and its outcome, attaching diagnostics for missing or invalid payloads.
    /// </summary>
    public static ToolExecutionRecord ToRecord(ToolExecutionEntity entity, JournaledTurnIdentity identity)
    {
        EvidenceCaptureError? readError = null;

        // Decodes an optional payload and retains the first encoding or deserialization error.
        T? Read<T>(string? json, string stage, Func<string, T> decode)
        {
            if (json is null)
            {
                return default;
            }

            try
            {
                JournalCodec.RequireVersion(entity.PayloadVersion);
                return decode(json);
            }
            catch (Exception error)
            {
                readError ??= JournalCodec.CaptureDiagnostic(stage, error);
                return default;
            }
        }

        // Even payload-less unresolved rows must report an unsupported encoding version.
        try
        {
            JournalCodec.RequireVersion(entity.PayloadVersion);
        }
        catch (Exception error)
        {
            readError = JournalCodec.CaptureDiagnostic("ReadAttempt", error);
        }

        if (entity.ArgumentsJson is null || (entity.ResultCaptured && entity.ResultJson is null))
        {
            readError ??= new EvidenceCaptureError("ReadAttempt", nameof(JsonException), "Required captured evidence payload is missing.");
        }

        IReadOnlyDictionary<string, object?>? arguments = Read(entity.ArgumentsJson, "ReadArguments", json =>
        {
            JsonElement value = JournalCodec.DeserializeValue(json, entity.PayloadVersion);
            return value.ValueKind == JsonValueKind.Null ? null : JournalCodec.Deserialize<Dictionary<string, object?>>(value.GetRawText());
        });
        object? result = Read<object>(entity.ResultJson, "ReadResult", json =>
        {
            JsonElement value = JournalCodec.DeserializeValue(json, entity.PayloadVersion);
            return value.ValueKind == JsonValueKind.Null ? null! : value;
        });
        ToolErrorDiagnostic? diagnostic = Read(entity.ErrorJson, "ReadError", json =>
        {
            ToolErrorDiagnostic value = JournalCodec.Deserialize<ToolErrorDiagnostic>(json);
            if (value.Type is null || value.Message is null)
            {
                throw new JsonException("Invalid error diagnostic.");
            }

            return value;
        });
        EvidenceCaptureError? captureError = Read(entity.CaptureErrorJson, "ReadCaptureError", json =>
        {
            EvidenceCaptureError value = JournalCodec.Deserialize<EvidenceCaptureError>(json);
            if (value.Stage is null || value.Type is null || value.Message is null)
            {
                throw new JsonException("Invalid capture diagnostic.");
            }

            return value;
        });
        ToolInvocationOutcome? outcome = entity.Observation is { } observation
            ? new ToolInvocationOutcome(entity.AttemptId, observation, entity.NotInvokedReason, entity.InvocationStartedAt, entity.ObservedAt!.Value,
                result, entity.ResultCaptured, diagnostic, captureError ?? readError)
            : null;
        return new ToolExecutionRecord(entity.AttemptId, identity, new ToolCallPosition(entity.ModelRequestIndex, entity.MessageIndex, entity.ContentIndex, entity.CallOccurrenceIndex),
            entity.CallId, entity.ToolName, arguments, entity.DispatchState, entity.CheckpointedAt,
            entity.CheckpointedAt ?? entity.ObservedAt!.Value, entity.AttemptSequence, outcome, readError);
    }

    /// <summary>
    /// Builds a review record containing the turn and invocation attempts in sequence order.
    /// </summary>
    public static ExecutionReviewRecord ToReview(ExecutionTurnEntity entity)
    {
        ExecutionTurnRecord turn = ToRecord(entity);
        return new ExecutionReviewRecord(turn, entity.Attempts.OrderBy(a => a.AttemptSequence)
            .Select(a => ToolExecutionReview.FromRecord(ToRecord(a, turn.Identity), turn.Status)).ToArray());
    }
}