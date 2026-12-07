using System.Collections;
using System.Reflection;
using Majik.Core.Game;

namespace Majik.Core.Api.Tests;

/// <summary>
/// The registry classes backed by an <see cref="AmbientRegistryStore{TStore}"/>,
/// found by reflection (a new one is covered without being listed), and what
/// their stores hold.
/// </summary>
internal static class RegistryStores
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static IReadOnlyList<(string Name, object Ambient)> All { get; } =
        (from type in typeof(GameServices).Assembly.GetTypes()
         from field in type.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
         where field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(AmbientRegistryStore<>)
         orderby type.Name
         select (type.Name, field.GetValue(null)!)).ToList();

    /// <summary>The store the registry resolves on this flow.</summary>
    public static object Current(object ambient) => Read(ambient, "Current");

    /// <summary>The process-wide store used outside any game scope.</summary>
    public static object Fallback(object ambient) => Read(ambient, "Fallback");

    private static object Read(object ambient, string property) =>
        ambient.GetType().GetProperty(property)!.GetValue(ambient)!;

    /// <summary>Everything <paramref name="store"/> holds: each field's value,
    /// a collection's elements one by one.</summary>
    public static IReadOnlyList<(string Field, object? Value)> Contents(object store)
    {
        var contents = new List<(string, object?)>();
        foreach (var field in store.GetType().GetFields(AnyInstance))
        {
            var value = field.GetValue(store);
            if (value is IEnumerable items and not string)
            {
                foreach (var item in items) contents.Add((field.Name, item));
            }
            else
            {
                contents.Add((field.Name, value));
            }
        }
        return contents;
    }

    /// <summary>What every registry's store, picked by <paramref name="store"/>, holds now.</summary>
    public static Dictionary<string, IReadOnlyList<(string Field, object? Value)>> Snapshot(Func<object, object> store) =>
        All.ToDictionary(r => r.Name, r => Contents(store(r.Ambient)));
}
