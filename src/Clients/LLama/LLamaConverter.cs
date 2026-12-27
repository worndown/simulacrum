using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Extensions;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Converts chat messages and options to LLamaSharp types and parses model responses into chat content.
/// </summary>
internal static class LLamaConverter
{
    // ToChatResponse preserves message properties but does not copy update.RawRepresentation.
    internal const string RawResponseProperty = "llama.raw_response";

    private static readonly JsonSerializerOptions AttachmentNameOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Snapshots and renders supported chat content into a LLamaSharp text history.
    /// </summary>
    /// <param name="modelInfo">The model used to validate request options and attachment limits.</param>
    /// <param name="messages">The system, assistant, and user messages to convert.</param>
    /// <param name="options">Optional request settings whose instructions are prepended to the system messages.</param>
    /// <returns>A new history with instructions and leading system messages combined into one system message.</returns>
    /// <remarks>
    /// Assistant framing is retained for text/reasoning replay. Attachments always render
    /// from typed parts in their original order. Imported reasoning without framing is omitted.
    /// </remarks>
    public static ChatHistory ToChatHistory(ModelInfo modelInfo, IEnumerable<ChatMessage> messages, ChatOptions? options = null)
        => ToChatHistory(LLamaRequest.Create(modelInfo, messages, options));

    /// <summary>
    /// Validates sampling values and rejects request features unsupported by the loaded text chat model.
    /// </summary>
    /// <param name="modelInfo">The loaded model whose identifier must match any requested model identifier.</param>
    /// <param name="options">The request options to validate, or <see langword="null"/> to use defaults.</param>
    public static void ValidateOptions(ModelInfo modelInfo, ChatOptions? options)
    {
        ValidateSamplingOptions(options);
        if (options is null)
        {
            return;
        }

        if (options.ModelId is not null && !string.Equals(options.ModelId, modelInfo.Id, StringComparison.Ordinal))
        {
            throw new NotSupportedException("A loaded LLaMA chat client cannot switch models per request.");
        }

        if (!LLamaToolProtocol.IsEnabled(modelInfo) && (options.Tools is { Count: > 0 } || options.AllowMultipleToolCalls is not null ||
                                                        (options.ToolMode is not null && options.ToolMode != ChatToolMode.Auto && options.ToolMode != ChatToolMode.None)))
        {
            throw new NotSupportedException("Tool calling requires an implemented profile. Opt in with LLamaModelOptions.ToolProfile = generic-json.");
        }

        if (options.ResponseFormat is not null && options.ResponseFormat is not ChatResponseFormatText)
        {
            throw new NotSupportedException("Structured output is not supported by LLaMA text chat.");
        }

        if (options.Reasoning is not null || !string.IsNullOrEmpty(options.ReasoningEffortOverride))
        {
            throw new NotSupportedException("Per-request reasoning controls are not supported by LLaMA text chat.");
        }

        if (options.ConversationId is not null || options.ContinuationToken is not null || options.AllowBackgroundResponses == true)
        {
            throw new NotSupportedException("LLaMA chat requires the complete history and does not support background responses.");
        }

        if (options.RawRepresentationFactory is not null || options.AdditionalProperties is { Count: > 0 })
        {
            throw new NotSupportedException("Raw or additional request options are not supported by LLaMA text chat.");
        }
    }

