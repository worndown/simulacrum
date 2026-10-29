using System.Net.Mime;
using System.Text;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Providers;

internal abstract record LlamaRequestPart;
internal sealed record LlamaTextPart(string Text) : LlamaRequestPart;
internal sealed record LlamaReasoningPart(string Text) : LlamaRequestPart;
internal sealed record LlamaTextAttachmentPart(string Text, string? Name, string MediaType) : LlamaRequestPart;

/// <summary>Ordered, immutable content and optional raw framing for history replay.</summary>
internal sealed record LlamaRequestMessage(ChatRole Role, IReadOnlyList<LlamaRequestPart> Parts, string? RawResponse);

/// <summary>
/// Snapshots caller inputs before queuing generation. No caller-owned messages, content,
/// attachment buffers, or option collections cross the preparation boundary.
/// </summary>
internal sealed class LlamaRequest
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    // This private copy is never handed to a backend; each backend receives its own clone.
    private readonly ChatOptions? options;

    private LlamaRequest(IReadOnlyList<LlamaRequestMessage> messages, ChatOptions? options)
    {
        this.Messages = messages;
        this.options = options;
        this.StopSequences = Array.AsReadOnly(options?.StopSequences?.ToArray() ?? []);
    }

    public IReadOnlyList<LlamaRequestMessage> Messages { get; }
    public string? Instructions => this.options?.Instructions;
    public int? MaxOutputTokens => this.options?.MaxOutputTokens;
    public IReadOnlyList<string> StopSequences { get; }

    internal ChatOptions? CreateBackendOptions() => this.options?.Clone();

    internal static LlamaRequest Create(IModelInfo modelInfo, IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();
        ChatOptions? snapshotOptions = options?.Clone();
        LlamaConverter.ValidateOptions(modelInfo, snapshotOptions);
        long byteLimit = (modelInfo.Properties?.GetValueOrDefault("llama.input_options") as LLamaInputOptions ?? new()).MaxAttachmentBytes;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteLimit);
        long attachmentBytes = 0;
        List<LlamaRequestMessage> snapshot = [];
        bool conversationStarted = false;
        foreach (ChatMessage message in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(message);
            ChatRole role = message.Role;
            if (role != ChatRole.System && role != ChatRole.Assistant && role != ChatRole.User)
                throw new NotSupportedException($"LLaMA chat does not support the {role} role.");
            if (role == ChatRole.System && conversationStarted)
                throw new ArgumentException("System messages must precede conversational messages.", nameof(messages));
            conversationStarted |= role != ChatRole.System;

            List<LlamaRequestPart> parts = [];
            foreach (AIContent content in message.Contents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentNullException.ThrowIfNull(content);
                switch (content)
                {
                    case TextContent text:
                        parts.Add(new LlamaTextPart(text.Text));
                        break;
                    case TextReasoningContent reasoning when role == ChatRole.Assistant:
                        parts.Add(new LlamaReasoningPart(reasoning.Text));
                        break;
                    case DataContent data:
                        attachmentBytes = checked(attachmentBytes + data.Data.Length);
                        if (attachmentBytes > byteLimit)
                            throw new SimulacrumChatException(modelInfo,
                                $"Attachments exceed the configured MaxAttachmentBytes limit of {byteLimit} bytes at '{data.Name ?? "unnamed attachment"}'.");
                        parts.Add(SnapshotTextAttachment(modelInfo, data));
                        break;
                    default:
                        throw new NotSupportedException($"LLaMA chat does not support {content.GetType().Name} in a {role} message.");
                }
            }

            string? raw = message.RawRepresentation as string ??
                (message.AdditionalProperties?.GetValueOrDefault(LlamaConverter.RawResponseProperty) as string);
            snapshot.Add(new(role, parts.AsReadOnly(), raw));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.Count == 0 || snapshot[^1].Role != ChatRole.User)
            throw new ArgumentException("Chat history must end with a user message.", nameof(messages));
        return new(snapshot.AsReadOnly(), snapshotOptions);
    }

    private static LlamaTextAttachmentPart SnapshotTextAttachment(IModelInfo modelInfo, DataContent data)
    {
        ContentType mediaType = new(data.MediaType);
        string mime = mediaType.MediaType;
        if (!mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) &&
            !mime.Equals("application/json", StringComparison.OrdinalIgnoreCase) &&
            !mime.Equals("application/xml", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"LLaMA chat does not support attachment '{data.Name ?? "unnamed attachment"}' with media type '{data.MediaType}'. Supported text attachments: text/*, application/json, application/xml (UTF-8).");
        if (!string.IsNullOrEmpty(mediaType.CharSet) &&
            !mediaType.CharSet.Equals("utf-8", StringComparison.OrdinalIgnoreCase) &&
            !mediaType.CharSet.Equals("utf8", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Attachment '{data.Name ?? "unnamed attachment"}' specifies charset '{mediaType.CharSet}'; LLaMA text attachments must use UTF-8.");

        ReadOnlySpan<byte> bytes = data.Data.Span;
        if (bytes.StartsWith("\ufeff"u8)) bytes = bytes[3..];
        try
        {
            return new(StrictUtf8.GetString(bytes), data.Name, data.MediaType);
        }
        catch (DecoderFallbackException exception)
        {
            throw new SimulacrumChatException(modelInfo,
                $"Attachment '{data.Name ?? "unnamed attachment"}' ({data.MediaType}) contains invalid UTF-8.", exception);
        }
    }
}
