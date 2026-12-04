using System.Net.Mime;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Represents a snapshotted part of a LLaMA request message.
/// </summary>
internal abstract record LlamaRequestPart;

/// <summary>
/// Contains an immutable snapshot of message text.
/// </summary>
/// <param name="Text">The snapshotted message text.</param>
internal sealed record LlamaTextPart(string Text) : LlamaRequestPart;

/// <summary>
/// Contains assistant reasoning retained for supported history replay.
/// </summary>
/// <param name="Text">The snapshotted assistant reasoning text.</param>
internal sealed record LlamaReasoningPart(string Text) : LlamaRequestPart;

/// <summary>
/// Contains decoded text attachment content and its display and media type metadata.
/// </summary>
/// <param name="Text">The decoded UTF-8 attachment text.</param>
/// <param name="Name">The optional attachment display name.</param>
/// <param name="MediaType">The attachment's original media type.</param>
internal sealed record LlamaTextAttachmentPart(string Text, string? Name, string MediaType) : LlamaRequestPart;

/// <summary>
/// Represents a typed image request part with an optional display name.
/// </summary>
/// <param name="Name">The optional image display name.</param>
internal abstract record LlamaImageRequestPart(string? Name) : LlamaRequestPart;

/// <summary>
/// References a decoded image whose lifetime is owned by the enclosing PDF prompt.
/// </summary>
/// <param name="Image">The decoded page image owned by the enclosing PDF prompt.</param>
/// <param name="ImageName">The display name identifying the rendered page image.</param>
internal sealed record LlamaRenderedImagePart(ILlamaImage Image, string? ImageName) : LlamaImageRequestPart(ImageName);

/// <summary>
/// Contains an owned copy of encoded image data and its media type.
/// </summary>
internal sealed record LlamaImagePart : LlamaImageRequestPart
{
    private readonly byte[] data;

    /// <summary>
    /// Copies encoded image data and records its optional name and media type.
    /// </summary>
    internal LlamaImagePart(ReadOnlySpan<byte> data, string? name, string mediaType) : base(name)
        => (this.data, this.MediaType) = (data.ToArray(), mediaType);

    /// <summary>
    /// Gets the snapshotted encoded image bytes.
    /// </summary>
    public ReadOnlyMemory<byte> Data => this.data;

    /// <summary>
    /// Gets the encoded image's media type.
    /// </summary>
    public string MediaType { get; }
}

/// <summary>
/// Contains snapshotted PDF data, its optional name, and the selected pages.
/// </summary>
internal sealed record LlamaPdfPart : LlamaRequestPart
{
    private readonly byte[] data;

    /// <summary>
    /// Copies PDF data and records the optional attachment name and page selection.
    /// </summary>
    internal LlamaPdfPart(ReadOnlySpan<byte> data, string? name, IReadOnlyList<int>? pages)
        => (this.data, this.Name, this.Pages) = (data.ToArray(), name, pages);

    /// <summary>
    /// Gets the snapshotted encoded PDF bytes.
    /// </summary>
    public ReadOnlyMemory<byte> Data => this.data;

    /// <summary>
    /// Gets the optional PDF attachment name.
    /// </summary>
    public string? Name { get; }

    /// <summary>
    /// Gets selected one-based page numbers in document order, or null to process all pages.
    /// </summary>
    public IReadOnlyList<int>? Pages { get; }
}

