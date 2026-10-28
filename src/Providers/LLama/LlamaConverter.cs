using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Office2016.Drawing.ChartDrawing;
using LLama;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Providers
{
    internal static class LlamaConverter
    {
        private static readonly Regex Qwen35ResponseRegex =
            new Regex(
                @"\A(?:\r\n|\r|\n)*(?:<think>(?:\r\n|\r|\n)*(?<thinking>.*?)(?:\r\n|\r|\n)*</think>(?:\r\n|\r|\n)*)?(?<final>.*?)(?:\r\n|\r|\n)*\z",
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly Regex GptResponseRegex =
            new Regex(
                @"\A(?:<\|channel\|>analysis<\|message\|>(?<thinking>.*?)<\|end\|>)?<\|start\|>assistant<\|channel\|>final<\|message\|>(?<final>.*)\z",
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

        public static ChatHistory ToChatHistory(IModelInfo modelInfo, IEnumerable<ChatMessage> messages, ChatOptions? options = null)
        {
            modelInfo.Properties!.TryGetValue("arch", out object? val);
            string arch = val as string ?? string.Empty;

            ChatHistory chatHistory = new ChatHistory();

            if (options?.Instructions != null)
            {
                chatHistory.AddMessage(AuthorRole.System, options.Instructions);
            }

            foreach (ChatMessage message in messages)
            {
                AuthorRole role = ToAuthorRole(message.Role);

                // Use original template formatting, if present
                if (message.RawRepresentation is string originalContent)
                {
                    chatHistory.AddMessage(role, originalContent);
                    continue;
                }

                // We will be dropping reasoning, if present
                chatHistory.AddMessage(role, message.Text);
            }

            return chatHistory;
        }

        public static ChatMessage ResponseToChatMessage(string response, IModelInfo modelInfo)
        {
            List<AIContent> contents = new List<AIContent>();
            Regex? regex = null;

            if (modelInfo.Properties!.TryGetValue("arch", out object? val) && val is string arch)
            {
                if (arch.StartsWith("qwen35", StringComparison.OrdinalIgnoreCase))
                {
                    regex = Qwen35ResponseRegex;
                }
                else if (arch.Equals("gpt-oss", StringComparison.OrdinalIgnoreCase))
                {
                    regex = GptResponseRegex;
                }
            }

            if (regex is not null)
            {
                Match match = regex.Match(response);
                if (match.Success)
                {
                    if (match.Groups["thinking"].Success && !string.IsNullOrWhiteSpace(match.Groups["thinking"].Value))
                    {
                        contents.Add(new TextReasoningContent(match.Groups["thinking"].Value));
                    }

                    contents.Add(new TextContent(match.Groups["final"].Value));
                }
                else
                {
                    contents.Add(new TextContent(response));
                }
            }
            else
            {
                contents.Add(new TextContent(response));
            }

            return new ChatMessage(ChatRole.Assistant, contents)
            {
                RawRepresentation = response
            };
        }

        public static InferenceParams ToInferenceParams(LLamaWeights weights, ChatOptions? options = null)
        {
            string arch = weights.Metadata["general.architecture"];

            // LlamaSharp is using the same default sampling parameters for all models.
            // If not specified in the options, we will try to read model specific values from the model metadata.
            ISamplingPipeline pipeline = new DefaultSamplingPipeline
            {
                Temperature = options?.Temperature ?? ReadMetadataValue(weights, "general.sampling.temp", 0.75f),
                TopP = options?.TopP ?? ReadMetadataValue(weights, "general.sampling.top_p", 0.9f),
                TopK = options?.TopK ?? ReadMetadataValue(weights, "general.sampling.top_k", 40),
                MinP = ReadMetadataValue(weights, "general.sampling.min_p", 0.1f),
                FrequencyPenalty = options?.FrequencyPenalty ?? 0,
                RepeatPenalty = options?.PresencePenalty ?? ReadMetadataValue(weights, "general.sampling.penalty_repeat", 1)
            };

            return new InferenceParams
            {
                MaxTokens = options?.MaxOutputTokens ?? -1,
                AntiPrompts = ["User:"],
                SamplingPipeline = pipeline
            };
        }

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

            return AuthorRole.Unknown;
        }

        /// <summary>
        /// Retrieves a metadata value from the specified model and converts it to the specified type,
        /// or returns the default value if not found or conversion fails.
        /// </summary>
        /// <typeparam name="T">The type to convert the metadata value to.</typeparam>
        /// <param name="weight">The model weights object containing metadata.</param>
        /// <param name="valueKey">The key of the metadata value to retrieve.</param>
        /// <param name="defaultValue">The value to return if the key is not found or conversion fails.</param>
        /// <returns>The metadata value converted to the specified type, or the default value.</returns>
        private static T ReadMetadataValue<T>(LLamaWeights weight, string valueKey, T defaultValue)
        {
            if (!weight.Metadata.TryGetValue(valueKey, out string? stringValue))
            {
                return defaultValue;
            }

            if (typeof(T) == typeof(string))
            {
                return (T)(object)stringValue;
            }

            if (typeof(T) == typeof(float) && float.TryParse(stringValue, out float floatValue))
            {
                return (T)(object)floatValue;
            }

            if (typeof(T) == typeof(int) && int.TryParse(stringValue, out int intValue))
            {
                return (T)(object)intValue;
            }

            if (typeof(T) == typeof(bool) && bool.TryParse(stringValue, out bool boolValue))
            {
                return (T)(object)boolValue;
            }

            return defaultValue;
        }
    }
}
