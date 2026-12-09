using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Parses answer and reasoning sections, emitting deltas while buffering incomplete framing and whitespace.
/// </summary>
internal sealed class LLamaResponseParser
{
    private const string AssistantStart = "<|start|>assistant";
    private const string Channel = "<|channel|>";
    private const string Message = "<|message|>";
    private static readonly string[] GptTerminators = ["<|end|>", "<|start|>", "<|return|>"];
    private readonly string assistantPrefix;
    private readonly Action<AIContent> emit;
    private readonly Action<bool>? onSectionCompleted;
    private string blankReasoning = string.Empty;
    private bool bodyStarted;
    private bool hasReasoning;
    private bool hasText;
    private string lineBreaks = string.Empty;
    private Mode mode;
    private string pending = string.Empty;
    private bool reasoning;

    /// <summary>
    /// Initializes an incremental response parser using the model's architecture, assistant prefix, and content callbacks.
    /// </summary>
    public LLamaResponseParser(IModelInfo modelInfo, string assistantPrefix, Action<AIContent> emit, Action<bool>? onSectionCompleted = null)
    {
        this.assistantPrefix = assistantPrefix;
        this.emit = emit;
        this.onSectionCompleted = onSectionCompleted;
        string architecture = LLamaConverter.GetArchitecture(modelInfo);
        this.mode = LLamaConverter.UsesThinkTags(architecture)
            ? Mode.ThinkStart
            : architecture.Equals("gpt-oss", StringComparison.OrdinalIgnoreCase)
                ? Mode.GptStart
                : Mode.Plain;
    }

    /// <summary>
    /// Appends generated text and emits complete content while retaining incomplete framing markers.
    /// </summary>
    public void Append(string text)
    {
        this.pending += text;
        this.Process(complete: false);
    }

    /// <summary>
    /// Finishes parsing buffered text and ensures the response contains an answer text entry.
    /// </summary>
    public void Complete()
    {
        this.Process(complete: true);
        if (!this.hasText)
        {
            this.emit(new TextContent(string.Empty));
        }
    }

    /// <summary>
    /// Returns the text length that can be emitted without exposing a possible incomplete framing marker.
    /// </summary>
    private static int SafeLength(string text, IReadOnlyList<string> markers, StringComparison comparison)
    {
        int held = 0;
        foreach (string marker in markers)
        {
            for (int length = Math.Min(text.Length, marker.Length - 1); length > held; length--)
            {
                if (text.AsSpan(text.Length - length).Equals(marker.AsSpan(0, length), comparison))
                {
                    held = length;
                    break;
                }
            }
        }

        return text.Length - held;
    }

