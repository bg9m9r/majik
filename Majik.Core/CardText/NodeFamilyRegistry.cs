using System.Reflection;

namespace Majik.Core.CardText;

/// <summary>
/// The discovered registry (line-shape proof design 4.2): every public, concrete family type with
/// a parameterless constructor in the given assemblies is registered. There is no hand-kept list,
/// so two families never edit the same file.
/// </summary>
public static class NodeFamilyRegistry
{
    /// <summary>One instance of each family type of <paramref name="assemblies"/>, by id.</summary>
    /// <exception cref="InvalidOperationException">Two families share an id.</exception>
    public static IReadOnlyList<INodeFamily> Discover(params Assembly[] assemblies)
    {
        var found = assemblies
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(INodeFamily).IsAssignableFrom(t)
                && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (INodeFamily)Activator.CreateInstance(t)!)
            .ToList();
        var twice = found.GroupBy(f => f.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (twice.Count > 0) throw new InvalidOperationException($"Two node families share the id {string.Join(", ", twice)}.");
        return found;
    }
}
