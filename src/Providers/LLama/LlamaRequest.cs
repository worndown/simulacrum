using System.Net.Mime;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Providers;

internal abstract record LlamaRequestPart;
internal sealed record LlamaTextPart(string Text) : LlamaRequestPart;
internal sealed record LlamaReasoningPart(string Text) : LlamaRequestPart;
internal sealed record LlamaTextAttachmentPart(string Text, string? Name, string MediaType) : LlamaRequestPart;
internal abstract record LlamaImageRequestPart(string? Name) : LlamaRequestPart;
internal sealed record LlamaRenderedImagePart(ILlamaImage Image, string? ImageName) : LlamaImageRequestPart(ImageName);
internal sealed record LlamaImagePart : LlamaImageRequestPart
{
    private readonly byte[] data;
    internal LlamaImagePart(ReadOnlySpan<byte> data, string? name, string mediaType) : base(name)
        => (this.data, this.MediaType) = (data.ToArray(), mediaType);
    public ReadOnlyMemory<byte> Data => this.data;
    public string MediaType { get; }
}
internal sealed record LlamaPdfPart : LlamaRequestPart
{
    private readonly byte[] data;
    internal LlamaPdfPart(ReadOnlySpan<byte> data, string? name, IReadOnlyList<int>? pages)
        => (this.data, this.Name, this.Pages) = (data.ToArray(), name, pages);
    public ReadOnlyMemory<byte> Data => this.data;
    public string? Name { get; }
    public IReadOnlyList<int>? Pages { get; }
}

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

    private LlamaRequest(IModelInfo modelInfo, LLamaInputOptions inputOptions, IReadOnlyList<LlamaRequestMessage> messages, ChatOptions? options)
    {
        this.ModelInfo = modelInfo;
        this.InputOptions = inputOptions;
        this.Messages = messages;
        this.options = options;
        this.StopSequences = Array.AsReadOnly(options?.StopSequences?.ToArray() ?? []);
    }

    public IReadOnlyList<LlamaRequestMessage> Messages { get; }
    public IModelInfo ModelInfo { get; }
    public LLamaInputOptions InputOptions { get; }
    public bool HasImages => this.Messages.Any(message => message.Parts.Any(part => part is LlamaImageRequestPart));
    public bool HasPdfs => this.Messages.Any(message => message.Parts.Any(part => part is LlamaPdfPart));
    public string? Instructions => this.options?.Instructions;
    public int? MaxOutputTokens => this.options?.MaxOutputTokens;
    public IReadOnlyList<string> StopSequences { get; }

    internal ChatOptions? CreateBackendOptions() => this.options?.Clone();
    internal LlamaRequest WithMessages(IReadOnlyList<LlamaRequestMessage> messages)
        => new(this.ModelInfo, this.InputOptions, messages, this.options);

    internal PdfMode EffectivePdfMode => this.InputOptions.PdfMode == PdfMode.Auto
        ? (LlamaModelCapabilities.GetReport(this.ModelInfo).Image is { IsSupported: true, Verification: LLamaVerificationStatus.Verified }
            ? PdfMode.TextAndImages : PdfMode.TextOnly)
        : this.InputOptions.PdfMode;

    internal static LlamaRequest Create(IModelInfo modelInfo, IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();
        ChatOptions? snapshotOptions = options?.Clone();
        LlamaConverter.ValidateOptions(modelInfo, snapshotOptions);
        LLamaInputOptions input = modelInfo.Properties?.GetValueOrDefault("llama.input_options") as LLamaInputOptions ?? new();
        long byteLimit = input.MaxAttachmentBytes;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.MaxImages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.MaxImagePixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.MaxPdfPages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.PdfRenderDpi);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.PdfMaxEdgePixels);
        if (!Enum.IsDefined(input.PdfMode)) throw new ArgumentOutOfRangeException(nameof(input.PdfMode));
        long attachmentBytes = 0;
        int imageCount = 0;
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
                        string mime = new ContentType(data.MediaType).MediaType;
                        if (mime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
                        {
                            if (input.PdfMode == PdfMode.TextAndImages &&
                                LlamaModelCapabilities.GetReport(modelInfo).Image is not { IsSupported: true, Verification: LLamaVerificationStatus.Verified })
                                throw new NotSupportedException($"PDF attachment '{data.Name ?? "unnamed attachment"}' with PdfMode.TextAndImages requires a verified vision projector. Configure projectorPath or use PdfMode.TextOnly.");
                            parts.Add(new LlamaPdfPart(data.Data.Span, data.Name, SnapshotPdfPages(data, input.MaxPdfPages, cancellationToken)));
                        }
                        else if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        {
                            LLamaCapability image = LlamaModelCapabilities.GetReport(modelInfo).Image;
                            if (!image.IsSupported || image.Verification != LLamaVerificationStatus.Verified)
                                throw new NotSupportedException($"Image attachment '{data.Name ?? "unnamed attachment"}' requires a verified vision projector. Configure projectorPath and enable vision when creating the LLaMA client.");
                            if (++imageCount > input.MaxImages)
                                throw new SimulacrumChatException(modelInfo, $"Images exceed the configured MaxImages limit of {input.MaxImages} at '{data.Name ?? "unnamed attachment"}'.");
                            parts.Add(new LlamaImagePart(data.Data.Span, data.Name, data.MediaType));
                        }
                        else parts.Add(SnapshotTextAttachment(modelInfo, data));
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
        return new(modelInfo, input, snapshot.AsReadOnly(), snapshotOptions);
    }

    private static IReadOnlyList<int>? SnapshotPdfPages(DataContent data, int limit, CancellationToken cancellationToken)
    {
        if (data.AdditionalProperties?.TryGetValue("llama.pdf.pages", out object? value) != true) return null;
        IEnumerable<int> selection = value switch
        {
            IEnumerable<int> pages => pages,
            JsonElement { ValueKind: JsonValueKind.Array } json => json.EnumerateArray().Select(page =>
                page.ValueKind == JsonValueKind.Number && page.TryGetInt32(out int number)
                    ? number : throw new ArgumentException("llama.pdf.pages must contain integer page numbers.")),
            _ => throw new ArgumentException("llama.pdf.pages must be a sequence of unique, one-based integer page numbers in document order.")
        };
        List<int> snapshot = [];
        foreach (int page in selection)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (page <= (snapshot.Count == 0 ? 0 : snapshot[^1]))
                throw new ArgumentException("llama.pdf.pages must contain unique, positive page numbers in document order.");
            if (snapshot.Count == limit)
                throw new ArgumentException($"llama.pdf.pages exceeds MaxPdfPages ({limit}).");
            snapshot.Add(page);
        }
        if (snapshot.Count == 0) throw new ArgumentException("llama.pdf.pages must select at least one page.");
        return snapshot.AsReadOnly();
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
