using System.Reflection;
using Majik.Core.CardText;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// Every node family and proof the guards audit. The families and proofs are discovered, so two
/// do not edit the same file; the whole-line families are the <see cref="LineFamily"/> sources
/// of <see cref="FamilyProofs.LineFamilies"/>, registered through <see cref="WholeLineFamily"/>.
/// </summary>
public static class FamilyRegistry
{
    private static readonly Assembly Tests = typeof(FamilyRegistry).Assembly;

    public static IReadOnlyList<INodeFamily> Families { get; } =
    [
        .. NodeFamilyRegistry.Discover(typeof(INodeFamily).Assembly, Tests),
        .. FamilyProofs.LineFamilies.Select(f => new WholeLineFamily(f)),
    ];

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