    /// <summary>
    /// Converts generated text into an assistant message, separating model-specific reasoning and answer content.
    /// </summary>
    /// <param name="response">The decoded generated text.</param>
    /// <param name="modelInfo">The model information whose architecture selects the response parser.</param>
    /// <param name="assistantPrefix">The template's assistant prefix used to restore omitted reasoning or Harmony framing.</param>
    /// <returns>An assistant message containing parsed content and the restored raw text as its raw representation.</returns>
    /// <remarks>
    /// Qwen and Phi reasoning blocks and GPT-OSS analysis channels become reasoning content. Other architectures
    /// and unrecognized GPT-OSS channels remain plain text. Empty responses produce empty text without prompt framing.
    /// </remarks>
    public static ChatMessage ResponseToChatMessage(string response, ModelInfo modelInfo, string assistantPrefix = "")
    {
        List<AIContent> contents = [];
        StringBuilder section = new();
        LLamaResponseParser parser = new(modelInfo, assistantPrefix,
            content => section.Append(content is TextReasoningContent reasoning ? reasoning.Text : ((TextContent)content).Text),
            isReasoning =>
            {
                string text = section.ToString();
                if (!isReasoning || !string.IsNullOrWhiteSpace(text))
                {
                    contents.Add(isReasoning ? new TextReasoningContent(text) : new TextContent(text));
                }

                section.Clear();
            });
        parser.Append(response);
        parser.Complete();
        if (!contents.Any(content => content is TextContent))
        {
            contents.Add(new TextContent(string.Empty));
        }

        return new ChatMessage(ChatRole.Assistant, contents)
        {
            RawRepresentation = NormalizeRawResponse(response, modelInfo, assistantPrefix)
        };
    }

    /// <summary>
    /// Quotes and escapes an attachment name for use in a prompt label.
    /// </summary>
    internal static string FormatAttachmentName(string name) => JsonSerializer.Serialize(name, AttachmentNameOptions);

    /// <summary>
    /// Renders a snapshotted request with the selected native tool protocol or the backend's chat template.
    /// </summary>
    internal static LLamaPrompt FormatPrompt(ILLamaGenerationBackend backend, LLamaRequest request, Func<LLamaImageRequestPart, string>? renderImage = null)
        => request.Tools is { Profile.IsNative: true }
            ? LLamaNativeToolRenderer.Render(request, renderImage)
            : backend.FormatPrompt(ToChatHistory(request, renderImage));

    /// <summary>
    /// Reads the model architecture from its properties.
    /// </summary>
    /// <param name="modelInfo">The model information to inspect.</param>
    /// <returns>The string value of the arch property, or an empty string if it is absent or not a string.</returns>
    internal static string GetArchitecture(ModelInfo modelInfo) =>
        modelInfo.Properties is not null && modelInfo.Properties.TryGetValue("arch", out object? value) && value is string architecture
            ? architecture
            : string.Empty;

