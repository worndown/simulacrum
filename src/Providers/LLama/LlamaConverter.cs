using System.Text.RegularExpressions;
using System.Globalization;
using LLama;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Providers;

/// <summary>
/// Converts chat messages and options to LLamaSharp types and parses model responses into chat content.
/// </summary>
internal static class LlamaConverter
{
    // ToChatResponse preserves message properties but does not copy update.RawRepresentation.
    internal const string RawResponseProperty = "llama.raw_response";

    /// <summary>
    /// Matches GPT-OSS Harmony assistant messages and captures their optional channel and content.
    /// </summary>
    /// <remarks>
    /// Matches content across line breaks, including messages truncated before their closing marker,
    /// with a one-second timeout to bound matching time.
    /// </remarks>
    private static readonly Regex GptMessageRegex = new(
        @"<\|start\|>assistant(?:<\|channel\|>(?<channel>[^<]+))?<\|message\|>(?<content>.*?)(?=<\|end\|>|<\|start\|>|<\|return\|>|\z)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// Reads the model architecture from its properties.
    /// </summary>
    /// <param name="modelInfo">The model information to inspect.</param>
    /// <returns>The string value of the arch property, or an empty string if it is absent or not a string.</returns>
    internal static string GetArchitecture(IModelInfo modelInfo) =>
        modelInfo.Properties is not null && modelInfo.Properties.TryGetValue("arch", out object? value) && value is string architecture
            ? architecture : string.Empty;

    /// <summary>
    /// Converts text chat messages into a LLamaSharp history ending with a user message.
    /// </summary>
    /// <param name="modelInfo">The model information supplied with the request; currently unused by this conversion.</param>
    /// <param name="messages">The system, assistant, and user messages to convert.</param>
    /// <param name="options">Optional request settings whose instructions are prepended to the system messages.</param>
    /// <returns>A new history with instructions and leading system messages combined into one system message.</returns>
    /// <remarks>
    /// Enumerates the messages once without modifying them. A string raw representation takes precedence over
    /// message text to preserve model framing. Assistant reasoning content is accepted, but reasoning without
    /// a raw representation is omitted from the rendered history.
    /// </remarks>
    public static ChatHistory ToChatHistory(IModelInfo modelInfo, IEnumerable<ChatMessage> messages, ChatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(messages);
        List<string> systemMessages = [];
        if (!string.IsNullOrEmpty(options?.Instructions))
            systemMessages.Add(options.Instructions);

        ChatHistory history = new();
        foreach (ChatMessage message in messages)
        {
            ArgumentNullException.ThrowIfNull(message);
            AuthorRole role = ToAuthorRole(message.Role);
            foreach (AIContent content in message.Contents)
            {
                if (content is not TextContent && !(role == AuthorRole.Assistant && content is TextReasoningContent))
                    throw new NotSupportedException($"LLaMA text chat does not support {content.GetType().Name} in a {message.Role} message.");
            }

            // Preserve model framing on round trips; imported reasoning without
            // framing is omitted, as in the previous converter.
            string text = message.RawRepresentation as string ??
                (message.AdditionalProperties?.TryGetValue(RawResponseProperty, out object? raw) == true ? raw as string : null) ??
                message.Text;
            if (role == AuthorRole.System)
            {
                if (history.Messages.Count > 0)
                    throw new ArgumentException("System messages must precede conversational messages.", nameof(messages));
                systemMessages.Add(text);
            }
            else
            {
                history.AddMessage(role, text);
            }
        }

        if (history.Messages.Count == 0 || history.Messages[^1].AuthorRole != AuthorRole.User)
            throw new ArgumentException("Chat history must end with a user message.", nameof(messages));
        if (systemMessages.Count > 0)
            history.Messages.Insert(0, new ChatHistory.Message(AuthorRole.System, string.Join("\n\n", systemMessages)));
        return history;
    }

    /// <summary>
    /// Validates sampling values and rejects request features unsupported by the loaded text chat model.
    /// </summary>
    /// <param name="modelInfo">The loaded model whose identifier must match any requested model identifier.</param>
    /// <param name="options">The request options to validate, or <see langword="null"/> to use defaults.</param>
    public static void ValidateOptions(IModelInfo modelInfo, ChatOptions? options)
    {
        ValidateSamplingOptions(options);
        if (options is null)
            return;
        if (options.ModelId is not null && !string.Equals(options.ModelId, modelInfo.Id, StringComparison.Ordinal))
            throw new NotSupportedException("A loaded LLaMA chat client cannot switch models per request.");
        if (options.Tools is { Count: > 0 } || options.AllowMultipleToolCalls is not null ||
            (options.ToolMode is not null && options.ToolMode != ChatToolMode.Auto && options.ToolMode != ChatToolMode.None))
            throw new NotSupportedException("Tool calling is not supported by LLaMA text chat.");
        if (options.ResponseFormat is not null && options.ResponseFormat is not ChatResponseFormatText)
            throw new NotSupportedException("Structured output is not supported by LLaMA text chat.");
        if (options.Reasoning is not null)
            throw new NotSupportedException("Per-request reasoning controls are not supported by LLaMA text chat.");
        if (options.ConversationId is not null || options.ContinuationToken is not null || options.AllowBackgroundResponses == true)
            throw new NotSupportedException("LLaMA chat requires the complete history and does not support background responses.");
        if (options.RawRepresentationFactory is not null || options.AdditionalProperties is { Count: > 0 })
            throw new NotSupportedException("Raw or additional request options are not supported by LLaMA text chat.");
    }

    /// <summary>
    /// Validates output limits, sampling ranges, and stop sequences.
    /// </summary>
    /// <param name="options">The sampling options to validate, or <see langword="null"/> to skip validation.</param>
    /// <remarks>
    /// Output limits and top-k must be nonnegative. Temperature must be finite and nonnegative,
    /// top-p must be between zero and one, and frequency and presence penalties must be between -2 and 2.
    /// </remarks>
    private static void ValidateSamplingOptions(ChatOptions? options)
    {
        if (options is null)
            return;
        if (options.MaxOutputTokens is { } maximum)
            ArgumentOutOfRangeException.ThrowIfNegative(maximum, nameof(options.MaxOutputTokens));
        if (options.TopK is { } topK)
            ArgumentOutOfRangeException.ThrowIfNegative(topK, nameof(options.TopK));
        ValidateFloat(options.Temperature, 0, float.MaxValue, nameof(options.Temperature));
        ValidateFloat(options.TopP, 0, 1, nameof(options.TopP));
        ValidateFloat(options.FrequencyPenalty, -2, 2, nameof(options.FrequencyPenalty));
        ValidateFloat(options.PresencePenalty, -2, 2, nameof(options.PresencePenalty));
        if (options.StopSequences is not null && options.StopSequences.Any(string.IsNullOrEmpty))
            throw new ArgumentException("Stop sequences must not be null or empty.", nameof(options.StopSequences));
    }

    /// <summary>
    /// Ensures an optional floating-point value is finite and within an inclusive range.
    /// </summary>
    /// <param name="value">The value to validate, or <see langword="null"/> to skip validation.</param>
    /// <param name="minimum">The inclusive lower bound.</param>
    /// <param name="maximum">The inclusive upper bound.</param>
    /// <param name="name">The parameter name used when reporting an invalid value.</param>
    private static void ValidateFloat(float? value, float minimum, float maximum, string name)
    {
        if (value is { } number && (!float.IsFinite(number) || number < minimum || number > maximum))
            throw new ArgumentOutOfRangeException(name, value, $"Value must be finite and between {minimum} and {maximum}.");
    }

    /// <summary>
    /// Creates inference parameters using request options and sampling defaults from the model weights.
    /// </summary>
    /// <param name="weights">The model weights whose metadata supplies sampling defaults.</param>
    /// <param name="options">Optional request values that override the corresponding metadata defaults.</param>
    /// <returns>Inference parameters containing a newly created sampling pipeline, output limit, and stop sequences.</returns>
    /// <remarks>
    /// The caller is responsible for disposing the returned sampling pipeline or transferring its ownership to a backend.
    /// </remarks>
    public static InferenceParams ToInferenceParams(LLamaWeights weights, ChatOptions? options = null)
        => ToInferenceParams(weights.Metadata, options);

    /// <summary>
    /// Creates inference parameters using validated request options and model sampling metadata.
    /// </summary>
    /// <param name="metadata">The model metadata containing optional general.sampling values.</param>
    /// <param name="options">Optional request values that take precedence over the corresponding metadata values.</param>
    /// <returns>Inference parameters with a new sampling pipeline, a token limit of -1 when unspecified, and copied stop sequences.</returns>
    /// <remarks>
    /// Missing or invalid metadata falls back to temperature 0.75, top-p 0.9, top-k 40, min-p 0.1,
    /// and repeat penalty 1. Frequency and presence penalties default to zero. A supplied seed is converted
    /// to an unsigned 32-bit value without overflow checking. The caller owns the returned sampling pipeline.
    /// </remarks>
    internal static InferenceParams ToInferenceParams(IReadOnlyDictionary<string, string> metadata, ChatOptions? options = null)
    {
        ValidateSamplingOptions(options);
        DefaultSamplingPipeline pipeline = new()
        {
            Temperature = options?.Temperature ?? ReadFloat(metadata, "general.sampling.temp", 0.75f, 0, float.MaxValue),
            TopP = options?.TopP ?? ReadFloat(metadata, "general.sampling.top_p", 0.9f, 0, 1),
            TopK = options?.TopK ?? ReadTopK(metadata),
            MinP = ReadFloat(metadata, "general.sampling.min_p", 0.1f, 0, 1),
            FrequencyPenalty = options?.FrequencyPenalty ?? 0,
            PresencePenalty = options?.PresencePenalty ?? 0,
            RepeatPenalty = ReadFloat(metadata, "general.sampling.penalty_repeat", 1, float.Epsilon, float.MaxValue)
        };
        if (options?.Seed is { } seed)
            pipeline.Seed = unchecked((uint)seed); // Same conversion as LLamaSharp's chat adapter.
        return new InferenceParams
        {
            MaxTokens = options?.MaxOutputTokens ?? -1,
            AntiPrompts = options?.StopSequences?.ToArray() ?? [],
            SamplingPipeline = pipeline
        };
    }

    /// <summary>
    /// Reads a finite floating-point metadata value using invariant culture and an inclusive range.
    /// </summary>
    /// <param name="metadata">The metadata to inspect.</param>
    /// <param name="key">The key containing the value.</param>
    /// <param name="fallback">The value to use if the metadata is missing, invalid, or outside the range.</param>
    /// <param name="minimum">The inclusive lower bound.</param>
    /// <param name="maximum">The inclusive upper bound.</param>
    /// <returns>The parsed value if valid; otherwise, the fallback value.</returns>
    private static float ReadFloat(IReadOnlyDictionary<string, string> metadata, string key, float fallback, float minimum, float maximum)
        => metadata.TryGetValue(key, out string? value) &&
           float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) &&
           float.IsFinite(number) && number >= minimum && number <= maximum ? number : fallback;

