using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Streams stable native text prefixes; complete protocol validation alone publishes calls.
/// </summary>
internal sealed class LLamaToolResponseParser
{
    private readonly Action<AIContent> emit;
    private readonly IModelInfo model;
    private readonly string prefix;
    private readonly StringBuilder reasoning = new();
    private readonly string responseId;
    private readonly StringBuilder text = new();
    private readonly LLamaNativeTextParser? textParser;
    private readonly LLamaToolProtocol tools;

    /// <summary>
    /// Initializes streaming tool response parsing with the selected protocol and a content callback.
    /// </summary>
    internal LLamaToolResponseParser(LLamaToolProtocol tools, IModelInfo model, string responseId, string prefix, Action<AIContent> emit)
    {
        (this.tools, this.model, this.responseId, this.prefix, this.emit) = (tools, model, responseId, prefix, emit);
        if (tools.Profile.IsNative)
        {
            this.textParser = new LLamaNativeTextParser(tools.Profile, prefix, content =>
            {
                this.emit(content);
                if (content is TextContent answer)
                {
                    this.text.Append(answer.Text);
                }
                else if (content is TextReasoningContent thought)
                {
                    this.reasoning.Append(thought.Text);
                }
            });
        }
    }

    /// <summary>
    /// Feeds a generated delta to the native text parser when the selected protocol supports incremental text.
    /// </summary>
    internal void Append(string delta) => this.textParser?.Append(delta);