/// <summary>
/// Ordered, immutable content and optional raw framing for history replay.
/// </summary>
/// <param name="Role">The message's chat role.</param>
/// <param name="Parts">The ordered, snapshotted content parts.</param>
/// <param name="RawResponse">Optional raw assistant framing retained for eligible history replay.</param>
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

    /// <summary>
    /// Initializes a request from snapshotted messages, options, input limits, and tool declarations.
    /// </summary>
    private LlamaRequest(IModelInfo modelInfo, LLamaInputOptions inputOptions, IReadOnlyList<LlamaRequestMessage> messages, ChatOptions? options, LlamaToolProtocol? tools)
    {
        this.ModelInfo = modelInfo;
        this.InputOptions = inputOptions;
        this.Messages = messages;
        this.options = options;
        this.Tools = tools;
        this.StopSequences = Array.AsReadOnly(options?.StopSequences?.ToArray() ?? []);
    }

    /// <summary>
    /// Gets the ordered, snapshotted messages to render for generation.
    /// </summary>
    public IReadOnlyList<LlamaRequestMessage> Messages { get; }

    /// <summary>
    /// Gets the model information used to validate and prepare the request.
    /// </summary>
    public IModelInfo ModelInfo { get; }

    /// <summary>
    /// Gets attachment processing modes and limits for the request.
    /// </summary>
    public LLamaInputOptions InputOptions { get; }

    /// <summary>
    /// Gets whether any message contains a typed image part.
    /// </summary>
    public bool HasImages => this.Messages.Any(message => message.Parts.Any(part => part is LlamaImageRequestPart));

    /// <summary>
    /// Gets whether any message contains a PDF attachment.
    /// </summary>
    public bool HasPdfs => this.Messages.Any(message => message.Parts.Any(part => part is LlamaPdfPart));

    /// <summary>
    /// Gets optional instructions from the snapshotted chat options.
    /// </summary>
    public string? Instructions => this.options?.Instructions;

    /// <summary>
    /// Gets the requested maximum number of output tokens, if specified.
    /// </summary>
    public int? MaxOutputTokens => this.options?.MaxOutputTokens;

    /// <summary>
    /// Gets the snapshotted sequences that stop generation when matched.
    /// </summary>
    public IReadOnlyList<string> StopSequences { get; }

    /// <summary>
    /// Gets the selected tool protocol and snapshotted function declarations, if enabled.
    /// </summary>
    internal LlamaToolProtocol? Tools { get; }

    /// <summary>
    /// Gets the configured PDF mode, resolving automatic mode from verified vision support.
    /// </summary>
    internal PdfMode EffectivePdfMode => this.InputOptions.PdfMode == PdfMode.Auto
        ? (LlamaModelCapabilities.GetReport(this.ModelInfo).Image is { IsSupported: true, Verification: LLamaVerificationStatus.Verified }
            ? PdfMode.TextAndImages
            : PdfMode.TextOnly)
        : this.InputOptions.PdfMode;

    /// <summary>
    /// Validates and snapshots messages, attachments, chat options, and correlated tool history before generation.
    /// </summary>
    internal static LlamaRequest Create(IModelInfo modelInfo, IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();
        ChatOptions? snapshotOptions = options?.Clone();
        LlamaConverter.ValidateOptions(modelInfo, snapshotOptions);
        LlamaToolProtocol? tools = LlamaToolProtocol.Create(modelInfo, snapshotOptions);

        // Drop every caller-owned function once declarations have been snapshotted.
        if (snapshotOptions is not null)
        {
            snapshotOptions.Tools = null;
        }

        LLamaInputOptions input = modelInfo.Properties?.GetValueOrDefault("llama.input_options") as LLamaInputOptions ?? new LLamaInputOptions();
        long byteLimit = input.MaxAttachmentBytes;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.MaxImages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.MaxImagePixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.MaxPdfPages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.PdfRenderDpi);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(input.PdfMaxEdgePixels);
        if (!Enum.IsDefined(input.PdfMode))
        {
            throw new ArgumentOutOfRangeException(nameof(input.PdfMode));
        }

        long attachmentBytes = 0;
        int imageCount = 0;
        List<LlamaRequestMessage> snapshot = [];
        Dictionary<string, string> pendingCalls = new(StringComparer.Ordinal);
        HashSet<string> callIds = new(StringComparer.Ordinal);
        bool hasToolHistory = false;
        bool conversationStarted = false;
        foreach (ChatMessage message in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(message);
            ChatRole role = message.Role;
            if (role != ChatRole.System && role != ChatRole.Assistant && role != ChatRole.User &&
                !(role == ChatRole.Tool && tools is not null))
            {
                throw new NotSupportedException($"LLaMA chat does not support the {role} role.");
            }

            if (role != ChatRole.Tool && pendingCalls.Count > 0)
            {
                throw new ArgumentException($"Missing function results for call IDs: {string.Join(", ", pendingCalls.Keys)}.", nameof(messages));
            }

            if (role == ChatRole.System && conversationStarted)
            {
                throw new ArgumentException("System messages must precede conversational messages.", nameof(messages));
            }

            conversationStarted |= role != ChatRole.System;

            List<LlamaRequestPart> parts = [];
            foreach (AIContent content in message.Contents)
            {
                SnapshotContent(content);
            }

            if (role == ChatRole.Tool && !parts.Any(p => p is LlamaFunctionResultPart))
            {
                throw new ArgumentException("Tool messages must contain correlated FunctionResultContent.", nameof(messages));
            }

            string? raw = message.RawRepresentation as string ??
                          (message.AdditionalProperties?.GetValueOrDefault(LlamaConverter.RawResponseProperty) as string);
            snapshot.Add(new LlamaRequestMessage(role, parts.AsReadOnly(), raw));

            void SnapshotContent(AIContent content)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentNullException.ThrowIfNull(content);
                switch (content)
                {
                    case FunctionCallContent call when role == ChatRole.Assistant && tools is not null:
                        hasToolHistory = true;
                        if (string.IsNullOrWhiteSpace(call.CallId) || string.IsNullOrWhiteSpace(call.Name) || !callIds.Add(call.CallId))
                        {
                            throw new ArgumentException($"Historical function calls require unique, nonblank IDs and names: '{call.CallId}'.", nameof(messages));
                        }

                        JsonElement arguments = JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, object?>());
                        LlamaToolProtocol.RejectDuplicateKeys(arguments);
                        parts.Add(new LlamaFunctionCallPart(call.CallId, call.Name, arguments));
                        pendingCalls.Add(call.CallId, call.Name);
                        break;
                    case FunctionResultContent result when role == ChatRole.Tool && tools is not null:
                        hasToolHistory = true;
                        if (!pendingCalls.Remove(result.CallId, out string? functionName))
                        {
                            throw new ArgumentException($"Function result '{result.CallId}' has no pending prior call (or was already supplied).", nameof(messages));
                        }

                        if (result.Result is AIContent item)
                        {
                            parts.Add(new LlamaFunctionResultPart(result.CallId, functionName, null, result.Exception is not null));
                            SnapshotResultContent(item);
                        }
                        else if (result.Result is IEnumerable<AIContent> items)
                        {
                            parts.Add(new LlamaFunctionResultPart(result.CallId, functionName, null, result.Exception is not null));
                            foreach (AIContent itemContent in items)
                            {
                                SnapshotResultContent(itemContent);
                            }
                        }
                        else
                        {
                            JsonElement value = result.Result is JsonDocument document ? document.RootElement.Clone() :
                                result.Result is JsonElement { ValueKind: not JsonValueKind.Undefined } json ? json.Clone() :
                                JsonSerializer.SerializeToElement(result.Result is JsonElement ? null : result.Result);
                            parts.Add(new LlamaFunctionResultPart(result.CallId, functionName, value, result.Exception is not null));
                        }

                        break;
                    case TextContent text:
                        parts.Add(new LlamaTextPart(text.Text));
                        break;
                    case TextReasoningContent reasoning when role == ChatRole.Assistant:
                        parts.Add(new LlamaReasoningPart(reasoning.Text));
                        break;
                    case DataContent data:
                        attachmentBytes = checked(attachmentBytes + data.Data.Length);
                        if (attachmentBytes > byteLimit)
                        {
                            throw new SimulacrumChatException(modelInfo,
                                $"Attachments exceed the configured MaxAttachmentBytes limit of {byteLimit} bytes at '{data.Name ?? "unnamed attachment"}'.", null, Provider.LLama);
                        }

                        string mime = new ContentType(data.MediaType).MediaType;
                        if (mime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
                        {
                            if (input.PdfMode == PdfMode.TextAndImages &&
                                LlamaModelCapabilities.GetReport(modelInfo).Image is not { IsSupported: true, Verification: LLamaVerificationStatus.Verified })
                            {
                                throw new NotSupportedException($"PDF attachment '{data.Name ?? "unnamed attachment"}' with PdfMode.TextAndImages requires a verified vision projector. Configure projectorPath or use PdfMode.TextOnly.");
                            }

                            parts.Add(new LlamaPdfPart(data.Data.Span, data.Name, SnapshotPdfPages(data, input.MaxPdfPages, cancellationToken)));
                        }
                        else if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        {
                            LLamaCapability image = LlamaModelCapabilities.GetReport(modelInfo).Image;
                            if (!image.IsSupported || image.Verification != LLamaVerificationStatus.Verified)
                            {
                                throw new NotSupportedException($"Image attachment '{data.Name ?? "unnamed attachment"}' requires a verified vision projector. Configure projectorPath and enable vision when creating the LLaMA client.");
                            }

                            if (++imageCount > input.MaxImages)
                            {
                                throw new SimulacrumChatException(modelInfo, $"Images exceed the configured MaxImages limit of {input.MaxImages} at '{data.Name ?? "unnamed attachment"}'.", null, Provider.LLama);
                            }

                            parts.Add(new LlamaImagePart(data.Data.Span, data.Name, data.MediaType));
                        }
                        else
                        {
                            parts.Add(SnapshotTextAttachment(modelInfo, data));
                        }

                        break;
                    default:
                        throw new NotSupportedException($"LLaMA chat does not support {content.GetType().Name} in a {role} message.");
                }
            }

            void SnapshotResultContent(AIContent content)
            {
                if (content is not (TextContent or DataContent))
                {
                    throw new NotSupportedException($"Function results do not support nested {content?.GetType().Name ?? "null"} content. Use TextContent or DataContent.");
                }

                SnapshotContent(content);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (pendingCalls.Count > 0)
        {
            throw new ArgumentException($"Missing function results for call IDs: {string.Join(", ", pendingCalls.Keys)}.", nameof(messages));
        }

        if (snapshot.Count == 0 || (snapshot[^1].Role != ChatRole.User && snapshot[^1].Role != ChatRole.Tool))
        {
            throw new ArgumentException("Chat history must end with a user message or correlated function results.", nameof(messages));
        }

        if (tools is { Profile.SupportsMultiple: false } && snapshot.Any(m => m.Parts.OfType<LlamaFunctionCallPart>().Count() > 1))
        {
            throw new NotSupportedException($"The {tools.Profile.Id} template supports one historical function call per turn.");
        }

        if (tools is not null && (tools.Functions.Count > 0 || tools.Required || hasToolHistory))
        {
            tools.Compile();
        }
        else
        {
            tools = null;
        }

        return new LlamaRequest(modelInfo, input, snapshot.AsReadOnly(), snapshotOptions, tools);
    }

    /// <summary>
    /// Creates independent backend options containing non-invocable function declarations and any compiled grammar.
    /// </summary>
    internal ChatOptions? CreateBackendOptions()
    {
        ChatOptions? copy = this.options?.Clone();
        if (this.Tools is not null)
        {
            copy ??= new ChatOptions();

            // Backend options carry independent, non-invocable declarations only.
            copy.Tools = this.Tools.Functions.Select(f => (AITool)AIFunctionFactory.CreateDeclaration(f.Name, f.Description, f.Schema)).ToList();
            copy.AdditionalProperties ??= new AdditionalPropertiesDictionary();
            if (this.Tools.Grammar.Length > 0)
            {
                copy.AdditionalProperties[LlamaToolProtocol.GrammarKey] = this.Tools.Grammar;
            }
            else
            {
                copy.AdditionalProperties.Remove(LlamaToolProtocol.GrammarKey);
            }
        }
        else
        {
            copy?.AdditionalProperties?.Remove(LlamaToolProtocol.GrammarKey);
        }

        return copy;
    }

    /// <summary>
    /// Creates a request with replacement messages while retaining the model, input options, and tool protocol.
    /// </summary>
    internal LlamaRequest WithMessages(IReadOnlyList<LlamaRequestMessage> messages)
        => new(this.ModelInfo, this.InputOptions, messages, this.options, this.Tools);

    /// <summary>
    /// Snapshots an optional PDF page selection, requiring positive, unique pages in document order within the limit.
    /// </summary>
    private static IReadOnlyList<int>? SnapshotPdfPages(DataContent data, int limit, CancellationToken cancellationToken)
    {
        if (data.AdditionalProperties?.TryGetValue("llama.pdf.pages", out object? value) != true)
        {
            return null;
        }

        IEnumerable<int> selection = value switch
        {
            IEnumerable<int> pages => pages,
            JsonElement { ValueKind: JsonValueKind.Array } json => json.EnumerateArray().Select(page =>
                page.ValueKind == JsonValueKind.Number && page.TryGetInt32(out int number)
                    ? number
                    : throw new ArgumentException("llama.pdf.pages must contain integer page numbers.")),
            _ => throw new ArgumentException("llama.pdf.pages must be a sequence of unique, one-based integer page numbers in document order.")
        };
        List<int> snapshot = [];
        foreach (int page in selection)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (page <= (snapshot.Count == 0 ? 0 : snapshot[^1]))
            {
                throw new ArgumentException("llama.pdf.pages must contain unique, positive page numbers in document order.");
            }

            if (snapshot.Count == limit)
            {
                throw new ArgumentException($"llama.pdf.pages exceeds MaxPdfPages ({limit}).");
            }

            snapshot.Add(page);
        }

        if (snapshot.Count == 0)
        {
            throw new ArgumentException("llama.pdf.pages must select at least one page.");
        }

        return snapshot.AsReadOnly();
    }

    /// <summary>
    /// Decodes a supported UTF-8 text attachment after validating its media type and declared charset.
    /// </summary>
    private static LlamaTextAttachmentPart SnapshotTextAttachment(IModelInfo modelInfo, DataContent data)
    {
        ContentType mediaType = new(data.MediaType);
        string mime = mediaType.MediaType;
        if (!mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) &&
            !mime.Equals("application/json", StringComparison.OrdinalIgnoreCase) &&
            !mime.Equals("application/xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"LLaMA chat does not support attachment '{data.Name ?? "unnamed attachment"}' with media type '{data.MediaType}'. Supported text attachments: text/*, application/json, application/xml (UTF-8).");
        }

        if (!string.IsNullOrEmpty(mediaType.CharSet) &&
            !mediaType.CharSet.Equals("utf-8", StringComparison.OrdinalIgnoreCase) &&
            !mediaType.CharSet.Equals("utf8", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"Attachment '{data.Name ?? "unnamed attachment"}' specifies charset '{mediaType.CharSet}'; LLaMA text attachments must use UTF-8.");
        }

        ReadOnlySpan<byte> bytes = data.Data.Span;
        if (bytes.StartsWith("\ufeff"u8))
        {
            bytes = bytes[3..];
        }

        try
        {
            return new LlamaTextAttachmentPart(StrictUtf8.GetString(bytes), data.Name, data.MediaType);
        }
        catch (DecoderFallbackException exception)
        {
            throw new SimulacrumChatException(modelInfo,
                $"Attachment '{data.Name ?? "unnamed attachment"}' ({data.MediaType}) contains invalid UTF-8.", exception, Provider.LLama);
        }
    }
}