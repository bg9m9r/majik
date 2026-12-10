using System.Reflection;
using Majik.Core.CardText;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// Every node family and proof the guards audit. The families and proofs are discovered, so two
/// do not edit the same file; the whole-line families are those of <c>Majik.Core.CardText</c>, whose
/// claims <see cref="FamilyLines"/> finds. This is the one registry of families, of claims and of cells.
/// </summary>
public static class FamilyRegistry
{
    private static readonly Assembly Tests = typeof(FamilyRegistry).Assembly;

    public static IReadOnlyList<INodeFamily> Families { get; } = NodeFamilyRegistry.Discover(typeof(INodeFamily).Assembly, Tests);

    /// <summary>The whole-line families, by id: each reads a printed line whole or not at all, and the test class that plays it
    /// is marked <see cref="PlaysFamilyAttribute"/>.</summary>
    public static IReadOnlyList<WholeLineFamily> LineFamilies { get; } =
        [.. Families.OfType<WholeLineFamily>().OrderBy(f => f.Id, StringComparer.Ordinal)];

    /// <summary>The whole-line family of this name.</summary>
    public static WholeLineFamily LineFamily(string name) =>
        LineFamilies.Single(f => f.Name == name);

    /// <summary>The whole-line family of this type.</summary>
    public static T Reader<T>() where T : WholeLineFamily => LineFamilies.OfType<T>().Single();

    /// <summary>Every claim of every whole-line family: the card, the printed line and the citation, only for the cards a real
    /// game has shown to be built from the family. A done record cites it instead of a test of the card.</summary>
    public static IEnumerable<((string Card, int Line), string Citation)> Claims() => LineFamilies.SelectMany(f => f.Claims());

    /// <summary>Cards all of whose rules text is claimed by families: line 0
    /// is all that is left to prove, and no <c>[Validates]</c> names them.</summary>
    public static IEnumerable<string> CardsMadeOfFamilies()
    {
        var claimed = Claims().Select(c => c.Item1).ToHashSet();
        return claimed.Select(c => c.Card).Distinct().Where(card =>
            DeckValidation.DeckValidation.Lines(card).Where(l => l.Line > 0).All(l => claimed.Contains((card, l.Line))));
    }

    /// <summary>One runner for each <see cref="INodeProof{TNode}"/> type of the test assembly.</summary>
    public static IReadOnlyList<ProofRunner> Proofs { get; } =
    [
        .. Tests.GetExportedTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(INodeProof<>))
                .Select(i => (ProofRunner)typeof(ProofRunner).GetMethod(nameof(ProofRunner.For))!
                    .MakeGenericMethod(i.GetGenericArguments()[0]).Invoke(null, [Activator.CreateInstance(t)])!)),
    ];

    public static IReadOnlyList<AuditedFamily> Audited { get; } =
    [
        .. Families.Select(f => new AuditedFamily(f.Id, f.Info, Proofs.SingleOrDefault(p => p.FamilyId == f.Id))),
    ];

    /// <summary>Every test marked <see cref="ProvesFamilyAttribute"/>.</summary>
    public static IReadOnlyList<ProofCell> Cells { get; } =
    [
        .. Tests.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<ProvesFamilyAttribute>()
                .Select(a => new ProofCell(a.Family, a.Scenario, a.Partition, a.Wording, $"{m.DeclaringType!.Name}.{m.Name}"))),
    ];

    /// <summary>Whether a cell's test is a real game that runs and proves something (the rule of done records, #4884).</summary>
    public static (bool Real, string Why) IsRealGame(string test) =>
        (DoneRecords.DoneRecords.IsARealGameTest(test, out var why), why);
}