    /// <summary>
    /// Validates the complete response and publishes remaining text and calls after checking emitted prefixes.
    /// </summary>
    internal ChatMessage Complete(string raw)
    {
        // This is the same parser and schema validation used by GetResponseAsync.
        // Even a valid first call remains private if a subsequent call is invalid.
        ChatMessage message = this.tools.Parse(raw, this.model, this.responseId, this.prefix);
        string answer = string.Concat(message.Contents.OfType<TextContent>().Select(c => c.Text));
        string thought = string.Concat(message.Contents.OfType<TextReasoningContent>().Select(c => c.Text));
        if (!answer.StartsWith(this.text.ToString(), StringComparison.Ordinal) ||
            !thought.StartsWith(this.reasoning.ToString(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Incremental native text differs from the validated response.");
        }

        int answerSkip = this.text.Length;
        int thoughtSkip = this.reasoning.Length;
        foreach (AIContent content in message.Contents)
        {
            if (content is TextContent value)
            {
                this.PublishRemainder(value.Text, ref answerSkip, false);
            }
            else if (content is TextReasoningContent valueReasoning)
            {
                this.PublishRemainder(valueReasoning.Text, ref thoughtSkip, true);
            }
            else
            {
                this.emit(content);
            }
        }

        return message;
    }

    /// <summary>
    /// Publishes a text or reasoning suffix after skipping characters already emitted during streaming.
    /// </summary>
    private void PublishRemainder(string value, ref int skip, bool isReasoning)
    {
        int consumed = Math.Min(skip, value.Length);
        skip -= consumed;
        if (consumed < value.Length || value.Length == 0)
        {
            this.emit(isReasoning ? new TextReasoningContent(value[consumed..]) : new TextContent(value[consumed..]));
        }
    }
}

/// <summary>
/// Recognizes framing without interpreting executable payloads. Pending marker prefixes,
/// headers, trailing whitespace and JSON-looking Llama output wait for complete validation.
/// </summary>
internal sealed class LLamaNativeTextParser
{
    private static readonly string[] NativeEnds = ["<|im_end|>", "<|eot_id|>", "<|eom_id|>", "<|end_of_text|>"];
    private static readonly string[] QwenTextMarkers = ["<tool_call>", "<function=", .. NativeEnds];
    private static readonly string[] ReasoningMarkers = ["</think>", "<tool_call>", "<function=", .. NativeEnds];
    private static readonly string[] HarmonyEnds = ["<|end|>", "<|return|>", "<|call|>", "<|im_end|>", "<|fim_suffix|>", "<|ghissue|>", "<|start|>", "<|im_start|>"];
    private readonly Action<AIContent> emit;
    private readonly string prefix;
    private readonly LLamaToolProfile profile;
    private string blankReasoning = string.Empty;
    private bool invalidTerminal;
    private bool leading = true;
    private string pending = string.Empty;
    private bool reasoning;
    private bool reasoningStarted;
    private State state;
    private string whitespace = string.Empty;

    /// <summary>
    /// Initializes native framing recognition with the profile, assistant prefix, and content callback.
    /// </summary>
    internal LLamaNativeTextParser(LLamaToolProfile profile, string prefix, Action<AIContent> emit)
    {
        (this.profile, this.prefix, this.emit) = (profile, prefix, emit);
        this.state = profile.Id == "gpt-oss-harmony" ? State.HarmonyStart : State.Start;
        if (prefix.StartsWith("<|im_start|>assistant\n", StringComparison.Ordinal))
        {
            this.pending = prefix["<|im_start|>assistant\n".Length..];
        }
    }

    /// <summary>
    /// Processes a generated delta, emitting stable text and reasoning while withholding possible tool payloads.
    /// </summary>
    internal void Append(string delta)
    {
        if (this.state == State.Buffered)
        {
            return;
        }

        if (this.state == State.Done)
        {
            if (!string.IsNullOrWhiteSpace(delta))
            {
                this.invalidTerminal = true;
            }

            return;
        }

        this.pending += delta;
        while (this.pending.Length > 0)
        {
            switch (this.state)
            {
                case State.Start:
                    this.pending = this.pending.TrimStart('\r', '\n');
                    if (this.pending.Length == 0)
                    {
                        return;
                    }

                    if (this.Consume("<|python_tag|>"))
                    {
                        continue;
                    }

                    if (this.Consume("<think>"))
                    {
                        this.state = State.Reasoning;
                        this.reasoning = true;
                        continue;
                    }

                    if (IsPrefix(this.pending, ["<think>", "<|python_tag|>"]))
                    {
                        return;
                    }

                    // Llama's unframed JSON can be either a call or an ordinary JSON answer.
                    if (this.profile.Id == "llama3-json")
                    {
                        if (string.IsNullOrWhiteSpace(this.pending))
                        {
                            return;
                        }

                        if (this.pending.TrimStart().StartsWith('{'))
                        {
                            this.Buffer();
                            return;
                        }
                    }

                    this.state = State.Text;
                    continue;
                case State.Reasoning:
                case State.Text:
                    string[] markers = this.state == State.Reasoning ? ReasoningMarkers :
                        this.profile.Id == "llama3-json" ? NativeEnds : QwenTextMarkers;
                    (int index, string? marker) = FindMarker(this.pending, markers);
                    if (index < 0)
                    {
                        int length = SafeLength(this.pending, markers);
                        this.EmitTrimmed(this.pending[..length]);
                        this.pending = this.pending[length..];
                        return;
                    }

                    this.EmitTrimmed(this.pending[..index]);
                    this.pending = this.pending[(index + marker!.Length)..];
                    if (marker == "</think>")
                    {
                        this.FlushWhitespace();
                        this.whitespace = this.blankReasoning = string.Empty;
                        this.leading = true;
                        this.reasoning = false;
                        this.state = this.profile.Id == "llama3-json" ? State.LlamaTextStart : State.Text;
                        continue;
                    }

                    if (marker is "<tool_call>" or "<function=")
                    {
                        if (!this.reasoning)
                        {
                            this.FlushWhitespace();
                        }

                        this.Buffer();
                        return;
                    }

                    this.Finish();
                    return;
                case State.LlamaTextStart:
                    if (string.IsNullOrWhiteSpace(this.pending))
                    {
                        return;
                    }

                    if (this.pending.TrimStart().StartsWith('{'))
                    {
                        this.Buffer();
                        return;
                    }

                    this.state = State.Text;
                    continue;
                case State.HarmonyStart:
                    if (IsPrefix(this.pending, ["<|start|>", "<|im_start|>"]))
                    {
                        return;
                    }

                    if (!this.pending.StartsWith("<|start|>", StringComparison.Ordinal) && !this.pending.StartsWith("<|im_start|>", StringComparison.Ordinal))
                    {
                        this.pending = this.prefix + this.pending;
                    }

                    this.state = State.HarmonyHeader;
                    continue;
                case State.HarmonyHeader:
                    (int separator, string? token) = FindMarker(this.pending, ["<|message|>", "<|im_sep|>"]);
                    if (separator < 0)
                    {
                        return;
                    }

                    string header = LLamaNativeToolParser.NormalizeHarmony(this.pending[..separator]);
                    if (!LLamaNativeToolParser.TryTextChannel(header, out this.reasoning))
                    {
                        this.Buffer();
                        return;
                    }

                    this.pending = this.pending[(separator + token!.Length)..];
                    this.state = State.HarmonyBody;
                    continue;
                case State.HarmonyBody:
                    (int end, string? terminator) = FindMarker(this.pending, HarmonyEnds);
                    if (end < 0)
                    {
                        int length = SafeLength(this.pending, HarmonyEnds);
                        this.Emit(this.pending[..length]);
                        this.pending = this.pending[length..];
                        return;
                    }

                    this.Emit(this.pending[..end]);
                    this.pending = this.pending[(end + terminator!.Length)..];
                    if (terminator is "<|end|>" or "<|im_end|>")
                    {
                        this.state = State.HarmonyHeader;
                        continue;
                    }

                    // A handoff without a function header and a new frame without an end
                    // are rejected by the complete parser, without exposing their markers.
                    if (terminator is not ("<|return|>" or "<|fim_suffix|>"))
                    {
                        this.Buffer();
                        return;
                    }

                    this.Finish();
                    return;
            }
        }
    }

    /// <summary>
    /// Rejects incomplete protocol markers and unexpected content following a terminal native frame.
    /// </summary>
    internal void ValidateTerminal()
    {
        if (this.invalidTerminal)
        {
            throw new JsonException("Unexpected content after a terminal native frame.");
        }

        if (this.state == State.Buffered)
        {
            return; // Complete payload parsing supplies the error, if any.
        }

        if (this.pending.Length > 1 && (IsPrefix(this.pending, QwenTextMarkers) || IsPrefix(this.pending, HarmonyEnds) ||
                                        IsPrefix(this.pending, ["<think>", "</think>", "<|python_tag|>"])))
        {
            throw new JsonException("Incomplete native protocol marker.");
        }
    }

    /// <summary>
    /// Determines whether pending text could be the beginning of a protocol marker.
    /// </summary>
    private static bool IsPrefix(string value, string[] markers) => markers.Any(m => m.StartsWith(value, StringComparison.Ordinal));

    /// <summary>
    /// Finds the earliest complete protocol marker in the supplied text.
    /// </summary>
    private static (int Index, string? Marker) FindMarker(string value, string[] markers)
    {
        int first = -1;
        string? found = null;
        foreach (string marker in markers)
        {
            int index = value.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0 && (first < 0 || index < first))
            {
                (first, found) = (index, marker);
            }
        }

        return (first, found);
    }

    /// <summary>
    /// Returns an emission length that preserves incomplete protocol markers and surrogate pairs.
    /// </summary>
    private static int SafeLength(string value, string[] markers)
    {
        int held = 0;
        foreach (string marker in markers)
        {
            for (int length = Math.Min(value.Length, marker.Length - 1); length > held; length--)
            {
                if (value.AsSpan(value.Length - length).SequenceEqual(marker.AsSpan(0, length)))
                {
                    held = length;
                    break;
                }
            }
        }

        int safe = value.Length - held;
        if (safe > 0 && char.IsHighSurrogate(value[safe - 1]))
        {
            safe--;
        }

        return safe;
    }

    /// <summary>
    /// Emits stable text while buffering trailing whitespace and suppressing entirely blank reasoning.
    /// </summary>
    private void EmitTrimmed(string value)
    {
        value = this.whitespace + value;
        if (this.leading)
        {
            value = value.TrimStart('\r', '\n');
        }

        string trimmed = this.reasoning ? value.TrimEnd('\r', '\n') : value.TrimEnd();
        this.whitespace = value[trimmed.Length..];
        if (trimmed.Length > 0)
        {
            this.leading = false;
        }

        if (this.reasoning && !this.reasoningStarted)
        {
            this.blankReasoning += trimmed;
            if (string.IsNullOrWhiteSpace(this.blankReasoning))
            {
                return;
            }

            trimmed = this.blankReasoning;
            this.blankReasoning = string.Empty;
            this.reasoningStarted = true;
        }

        this.Emit(trimmed);
    }

    /// <summary>
    /// Emits buffered section whitespace after removing trailing line-break separators.
    /// </summary>
    private void FlushWhitespace()
    {
        // At a Qwen section boundary only CR/LF separators are removed. At EOF
        // the complete parser decides whether the remaining whitespace is public.
        if (!this.reasoning || this.reasoningStarted)
        {
            this.Emit(this.whitespace.TrimEnd('\r', '\n'));
        }

        this.whitespace = string.Empty;
    }

    /// <summary>
    /// Emits a nonempty value as answer or reasoning content for the current channel.
    /// </summary>
    private void Emit(string value)
    {
        if (value.Length > 0)
        {
            this.emit(this.reasoning ? new TextReasoningContent(value) : new TextContent(value));
        }
    }

    /// <summary>
    /// Stops incremental emission so the complete response parser can validate the remaining payload.
    /// </summary>
    private void Buffer()
    {
        this.state = State.Buffered;
        this.pending = string.Empty;
    }

    /// <summary>
    /// Records trailing content and transitions the parser to its completed state.
    /// </summary>
    private void Finish()
    {
        this.invalidTerminal |= !string.IsNullOrWhiteSpace(this.pending);
        this.pending = string.Empty;
        this.state = State.Done;
    }

    /// <summary>
    /// Consumes a complete marker at the beginning of the pending text.
    /// </summary>
    private bool Consume(string marker)
    {
        if (!this.pending.StartsWith(marker, StringComparison.Ordinal))
        {
            return false;
        }

        this.pending = this.pending[marker.Length..];
        return true;
    }

    /// <summary>
    /// Identifies native text, reasoning, Harmony framing, validation buffering, and completion states.
    /// </summary>
    private enum State
    {
        Start,
        Reasoning,
        LlamaTextStart,
        Text,
        HarmonyStart,
        HarmonyHeader,
        HarmonyBody,
        Buffered,
        Done
    }
}