    /// <summary>
    /// Reads a nonnegative top-k sampling value from model metadata using invariant culture.
    /// </summary>
    /// <param name="metadata">The metadata to inspect for general.sampling.top_k.</param>
    /// <returns>The parsed top-k value, or 40 if the metadata is missing, invalid, or negative.</returns>
    private static int ReadTopK(IReadOnlyDictionary<string, string> metadata)
        => metadata.TryGetValue("general.sampling.top_k", out string? value) &&
           int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number >= 0 ? number : 40;

    /// <summary>
    /// Maps a supported chat role to its LLamaSharp equivalent.
    /// </summary>
    /// <param name="role">The system, assistant, or user role to convert.</param>
    /// <returns>The corresponding LLamaSharp author role.</returns>
    /// <exception cref="NotSupportedException">The role is not system, assistant, or user.</exception>
    private static AuthorRole ToAuthorRole(ChatRole role)
    {
        if (role == ChatRole.System) return AuthorRole.System;
        if (role == ChatRole.Assistant) return AuthorRole.Assistant;
        if (role == ChatRole.User) return AuthorRole.User;
        throw new NotSupportedException($"LLaMA text chat does not support the {role} role.");
    }

    /// <summary>
    /// Converts generated text into an assistant message, separating model-specific reasoning and answer content.
    /// </summary>
    /// <param name="response">The decoded generated text.</param>
    /// <param name="modelInfo">The model information whose architecture selects the response parser.</param>
    /// <param name="assistantPrefix">The template's assistant prefix used to restore omitted reasoning or Harmony framing.</param>
    /// <returns>An assistant message containing parsed content and the restored raw text as its raw representation.</returns>
    /// <remarks>
    /// Qwen reasoning blocks and GPT-OSS analysis channels become reasoning content. Other architectures
    /// and unrecognized GPT-OSS channels remain plain text. Empty responses produce empty text without prompt framing.
    /// </remarks>
    public static ChatMessage ResponseToChatMessage(string response, IModelInfo modelInfo, string assistantPrefix = "")
    {
        if (response.Length == 0)
            return new ChatMessage(ChatRole.Assistant, string.Empty) { RawRepresentation = string.Empty };
        string architecture = GetArchitecture(modelInfo);
        List<AIContent> contents = [];
        string raw = response;
        if (architecture.StartsWith("qwen", StringComparison.OrdinalIgnoreCase))
        {
            if (!response.TrimStart('\r', '\n').StartsWith("<think>", StringComparison.OrdinalIgnoreCase) &&
                assistantPrefix.TrimEnd().EndsWith("<think>", StringComparison.OrdinalIgnoreCase))
                raw = "<think>\n" + response;
            ParseQwen(raw, contents);
        }
        else if (architecture.Equals("gpt-oss", StringComparison.OrdinalIgnoreCase))
        {
            int assistantStart = assistantPrefix.LastIndexOf("<|start|>assistant", StringComparison.Ordinal);
            if (!response.StartsWith("<|start|>assistant", StringComparison.Ordinal))
            {
                if (assistantStart >= 0)
                    raw = assistantPrefix[assistantStart..] + response;
                else if (response.StartsWith("<|channel|>", StringComparison.Ordinal) || response.StartsWith("<|message|>", StringComparison.Ordinal))
                    raw = "<|start|>assistant" + response;
            }
            ParseGpt(raw, contents);
        }
        else
        {
            contents.Add(new TextContent(raw));
        }
        return new ChatMessage(ChatRole.Assistant, contents) { RawRepresentation = raw };
    }

