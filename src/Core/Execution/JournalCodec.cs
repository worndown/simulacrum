using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// Contains a detached evidence value, its capture status, and any capture diagnostics.
/// </summary>
/// <param name="Value">The detached evidence value, when capture succeeds.</param>
/// <param name="Captured">Whether evidence capture succeeded.</param>
/// <param name="Errors">The diagnostics produced by evidence capture.</param>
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

    /// <summary>
    /// Captures a detached transcript with replay data, or returns capture diagnostics on failure.
    /// </summary>
    public static JournalCapture<TurnTranscriptSnapshot> CaptureTranscript(TurnTranscriptSnapshot source)
    {
        try
        {
            ChatMessage[] messages = source.Messages.Select(message =>
            {
                ChatMessage copy = Clone(message);
                PreserveReplay(message.RawRepresentation, copy.AdditionalProperties ??= new AdditionalPropertiesDictionary());
                PreserveContentReplay(message.Contents, copy.Contents);
                return copy;
            }).ToArray();

            ChatResponseUpdate[] updates = source.PartialUpdates.Select(update =>
            {
                ChatResponseUpdate copy = Clone(update);
                PreserveReplay(update.RawRepresentation, copy.AdditionalProperties ??= new AdditionalPropertiesDictionary());
                PreserveContentReplay(update.Contents, copy.Contents);
                return copy;
            }).ToArray();
            
            return new JournalCapture<TurnTranscriptSnapshot>(source with
            {
                Messages = messages, PartialUpdates = updates,
                CaptureErrors = source.CaptureErrors.Select(Bound).ToArray()
            }, true, []);
        }
        catch (Exception error)
        {
            return new JournalCapture<TurnTranscriptSnapshot>(null, false, [CaptureDiagnostic("Transcript", error)]);
        }
    }

    /// <summary>
    /// Captures tool arguments as detached JSON evidence.
    /// </summary>
    public static JournalCapture<JsonElement> CaptureArguments(IReadOnlyDictionary<string, object?>? arguments)
        => CaptureJson(arguments, "Arguments");

    /// <summary>
    /// Captures a tool result as detached JSON evidence.
    /// </summary>
    public static JournalCapture<JsonElement> CaptureResult(object? result)
        => CaptureJson(result, "Result");

    /// <summary>
    /// Captures bounded exception type, message, and stack details without traversing the exception graph.
    /// </summary>
    public static ToolErrorDiagnostic CaptureException(Exception exception)
    {
        // Exception.Data, inner graphs and user-defined formatting are never evaluated.
        string message;
        string? stack;
        try
        {
            message = exception.Message;
        }
        catch
        {
            message = "Exception message unavailable.";
        }

        try
        {
            stack = exception.StackTrace;
        }
        catch
        {
            stack = null;
        }

        return new ToolErrorDiagnostic(Limit(exception.GetType().FullName ?? "Exception")!, Limit(message)!, Limit(stack));
    }

    /// <summary>
    /// Truncates each tool error diagnostic field to the journal diagnostic limit.
    /// </summary>
    public static ToolErrorDiagnostic Bound(ToolErrorDiagnostic error)
        => new(Limit(error.Type)!, Limit(error.Message)!, Limit(error.StackTrace), Limit(error.Code));

    /// <summary>
    /// Truncates each evidence capture diagnostic field to the journal diagnostic limit.
    /// </summary>
    public static EvidenceCaptureError Bound(EvidenceCaptureError error)
        => new(Limit(error.Stage)!, Limit(error.Type)!, Limit(error.Message)!, Limit(error.ContentPath));

    /// <summary>
    /// Captures a bounded exception diagnostic for the specified evidence capture stage.
    /// </summary>
    public static EvidenceCaptureError CaptureDiagnostic(string stage, Exception error)
    {
        ToolErrorDiagnostic diagnostic = CaptureException(error);
        return new EvidenceCaptureError(stage, diagnostic.Type, diagnostic.Message);
    }

    /// <summary>
    /// Creates a transcript snapshot containing bounded diagnostics and no message or update content.
    /// </summary>
    public static TurnTranscriptSnapshot DiagnosticSnapshot(TurnTranscriptSnapshot source, IReadOnlyList<EvidenceCaptureError> errors)
        => source with { Messages = [], PartialUpdates = [], CaptureErrors = source.CaptureErrors.Concat(errors).Select(Bound).ToArray() };

    /// <summary>
    /// Serializes transcript snapshots in an envelope with a supported payload version.
    /// </summary>
    public static string SerializeSnapshots(IReadOnlyList<TurnTranscriptSnapshot> snapshots, int payloadVersion)
    {
        RequireVersion(payloadVersion);
        return Serialize(new SnapshotEnvelope(payloadVersion, snapshots));
    }

    /// <summary>
    /// Deserializes transcript snapshots and validates their versions, ordering, and required content.
    /// </summary>
    public static IReadOnlyList<TurnTranscriptSnapshot> DeserializeSnapshots(string json, int payloadVersion)
    {
        RequireVersion(payloadVersion);
        SnapshotEnvelope envelope = Deserialize<SnapshotEnvelope>(json);
        RequireVersion(envelope.PayloadVersion);
        if (envelope.Snapshots is not { Count: > 0 })
        {
            throw new JsonException("Missing transcript snapshots.");
        }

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
            {
                throw new JsonException("Invalid transcript snapshot envelope.");
            }

            previous = snapshot.CapturedAt;
        }

        return envelope.Snapshots;
    }

    /// <summary>
    /// Serializes a JSON evidence value in an envelope with the current payload version.
    /// </summary>
    public static string SerializeValue(JsonElement value) => Serialize(new ValueEnvelope(PayloadVersion, value));

    /// <summary>
    /// Deserializes and detaches a JSON evidence value after validating its payload version.
    /// </summary>
    public static JsonElement DeserializeValue(string json, int payloadVersion)
    {
        RequireVersion(payloadVersion);
        ValueEnvelope envelope = Deserialize<ValueEnvelope>(json);
        RequireVersion(envelope.PayloadVersion);
        if (envelope.Value.ValueKind == JsonValueKind.Undefined)
        {
            throw new JsonException("Missing evidence value.");
        }

        return envelope.Value.Clone();
    }

    /// <summary>
    /// Serializes a value using the journal evidence serialization options.
    /// </summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// Deserializes a required value using the journal evidence serialization options.
    /// </summary>
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Missing evidence payload.");

    /// <summary>
    /// Throws if the evidence payload version is unsupported.
    /// </summary>
    public static void RequireVersion(int version)
    {
        if (version != PayloadVersion)
        {
            throw new NotSupportedException("Unsupported journal evidence payload version.");
        }
    }

    /// <summary>
    /// Creates journal serialization options that exclude runtime representations and reject live exceptions.
    /// </summary>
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
                        info.Properties[i].Name.Equals("Exception", StringComparison.OrdinalIgnoreCase))
                    {
                        info.Properties.RemoveAt(i);
                    }
                }
            }
        });
        options.Converters.Add(new LiveExceptionConverter());
        return options;
    }

    /// <summary>
    /// Copies supported replay representations from source content to its detached copies.
    /// </summary>
    private static void PreserveContentReplay(IList<AIContent> source, IList<AIContent> copies)
    {
        for (int i = 0; i < source.Count; i++)
        {
            PreserveReplay(source[i].RawRepresentation, copies[i].AdditionalProperties ??= new AdditionalPropertiesDictionary());
        }
    }

    /// <summary>
    /// Stores string or JSON replay data in additional properties without traversing runtime provider objects.
    /// </summary>
    private static void PreserveReplay(object? raw, AdditionalPropertiesDictionary properties)
    {
        // Never enumerate an SDK representation, even when it would happen to serialize.
        if (raw is string text)
        {
            properties[ReplayProperty] = text;
        }
        else if (raw is JsonElement json)
        {
            properties[ReplayProperty] = json.Clone();
        }
        else if (raw is JsonDocument document)
        {
            properties[ReplayProperty] = document.RootElement.Clone();
        }
    }

    /// <summary>
    /// Serializes a value to detached JSON and records diagnostics if capture fails.
    /// </summary>
    private static JournalCapture<JsonElement> CaptureJson(object? value, string stage)
    {
        try
        {
            return new JournalCapture<JsonElement>(JsonSerializer.SerializeToElement(value, Options).Clone(), true, []);
        }
        catch (Exception error)
        {
            return new JournalCapture<JsonElement>(default, false, [CaptureDiagnostic(stage, error)]);
        }
    }

    /// <summary>
    /// Truncates an oversized diagnostic string and appends a truncation marker.
    /// </summary>
    private static string? Limit(string? value)
        => value is { Length: > DiagnosticLimit } ? value[..DiagnosticLimit] + " [truncated]" : value;

    /// <summary>
    /// Creates a detached copy of a value through journal serialization.
    /// </summary>
    private static T Clone<T>(T value) => Deserialize<T>(Serialize(value));

    /// <summary>
    /// Contains transcript snapshots and the version of their serialized payload.
    /// </summary>
    /// <param name="PayloadVersion">The version of the serialized snapshot format.</param>
    /// <param name="Snapshots">The ordered transcript snapshots.</param>
    private sealed record SnapshotEnvelope(int PayloadVersion, IReadOnlyList<TurnTranscriptSnapshot> Snapshots);

    /// <summary>
    /// Contains a JSON evidence value and the version of its serialized payload.
    /// </summary>
    /// <param name="PayloadVersion">The version of the serialized evidence format.</param>
    /// <param name="Value">The JSON evidence value.</param>
    private sealed record ValueEnvelope(int PayloadVersion, JsonElement Value);

    /// <summary>
    /// Rejects serialization and deserialization of live exception objects in journal evidence.
    /// </summary>
    private sealed class LiveExceptionConverter : JsonConverter<Exception>
    {
        /// <summary>
        /// Determines whether a type is an exception type handled by this converter.
        /// </summary>
        public override bool CanConvert(Type typeToConvert) => typeof(Exception).IsAssignableFrom(typeToConvert);

        /// <summary>
        /// Throws because live exceptions cannot be deserialized as journal evidence.
        /// </summary>
        public override Exception Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException("Live exceptions are not journal evidence.");

        /// <summary>
        /// Throws because live exceptions cannot be serialized as journal evidence.
        /// </summary>
        public override void Write(Utf8JsonWriter writer, Exception value, JsonSerializerOptions options) => throw new NotSupportedException("Live exceptions are not journal evidence.");
    }
}