    /// <summary>
    /// Identifies architectures whose responses frame reasoning with think tags.
    /// </summary>
    internal static bool UsesThinkTags(string architecture) =>
        architecture.StartsWith("qwen", StringComparison.OrdinalIgnoreCase) ||
        architecture.StartsWith("phi", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds chat history from snapshotted parts, combining system instructions and preserving eligible raw framing.
    /// </summary>
    internal static ChatHistory ToChatHistory(LLamaRequest request, Func<LLamaImageRequestPart, string>? renderImage = null)
    {
        List<string> systemMessages = [];
        if (!string.IsNullOrEmpty(request.Instructions))
        {
            systemMessages.Add(request.Instructions);
        }

        if (request.Tools is not null)
        {
            systemMessages.Add(request.Tools.Instructions);
        }

        ChatHistory history = new();
        foreach (LLamaRequestMessage message in request.Messages)
        {
            // Generic results use an explicit label in a template-supported user role.
            AuthorRole role = message.Role == ChatRole.Tool && request.Tools is not null ? AuthorRole.User : ToAuthorRole(message.Role);
            string text;
            if (message.RawResponse is { } raw && message.Parts.All(part => part is LLamaTextPart or LLamaReasoningPart))
            {
                text = raw;
            }
            else
            {
                text = RenderParts(message.Parts, renderImage);
            }

            if (role == AuthorRole.System)
            {
                systemMessages.Add(text);
            }
            else
            {
                history.AddMessage(role, text);
            }
        }

        if (systemMessages.Count > 0)
        {
            history.Messages.Insert(0, new ChatHistory.Message(AuthorRole.System, string.Join("\n\n", systemMessages)));
        }

        return history;
    }

    /// <summary>
    /// Renders ordered request parts as prompt text, using the supplied renderer for typed images.
    /// </summary>
    internal static string RenderParts(IReadOnlyList<LLamaRequestPart> parts, Func<LLamaImageRequestPart, string>? renderImage = null)
    {
        StringBuilder rendered = new();
        for (int partIndex = 0; partIndex < parts.Count; partIndex++)
        {
            LLamaRequestPart part = parts[partIndex];
            switch (part)
            {
                case LLamaTextPart plain:
                    rendered.Append(plain.Text);
                    break;
                case LLamaTextAttachmentPart attachment:
                    // Quoted names keep newlines/control characters inside the label.
                    string name = FormatAttachmentName(attachment.Name ?? "unnamed attachment");
                    rendered.Append("\n\n[Attachment: ").Append(name).Append(" (").Append(attachment.MediaType)
                        .Append(")]\n").Append(attachment.Text).Append("\n[End attachment: ").Append(name).Append("]\n\n");
                    break;
                case LLamaReasoningPart:
                    break; // Retain the existing imported-reasoning behavior.
                case LLamaFunctionCallPart call:
                    List<LLamaFunctionCallPart> calls = [call];
                    while (partIndex + 1 < parts.Count && parts[partIndex + 1] is LLamaFunctionCallPart next)
                    {
                        calls.Add(next);
                        partIndex++;
                    }

                    rendered.Append(JsonSerializer.Serialize(new
                    {
                        kind = "tool_calls", calls = calls.Select(c =>
                            new { call_id = c.CallId, name = c.Name, arguments = c.Arguments })
                    }));
                    break;
                case LLamaFunctionResultPart result:
                    rendered.Append("\n[Function result: ").Append(JsonSerializer.Serialize(new
                    {
                        call_id = result.CallId, name = result.Name, is_error = result.IsError
                    })).Append("]\n");
                    if (result.Result is { } value)
                    {
                        rendered.Append(value.GetRawText()).Append('\n');
                    }

                    break;
                case LLamaImageRequestPart image when renderImage is not null:
                    string imageName = FormatAttachmentName(image.Name ?? "unnamed image");
                    rendered.Append("\n\n[Image: ").Append(imageName).Append("]\n")
                        .Append(renderImage(image)).Append("\n[End image: ").Append(imageName).Append("]\n\n");
                    break;
                default:
                    throw new NotSupportedException($"Cannot render {part.GetType().Name} as a text prompt.");
            }
        }

        return rendered.ToString();
    }

    /// <summary>
    /// Creates a sampling pipeline using validated request options and model sampling metadata.
    /// </summary>
    /// <param name="metadata">The model metadata containing optional general.sampling values.</param>
    /// <param name="options">Optional request values that take precedence over the corresponding metadata values.</param>
    /// <returns>A new sampling pipeline owned by the caller until transferred to a backend.</returns>
    /// <remarks>
    /// Missing or invalid metadata falls back to temperature 0.75, top-p 0.9, top-k 40, min-p 0.1,
    /// and repeat penalty 1. Frequency and presence penalties default to zero. A supplied seed is converted
    /// to an unsigned 32-bit value without overflow checking. The caller owns the returned sampling pipeline.
    /// </remarks>
    internal static DefaultSamplingPipeline CreateSamplingPipeline(IReadOnlyDictionary<string, string> metadata, ChatOptions? options = null)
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
            RepeatPenalty = ReadFloat(metadata, "general.sampling.penalty_repeat", 1, float.Epsilon, float.MaxValue),
            Grammar = options?.AdditionalProperties?.GetValueOrDefault(LLamaToolProtocol.GrammarKey) is string grammar
                ? new Grammar(grammar, "root")
                : null
        };
        if (options?.Seed is { } seed)
        {
            pipeline.Seed = unchecked((uint)seed); // Same conversion as LLamaSharp's chat adapter.
        }

