using System.Collections;
using System.Collections.ObjectModel;
using System.Reflection;

namespace Simulacrum.AI;

/// <summary>
/// Copies collection-valued metadata without retaining caller-owned storage.
/// </summary>
internal static class ModelMetadataSnapshot
{
    internal static int? Positive(int? value, string parameter)
    {
        if (value is <= 0)
        {
            throw new ArgumentOutOfRangeException(parameter, value, "The value must be positive when supplied.");
        }
        return value;
    }

    internal static IReadOnlyDictionary<string, object> Dictionary(IReadOnlyDictionary<string, object> source)
        => (IReadOnlyDictionary<string, object>)Copy(source, new HashSet<object>(ReferenceEqualityComparer.Instance))!;

    private static object? Copy(object? value, HashSet<object> active)
    {
        if (value is null or string || value is not IEnumerable sequence)
        {
            return value;
        }

        if (!active.Add(value))
        {
            throw new ArgumentException("Model metadata collections must not contain cycles.", nameof(value));
        }

        try
        {
            Type[] interfaces = value.GetType().GetInterfaces();
            Type? dictionary = interfaces.FirstOrDefault(type => type.IsGenericType &&
                (type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>) || type.GetGenericTypeDefinition() == typeof(IDictionary<,>)));
            if (dictionary is not null)
            {
                return typeof(ModelMetadataSnapshot).GetMethod(nameof(CopyDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(dictionary.GetGenericArguments()).Invoke(null, [value, active]);
            }

            if (value is IDictionary untyped)
            {
                Dictionary<object, object?> entries = new();
                foreach (DictionaryEntry entry in untyped)
                {
                    entries.Add(Copy(entry.Key, active)!, Copy(entry.Value, active));
                }
                return new ReadOnlyDictionary<object, object?>(entries);
            }

            object?[] items = sequence.Cast<object?>().Select(item => Copy(item, active)).ToArray();
            Type? enumerable = interfaces.FirstOrDefault(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            Type? element = enumerable?.GetGenericArguments()[0];
            if (element is not null && items.All(item => item is null ? !element.IsValueType : element.IsInstanceOfType(item)))
            {
                return typeof(ModelMetadataSnapshot)
                    .GetMethod(nameof(CopyList), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(element).Invoke(null, [items]);
            }

            return Array.AsReadOnly(items);
        }
        catch (TargetInvocationException error) when (error.InnerException is ArgumentException)
        {
            throw new ArgumentException(error.InnerException.Message, nameof(value), error.InnerException);
        }
        finally
        {
            active.Remove(value);
        }
    }

    private static IReadOnlyList<T> CopyList<T>(object?[] items) => Array.AsReadOnly(items.Cast<T>().ToArray());

    private static object CopyDictionary<TKey, TValue>(IEnumerable<KeyValuePair<TKey, TValue>> source, HashSet<object> active)
        where TKey : notnull
    {
        IEqualityComparer<TKey>? comparer = (source as Dictionary<TKey, TValue>)?.Comparer;
        KeyValuePair<TKey, object?>[] entries =
            source.Select(entry => new KeyValuePair<TKey, object?>(entry.Key, Copy(entry.Value, active))).ToArray();
        if (entries.All(entry => entry.Value is null ? default(TValue) is null : entry.Value is TValue))
        {
            return new ReadOnlyDictionary<TKey, TValue>(entries.ToDictionary(entry => entry.Key, entry => (TValue)entry.Value!, comparer));
        }

        return new ReadOnlyDictionary<TKey, object?>(entries.ToDictionary(entry => entry.Key, entry => entry.Value, comparer));
    }
}
