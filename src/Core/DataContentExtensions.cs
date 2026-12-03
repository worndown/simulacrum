using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core;

/// <summary>
/// Provides extension members for AI data content types.
/// </summary>
public static class DataContentExtensions
{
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