        return pipeline;
    }

    /// <summary>
    /// Restores template-supplied assistant framing for storage and history replay without parsing content.
    /// </summary>
    /// <param name="response">The decoded generated text.</param>
    /// <param name="modelInfo">The model information whose architecture selects the framing rules.</param>
    /// <param name="assistantPrefix">The template's assistant prefix.</param>
    /// <returns>The restored raw text, or an empty string for empty generation.</returns>
    internal static string NormalizeRawResponse(string response, ModelInfo modelInfo, string assistantPrefix = "")
    {
        if (response.Length == 0)
        {
            return string.Empty;
        }

        string architecture = GetArchitecture(modelInfo);
        if (UsesThinkTags(architecture) &&
            !response.TrimStart('\r', '\n').StartsWith("<think>", StringComparison.OrdinalIgnoreCase) &&
            assistantPrefix.TrimEnd().EndsWith("<think>", StringComparison.OrdinalIgnoreCase))
        {
            return "<think>\n" + response;
        }

        if (architecture.Equals("gpt-oss", StringComparison.OrdinalIgnoreCase) &&
            !response.StartsWith("<|start|>assistant", StringComparison.Ordinal))
        {
            int assistantStart = assistantPrefix.LastIndexOf("<|start|>assistant", StringComparison.Ordinal);
            if (assistantStart >= 0)
            {
                return assistantPrefix[assistantStart..] + response;
            }

            if (response.StartsWith("<|channel|>", StringComparison.Ordinal) || response.StartsWith("<|message|>", StringComparison.Ordinal))
            {
                return "<|start|>assistant" + response;
            }
        }

        return response;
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
        {
            return;
        }

        if (options.MaxOutputTokens is { } maximum)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maximum, nameof(options.MaxOutputTokens));
        }

        if (options.TopK is { } topK)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(topK, nameof(options.TopK));
        }

        ValidateFloat(options.Temperature, 0, float.MaxValue, nameof(options.Temperature));
        ValidateFloat(options.TopP, 0, 1, nameof(options.TopP));
        ValidateFloat(options.FrequencyPenalty, -2, 2, nameof(options.FrequencyPenalty));
        ValidateFloat(options.PresencePenalty, -2, 2, nameof(options.PresencePenalty));
        if (options.StopSequences is not null && options.StopSequences.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException("Stop sequences must not be null or empty.", nameof(options.StopSequences));
        }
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
        {
            throw new ArgumentOutOfRangeException(name, value, $"Value must be finite and between {minimum} and {maximum}.");
        }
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
           float.IsFinite(number) && number >= minimum && number <= maximum
            ? number
            : fallback;

    /// <summary>
    /// Reads a nonnegative top-k sampling value from model metadata using invariant culture.
    /// </summary>
    /// <param name="metadata">The metadata to inspect for general.sampling.top_k.</param>
    /// <returns>The parsed top-k value, or 40 if the metadata is missing, invalid, or negative.</returns>
    private static int ReadTopK(IReadOnlyDictionary<string, string> metadata)
        => metadata.TryGetValue("general.sampling.top_k", out string? value) &&
           int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number >= 0
            ? number
            : 40;

    /// <summary>
    /// Maps a supported chat role to its LLamaSharp equivalent.
    /// </summary>
    /// <param name="role">The system, assistant, or user role to convert.</param>
    /// <returns>The corresponding LLamaSharp author role.</returns>
    /// <exception cref="NotSupportedException">The role is not system, assistant, or user.</exception>
    private static AuthorRole ToAuthorRole(ChatRole role)
    {
        if (role == ChatRole.System)
        {
            return AuthorRole.System;
        }

        if (role == ChatRole.Assistant)
        {
            return AuthorRole.Assistant;
        }

        if (role == ChatRole.User)
        {
            return AuthorRole.User;
        }

        throw new NotSupportedException($"LLaMA text chat does not support the {role} role.");
    }
}
