using System.Reflection;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5023 — a test reads the faults of its own games only. The build fails on a
/// use of a process-wide fault sink in a test project
/// (<c>Majik.Core.Analyzers/CountedBans.Diagnostics.txt</c>); these tests fail
/// when the list stops covering the sinks the engine and the facade have.
/// </summary>
[Trait("Category", "Guard")]
public sealed class FaultSinkGuardTests
{
    [Fact]
    public void EveryBannedSink_IsARealMember()
    {
        Banned().Should().NotBeEmpty();
        Banned().Where(id => Sinks().All(sink => sink.Id != id)).Should().BeEmpty(
            "the analyzer ignores an id that names nothing, so a rename would lift the ban silently");
    }

    [Fact]
    public void EveryProcessWideFaultSink_IsBannedInTests()
    {
        Sinks().Select(sink => sink.Id).Where(id => !Banned().Contains(id)).Should().BeEmpty(
            "a static event or settable delegate that takes an exception is shared by every game in the "
            + "process: add it to CountedBans.Diagnostics.txt, and give a test a per-game way to read it");
    }

    /// <summary>The public static events and settable properties of the engine
    /// and its API whose delegate is given an exception.</summary>
    private static IEnumerable<(string Id, Type Delegate)> Sinks()
    {
        const BindingFlags statics = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in new[] { typeof(Majik.Core.Cards.Card).Assembly, typeof(GameFacade).Assembly }
                     .SelectMany(a => a.GetExportedTypes()))
        {
            foreach (var e in type.GetEvents(statics))
                if (TakesAnException(e.EventHandlerType!)) yield return ($"E:{type.FullName}.{e.Name}", e.EventHandlerType!);
            foreach (var p in type.GetProperties(statics))
                if (p.SetMethod is { IsPublic: true } && TakesAnException(p.PropertyType))
                    yield return ($"P:{type.FullName}.{p.Name}", p.PropertyType);
        }
    }

    private static bool TakesAnException(Type type) =>
        typeof(Delegate).IsAssignableFrom(type)
        && type.GetMethod("Invoke")!.GetParameters().Any(p => typeof(Exception).IsAssignableFrom(p.ParameterType));

    private static HashSet<string> Banned()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        dir.Should().NotBeNull("the tests run inside the repository");
        return File.ReadAllLines(Path.Combine(dir!.FullName, "Majik.Core.Analyzers", "CountedBans.Diagnostics.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal))
            .Select(l => l.Split(';')[0])
            .ToHashSet(StringComparer.Ordinal);
    }
}
