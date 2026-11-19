using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Mapping;

internal sealed record JournalCapture<T>(T? Value, bool Captured, IReadOnlyList<EvidenceCaptureError> Errors);

/// <summary>
/// Versioned, detached boundary evidence. Snapshots contain the entire current turn and grow with
/// turn size and boundary count; retention/purge is explicit. Runtime objects never become history.
/// </summary>
internal static class JournalCodec
{
    internal const int PayloadVersion = 1;
    internal const int DiagnosticLimit = 4096;
    internal const string ReplayProperty = "journal.raw_representation";
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        JsonSerializerOptions options = new(AIJsonUtilities.DefaultOptions);
        // Remove runtime properties from the serialization contract before any getter is evaluated.
        options.TypeInfoResolver = (options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver()).WithAddedModifier(info =>
        {
            if (typeof(AIContent).IsAssignableFrom(info.Type) || typeof(ChatMessage).IsAssignableFrom(info.Type) ||
                typeof(ChatResponseUpdate).IsAssignableFrom(info.Type) || typeof(ChatResponse).IsAssignableFrom(info.Type))
            {
                for (int i = info.Properties.Count - 1; i >= 0; i--)
                {
                    if (info.Properties[i].Name.Equals("RawRepresentation", StringComparison.OrdinalIgnoreCase) ||
                        info.Properties[i].Name.Equals("Exception", StringComparison.OrdinalIgnoreCase)) info.Properties.RemoveAt(i);
                }
            }
        });
        options.Converters.Add(new LiveExceptionConverter());
        return options;
    }

    public static JournalCapture<TurnTranscriptSnapshot> CaptureTranscript(TurnTranscriptSnapshot source)
    {
        try
        {
            ChatMessage[] messages = source.Messages.Select(message =>
            {
                ChatMessage copy = Clone(message);
                PreserveReplay(message.RawRepresentation, copy.AdditionalProperties ??= new());
                PreserveContentReplay(message.Contents, copy.Contents);
                return copy;
            }).ToArray();
            ChatResponseUpdate[] updates = source.PartialUpdates.Select(update =>
            {
                ChatResponseUpdate copy = Clone(update);
                PreserveReplay(update.RawRepresentation, copy.AdditionalProperties ??= new());
                PreserveContentReplay(update.Contents, copy.Contents);
                return copy;
            }).ToArray();
            return new(source with { Messages = messages, PartialUpdates = updates,
                CaptureErrors = source.CaptureErrors.Select(Bound).ToArray() }, true, []);
        }
        catch (Exception error)
        {
            return new(null, false, [CaptureDiagnostic("Transcript", error)]);
        }
    }

    private static void PreserveContentReplay(IList<AIContent> source, IList<AIContent> copies)
    {
        for (int i = 0; i < source.Count; i++)
            PreserveReplay(source[i].RawRepresentation, copies[i].AdditionalProperties ??= new());
    }

    private static void PreserveReplay(object? raw, AdditionalPropertiesDictionary properties)
    {
        // Never enumerate an SDK representation, even when it would happen to serialize.
        if (raw is string text) properties[ReplayProperty] = text;
        else if (raw is JsonElement json) properties[ReplayProperty] = json.Clone();
        else if (raw is JsonDocument document) properties[ReplayProperty] = document.RootElement.Clone();
    }

    public static JournalCapture<JsonElement> CaptureArguments(IReadOnlyDictionary<string, object?>? arguments)
        => CaptureJson(arguments, "Arguments");

    public static JournalCapture<JsonElement> CaptureResult(object? result) => CaptureJson(result, "Result");

    private static JournalCapture<JsonElement> CaptureJson(object? value, string stage)
    {
        try { return new(JsonSerializer.SerializeToElement(value, Options).Clone(), true, []); }
        catch (Exception error) { return new(default, false, [CaptureDiagnostic(stage, error)]); }
    }

    public static ToolErrorDiagnostic CaptureException(Exception exception)
    {
        // Exception.Data, inner graphs and user-defined formatting are never evaluated.
        string message;
        string? stack;
        try { message = exception.Message; } catch { message = "Exception message unavailable."; }
        try { stack = exception.StackTrace; } catch { stack = null; }
        return new(Limit(exception.GetType().FullName ?? "Exception")!, Limit(message)!, Limit(stack));
    }

    public static ToolErrorDiagnostic Bound(ToolErrorDiagnostic error)
        => new(Limit(error.Type)!, Limit(error.Message)!, Limit(error.StackTrace), Limit(error.Code));

    public static EvidenceCaptureError Bound(EvidenceCaptureError error)
        => new(Limit(error.Stage)!, Limit(error.Type)!, Limit(error.Message)!, Limit(error.ContentPath));

    public static EvidenceCaptureError CaptureDiagnostic(string stage, Exception error)
    {
        ToolErrorDiagnostic diagnostic = CaptureException(error);
        return new(stage, diagnostic.Type, diagnostic.Message);
    }

    private static string? Limit(string? value)
        => value is { Length: > DiagnosticLimit } ? value[..DiagnosticLimit] + " [truncated]" : value;

    public static TurnTranscriptSnapshot DiagnosticSnapshot(TurnTranscriptSnapshot source, IReadOnlyList<EvidenceCaptureError> errors)
        => source with { Messages = [], PartialUpdates = [], CaptureErrors = source.CaptureErrors.Concat(errors).Select(Bound).ToArray() };

    public static string SerializeSnapshots(IReadOnlyList<TurnTranscriptSnapshot> snapshots, int payloadVersion)
    {
        RequireVersion(payloadVersion);
        return Serialize(new SnapshotEnvelope(payloadVersion, snapshots));
    }

    public static IReadOnlyList<TurnTranscriptSnapshot> DeserializeSnapshots(string json, int payloadVersion)
    {
        RequireVersion(payloadVersion);
        SnapshotEnvelope envelope = Deserialize<SnapshotEnvelope>(json);
        RequireVersion(envelope.PayloadVersion);
        if (envelope.Snapshots is not { Count: > 0 }) throw new JsonException("Missing transcript snapshots.");
        long expected = 0;
        DateTimeOffset previous = DateTimeOffset.MinValue;
        foreach (TurnTranscriptSnapshot snapshot in envelope.Snapshots)
        {
            RequireVersion(snapshot.PayloadVersion);
            if (snapshot.Sequence != expected++ || snapshot.CapturedAt < previous || snapshot.Messages is null ||
                snapshot.PartialUpdates is null || snapshot.CaptureErrors is null || snapshot.ActiveModelRequestIndex is < 0 ||
                snapshot.Messages.Any(m => m is null || m.Contents is null || m.Contents.Any(c => c is null)) ||
                snapshot.PartialUpdates.Any(u => u is null || u.Contents is null || u.Contents.Any(c => c is null)) ||
                snapshot.CaptureErrors.Any(e => e is null || e.Stage is null || e.Type is null || e.Message is null))
                throw new JsonException("Invalid transcript snapshot envelope.");
            previous = snapshot.CapturedAt;
        }
        return envelope.Snapshots;
    }

    public static string SerializeValue(JsonElement value) => Serialize(new ValueEnvelope(PayloadVersion, value));

    public static JsonElement DeserializeValue(string json, int payloadVersion)
    {
        RequireVersion(payloadVersion);
        ValueEnvelope envelope = Deserialize<ValueEnvelope>(json);
        RequireVersion(envelope.PayloadVersion);
        if (envelope.Value.ValueKind == JsonValueKind.Undefined) throw new JsonException("Missing evidence value.");
        return envelope.Value.Clone();
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Missing evidence payload.");
    private static T Clone<T>(T value) => Deserialize<T>(Serialize(value));

    public static void RequireVersion(int version)
    {
        if (version != PayloadVersion) throw new NotSupportedException("Unsupported journal evidence payload version.");
    }

    private sealed record SnapshotEnvelope(int PayloadVersion, IReadOnlyList<TurnTranscriptSnapshot> Snapshots);
    private sealed record ValueEnvelope(int PayloadVersion, JsonElement Value);
    private sealed class LiveExceptionConverter : JsonConverter<Exception>
    {
        public override bool CanConvert(Type typeToConvert) => typeof(Exception).IsAssignableFrom(typeToConvert);
        public override Exception Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException("Live exceptions are not journal evidence.");
        public override void Write(Utf8JsonWriter writer, Exception value, JsonSerializerOptions options) => throw new NotSupportedException("Live exceptions are not journal evidence.");
    }
}
