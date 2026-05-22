using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI
{
    /// <summary>
    /// Provides extension members for AI message, update, and chat client types.
    /// </summary>
    public static class Extensions
    {
        private const string IsReasoningKey = "is_reasoning";

        extension(ChatMessage message)
        {
            /// <summary>
            /// Gets or sets a value indicating whether the message contains reasoning content.
            /// </summary>
            public bool IsReasoning
            {
                get => GetPropertyValue<bool>(message.AdditionalProperties, IsReasoningKey);
                set
                {
                    message.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                    SetPropertyValue(message.AdditionalProperties, IsReasoningKey, value);
                }
            }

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

        extension(ChatResponseUpdate update)
        {
            /// <summary>
            /// Gets or sets a value indicating whether the update contains reasoning content.
            /// </summary>
            public bool IsReasoning
            {
                get => GetPropertyValue<bool>(update.AdditionalProperties, IsReasoningKey);
                set
                {
                    update.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                    SetPropertyValue(update.AdditionalProperties, IsReasoningKey, value);
                }
            }
        }

        extension(IChatClient chatClient)
        {
            /// <summary>
            /// Gets the model metadata when the chat client derives from <see cref="ChatClientBase"/>; otherwise, <see langword="null"/>.
            /// </summary>
            public IModelInfo? ModelInfo
            {
                get
                {
                    if (chatClient is ChatClientBase baseClient)
                    {
                        return baseClient.ModelInfo;
                    }

                    return null;
                }
            }
        }

        extension(DataContent content)
        {
            /// <summary>
            /// Retrieves the named additional property value from a data content.
            /// </summary>
            /// <typeparam name="T">Property type.</typeparam>
            /// <param name="name">The name of the property.</param>
            /// <returns>The property value or null if property is not set.</returns>
            public T? GetProperty<T>(string name) => GetPropertyValue<T>(content.AdditionalProperties, name);

            /// <summary>
            /// Sets additional property for the data content instance.
            /// </summary>
            /// <typeparam name="T">Property type.</typeparam>
            /// <param name="name">Property name.</param>
            /// <param name="value">Property value.</param>
            /// <returns>true if a new property was added; false if existing property was updated.</returns>
            public bool SetProperty<T>(string name, T value)
            {
                content.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                return SetPropertyValue<T>(content.AdditionalProperties, name, value);
            }
        }

        /// <summary>
        /// Retrieves a typed property value from an additional properties dictionary.
        /// </summary>
        /// <typeparam name="T">The type of the property value to retrieve.</typeparam>
        /// <param name="dictionary">The dictionary to retrieve the value from, or <see langword="null"/>.</param>
        /// <param name="name">The name of the property to retrieve.</param>
        /// <returns>The property value if found; otherwise, the default value for type <typeparamref name="T"/>.</returns>
        private static T? GetPropertyValue<T>(AdditionalPropertiesDictionary? dictionary, string name)
        {
            if (dictionary is not null && dictionary.TryGetValue<T>(name, out T? value))
            {
                return value;
            }

            return default;
        }

        /// <summary>
        /// Sets a typed property value in an additional properties dictionary.
        /// </summary>
        /// <typeparam name="T">The type of the property value to set.</typeparam>
        /// <param name="dictionary">The dictionary to set the value in.</param>
        /// <param name="name">The name of the property to set.</param>
        /// <param name="value">The value to set.</param>
        /// <returns><see langword="true"/> if the property was added as a new entry; <see langword="false"/> if an existing entry was updated.</returns>
        private static bool SetPropertyValue<T>(AdditionalPropertiesDictionary dictionary, string name, T value)
        {
            if (!dictionary.TryAdd(name, value))
            {
                dictionary[name] = value;
                return false;
            }

            return true;
        }
    }
}
