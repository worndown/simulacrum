using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core;

/// <summary>
/// Provides extension members for AI chat message types.
/// </summary>
public static class ChatMessageExtensions
{
    extension(ChatMessage message)
    {
        /// <summary>
        /// Gets the model reasoning text of this message.
        /// </summary>
        /// <remarks>
        /// This property concatenates the text of all <see cref="TextReasoningContent"/> objects in message.
        /// </remarks>
        public string ReasoningText
        {
            get
            {
                int count = message.Contents.Count;
                switch (count)
                {
                    case 0:
                        return string.Empty;

                    case 1:
                        return (message.Contents[0] as TextReasoningContent)?.Text ?? string.Empty;

                    default:
                        DefaultInterpolatedStringHandler builder = new(count, 0, null, stackalloc char[512]);
                        for (int i = 0; i < count; i++)
                        {
                            if (message.Contents[i] is TextReasoningContent text)
                            {
                                builder.AppendLiteral(text.Text);
                            }
                        }

                        return builder.ToStringAndClear();
                }
            }
        }
    }
}