    /// <summary>
    /// Processes pending text through the plain, reasoning-tag, or Harmony framing states.
    /// </summary>
    private void Process(bool complete)
    {
        while (true)
        {
            switch (this.mode)
            {
                case Mode.Plain:
                    this.EmitBody(this.pending);
                    this.pending = string.Empty;
                    if (complete)
                    {
                        this.onSectionCompleted?.Invoke(false);
                    }

                    return;
                case Mode.ThinkStart:
                    this.pending = this.pending.TrimStart('\r', '\n');
                    if (this.pending.Length == 0)
                    {
                        return;
                    }

                    if (this.pending.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
                    {
                        this.pending = this.pending[7..];
                        this.mode = Mode.ThinkReasoning;
                    }
                    else if (!complete && "<think>".StartsWith(this.pending, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    else
                    {
                        this.mode = this.assistantPrefix.TrimEnd().EndsWith("<think>", StringComparison.OrdinalIgnoreCase)
                            ? Mode.ThinkReasoning
                            : Mode.ThinkText;
                    }

                    this.reasoning = this.mode == Mode.ThinkReasoning;
                    continue;
                case Mode.ThinkReasoning:
                    int end = this.pending.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
                    if (end >= 0)
                    {
                        this.EmitThinkText(this.pending[..end], final: true);
                        this.onSectionCompleted?.Invoke(true);
                        this.pending = this.pending[(end + 8)..];
                        this.ResetBody();
                        this.reasoning = false;
                        this.mode = Mode.ThinkText;
                        continue;
                    }

                    int thinkLength = complete ? this.pending.Length : SafeLength(this.pending, ["</think>"], StringComparison.OrdinalIgnoreCase);
                    this.EmitThinkText(this.pending[..thinkLength], final: complete);
                    this.pending = this.pending[thinkLength..];
                    if (complete)
                    {
                        this.onSectionCompleted?.Invoke(true);
                    }

                    return;
                case Mode.ThinkText:
                    this.EmitThinkText(this.pending, final: complete);
                    this.pending = string.Empty;
                    if (complete)
                    {
                        this.onSectionCompleted?.Invoke(false);
                    }

                    return;
                case Mode.GptStart:
                    if (this.pending.Length == 0)
                    {
                        return;
                    }

                    if (this.pending.StartsWith(AssistantStart, StringComparison.Ordinal))
                    {
                        this.mode = Mode.GptHeader;
                    }
                    else if (!complete && new[] { AssistantStart, Channel, Message }.Any(m => m.StartsWith(this.pending, StringComparison.Ordinal)))
                    {
                        return;
                    }
                    else
                    {
                        int start = this.assistantPrefix.LastIndexOf(AssistantStart, StringComparison.Ordinal);
                        if (start >= 0)
                        {
                            this.pending = this.assistantPrefix[start..] + this.pending;
                        }
                        else if (this.pending.StartsWith(Channel, StringComparison.Ordinal) || this.pending.StartsWith(Message, StringComparison.Ordinal))
                        {
                            this.pending = AssistantStart + this.pending;
                        }
                        else
                        {
                            this.mode = Mode.Plain;
                            continue;
                        }

                        this.mode = Mode.GptHeader;
                    }

                    continue;
                case Mode.GptHeader:
                    if (!this.pending.StartsWith(AssistantStart, StringComparison.Ordinal))
                    {
                        if (AssistantStart.StartsWith(this.pending, StringComparison.Ordinal))
                        {
                            if (complete)
                            {
                                this.pending = string.Empty;
                            }

                            return;
                        }

                        this.reasoning = false;
                        this.mode = Mode.Plain;
                        continue;
                    }

                    int message = this.pending.IndexOf(Message, AssistantStart.Length, StringComparison.Ordinal);
                    if (message < 0)
                    {
                        if (complete)
                        {
                            this.pending = string.Empty; // Truncated channel header.
                        }

                        return;
                    }

                    string header = this.pending[AssistantStart.Length..message];
                    string channel = header.StartsWith(Channel, StringComparison.Ordinal) ? header[Channel.Length..] : header;
                    if (channel is not ("" or "analysis" or "final"))
                    {
                        this.reasoning = false;
                        this.mode = Mode.Plain;
                        continue;
                    }

                    this.ResetBody();
                    this.reasoning = channel == "analysis";
                    this.pending = this.pending[(message + Message.Length)..];
                    this.mode = Mode.GptBody;
                    continue;
                case Mode.GptBody:
                    int markerIndex = -1;
                    string? marker = null;
                    foreach (string terminator in GptTerminators)
                    {
                        int index = this.pending.IndexOf(terminator, StringComparison.Ordinal);
                        if (index >= 0 && (markerIndex < 0 || index < markerIndex))
                        {
                            markerIndex = index;
                            marker = terminator;
                        }
                    }

                    if (markerIndex >= 0)
                    {
                        this.EmitBody(this.pending[..markerIndex]);
                        this.onSectionCompleted?.Invoke(this.reasoning);
                        this.pending = this.pending[(markerIndex + (marker == "<|start|>" ? 0 : marker!.Length))..];
                        this.mode = marker == "<|start|>" ? Mode.GptHeader : Mode.GptBetween;
                        continue;
                    }

                    int gptLength = complete ? this.pending.Length : SafeLength(this.pending, GptTerminators, StringComparison.Ordinal);
                    this.EmitBody(this.pending[..gptLength]);
                    this.pending = this.pending[gptLength..];
                    if (complete)
                    {
                        this.onSectionCompleted?.Invoke(this.reasoning);
                    }

                    return;
                case Mode.GptBetween:
                    int next = this.pending.IndexOf("<|start|>", StringComparison.Ordinal);
                    if (next >= 0)
                    {
                        this.pending = this.pending[next..];
                        this.mode = Mode.GptHeader;
                        continue;
                    }

                    this.pending = complete ? string.Empty : this.pending[SafeLength(this.pending, ["<|start|>"], StringComparison.Ordinal)..];
                    return;
            }
        }
    }

    /// <summary>
    /// Emits reasoning-tag section text while trimming boundary line breaks and buffering trailing line breaks.
    /// </summary>
    private void EmitThinkText(string text, bool final)
    {
        string value = this.lineBreaks + text;
        if (!this.bodyStarted)
        {
            value = value.TrimStart('\r', '\n');
        }

        string trimmed = value.TrimEnd('\r', '\n');
        this.lineBreaks = final ? string.Empty : value[trimmed.Length..];
        if (trimmed.Length > 0)
        {
            this.bodyStarted = true;
        }

        this.EmitBody(trimmed);
    }

    /// <summary>
    /// Emits answer or reasoning content, omitting reasoning sections that remain entirely whitespace.
    /// </summary>
    private void EmitBody(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (this.reasoning)
        {
            // Entirely blank reasoning sections are omitted in both response modes.
            if (!this.hasReasoning)
            {
                this.blankReasoning += text;
                if (string.IsNullOrWhiteSpace(this.blankReasoning))
                {
                    return;
                }

                text = this.blankReasoning;
                this.blankReasoning = string.Empty;
                this.hasReasoning = true;
            }

            this.emit(new TextReasoningContent(text));
        }
        else
        {
            this.hasText = true;
            this.emit(new TextContent(text));
        }
    }

    /// <summary>
    /// Resets text and whitespace state at the start of a new response section.
    /// </summary>
    private void ResetBody()
    {
        this.bodyStarted = false;
        this.hasReasoning = false;
        this.lineBreaks = string.Empty;
        this.blankReasoning = string.Empty;
    }

    /// <summary>
    /// Identifies the current plain-text, reasoning-tag, or Harmony parsing state.
    /// </summary>
    private enum Mode
    {
        Plain,
        ThinkStart,
        ThinkReasoning,
        ThinkText,
        GptStart,
        GptHeader,
        GptBody,
        GptBetween
    }
}