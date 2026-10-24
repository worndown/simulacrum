using System.Text;
using LLama;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Providers
{
    internal static class LlamaConverter
    {
        public static ChatHistory ToChatHistory(IEnumerable<ChatMessage> messages, ChatOptions? options = null)
        {
            ChatHistory chatHistory = new ChatHistory();

            if (options?.Instructions != null)
            {
                chatHistory.AddMessage(AuthorRole.System, options.Instructions);
            }

            foreach (ChatMessage message in messages)
            {
                AuthorRole role = ToAuthorRole(message.Role);

                foreach (AIContent content in message.Contents)
                {
                    if (content is TextContent textContent)
                    {
                        chatHistory.AddMessage(role, textContent.Text);
                    }
                    else if (content is TextReasoningContent reasoningContent)
                    {
                        chatHistory.AddMessage(role, $"<think>{reasoningContent.Text}</think>");
                    }
                    else
                    {
                        // TODO: how to handle other contents?
                    }
                }

                // TODO: convert message here
            }

            return chatHistory;
        }

        public static InferenceParams ToInferenceParams(LLamaWeights weights, ChatOptions? options = null)
        {
            string arch = weights.Metadata["general.architecture"];

            float? temp = options?.Temperature;
            if (temp is null && weights.Metadata.ContainsKey("general.sampling.temp") && float.TryParse(weights.Metadata["general.sampling.temp"], out float result))
            {
                temp = result;
            }
            else
            {
                temp = 0.8f;
            }

            // TODO: Convert ChatOptions to InferenceParams
            ISamplingPipeline pipeline = new DefaultSamplingPipeline
            {
                Temperature = temp.Value,
                TopP = 0.95f,
                MinP = 0.05f,
                RepeatPenalty = 1.1f,
                TopK = 40
            };

            return new InferenceParams
            {
                MaxTokens = -1,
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
    }
}