    /// <summary>
    /// Appends reasoning and answer content parsed from an optional leading Qwen reasoning block.
    /// </summary>
    /// <param name="raw">The response text, including any restored reasoning opener.</param>
    /// <param name="contents">The list to which parsed content is appended.</param>
    /// <remarks>
    /// Trims leading and trailing line breaks. A reasoning block without a closing tag produces reasoning
    /// and empty answer text; nonblank reasoning is emitted as reasoning content.
    /// </remarks>
    private static void ParseQwen(string raw, List<AIContent> contents)
    {
        string text = raw.Trim('\r', '\n');
        if (!text.StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
        {
            contents.Add(new TextContent(text));
            return;
        }
        int end = text.IndexOf("</think>", 7, StringComparison.OrdinalIgnoreCase);
        string reasoning = (end < 0 ? text[7..] : text[7..end]).Trim('\r', '\n');
        if (!string.IsNullOrWhiteSpace(reasoning))
            contents.Add(new TextReasoningContent(reasoning));
        // An unfinished reasoning block is reasoning, not a final answer.
        contents.Add(new TextContent(end < 0 ? string.Empty : text[(end + 8)..].Trim('\r', '\n')));
    }

    /// <summary>
    /// Appends reasoning and answer content parsed from GPT-OSS Harmony assistant messages.
    /// </summary>
    /// <param name="raw">The response text, including any restored Harmony framing.</param>
    /// <param name="contents">The list to which parsed content is appended.</param>
    /// <remarks>
    /// Nonblank analysis content becomes reasoning; final or unchanneled messages become answer text.
    /// An unrecognized channel and its following text, or wholly unmatched text, are preserved as plain text.
    /// A truncated assistant header with no message content produces empty text, and analysis-only responses receive an empty answer.
    /// </remarks>
    /// <exception cref="RegexMatchTimeoutException">Matching assistant messages exceeds the regex timeout.</exception>
    private static void ParseGpt(string raw, List<AIContent> contents)
    {
        MatchCollection matches = GptMessageRegex.Matches(raw);
        if (matches.Count == 0 && raw.StartsWith("<|start|>assistant", StringComparison.Ordinal) &&
            !raw.Contains("<|message|>", StringComparison.Ordinal))
        {
            // A token limit can interrupt the channel header before content.
            contents.Add(new TextContent(string.Empty));
            return;
        }
        if (matches.Count == 0)
        {
            contents.Add(new TextContent(raw));
            return;
        }
        foreach (Match match in matches)
        {
            if (match.Groups["channel"].Value is not ("" or "analysis" or "final"))
            {
                // Preserve the unsupported suffix without changing content that
                // has already been classified (and may already be streamed).
                contents.Add(new TextContent(raw[match.Index..]));
                break;
            }
            string content = match.Groups["content"].Value;
            if (match.Groups["channel"].Value == "analysis")
            {
                if (!string.IsNullOrWhiteSpace(content))
                    contents.Add(new TextReasoningContent(content));
            }
            else
            {
                contents.Add(new TextContent(content));
            }
        }
        if (!contents.Any(c => c is TextContent))
            contents.Add(new TextContent(string.Empty));
    }
}
