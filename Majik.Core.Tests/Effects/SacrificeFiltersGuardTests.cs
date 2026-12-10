using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4363 — "sacrifice a creature" is chosen from the permanents that are
/// creatures right now (CR 701.21a, 205.1b, 613.1d), so a land animated by
/// earthbend (CR 701.59a) or its own ability, and Dryad Arbor, are offered.
/// A filter that tests the C# <c>Creature</c> class or the printed types
/// (<c>p is Creature</c>, <c>OfType&lt;Creature&gt;()</c>,
/// <c>HasType(CardType.Creature)</c>) drops them. The one predicate is
/// <c>SacrificeChoice.IsCreature</c> (and <c>IsCreatureOrPlaneswalker</c>),
/// or <c>CurrentTypes.IsCreature</c> for a re-check of a pick.
///
/// <para>The scan covers every filter handed to <c>SacrificeChoice</c> (a lambda,
/// or a method or local function named there), every sacrifice cost class under
/// Costs (<c>Sacrifice*.cs</c>), and a re-check of a sacrifice pick by the
/// printed type. There is no allow-list: no site may test the class.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class SacrificeFiltersGuardTests
{
    internal sealed record Site(string File, int Line, string What);

    private static readonly string[] ChooserMethods = ["Eligible", "ChooseAsync", "ChooseForCostAsync"];
    private static readonly string[] PickNames = ["pick", "chosen", "sacrificed", "sacPick", "toSacrifice", "victimPick"];

    [Fact]
    public void NoSacrificeFilter_TestsTheCreatureClassOrPrintedTypes()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var sites = new[] { "CardData", "Costs", "Primitives", "Abilities", "Effects" }
            .SelectMany(f => Directory.EnumerateFiles(Path.Combine(core, f), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Scan(File.ReadAllText(f), Path.GetFileName(f), inCosts: f.Contains($"{Path.DirectorySeparatorChar}Costs{Path.DirectorySeparatorChar}")))
            .ToList();
        sites.Select(s => $"{s.File}:{s.Line} {s.What}").Should().BeEmpty(
            "a sacrifice filter reads the current types (SacrificeChoice.IsCreature), not the C# class: an animated land and Dryad Arbor are creatures (CR 205.1b, 613.1d)");
    }

    [Fact]
    public void TheScan_FlagsEachShape_AndNotTheCurrentTypeForms()
    {
        const string factory = """
            class F {
                void A() {
                    var a = SacrificeChoice.Eligible(p, c => c is Creature);
                    var b = SacrificeChoice.Eligible(p, c => c.HasType(CardType.Creature) || c.HasType(CardType.Planeswalker));
                    var c = await SacrificeChoice.ChooseAsync(rc, p, x => x is Creature, "d");
                    static bool IsC(Permanent p) => p is Creature;
                    var d = SacrificeChoice.Eligible(p, IsC);
                    var e = SacrificeChoice.Eligible(p, c => c.GetCards().OfType<Creature>().Any());
                    var ok1 = SacrificeChoice.Eligible(p, SacrificeChoice.IsCreature);
                    var ok2 = SacrificeChoice.Eligible(p, c => c.HasType(CardType.Artifact));
                    var ok3 = SacrificeChoice.Eligible(p, c => CurrentTypes.IsCreature(c));
                    var elsewhere = graveyard.GetCards().OfType<Creature>().ToList();
                    if (card is Creature self) { }
                }
                void Pick() {
                    var chosen = agent.ChooseFromBattlefieldAsync(p, list, optional: false, BotIntent.Sacrifice);
                    if (chosen == null || !chosen.HasType(CardType.Creature)) return;
                    var libraryCard = peeked.Where(c => c.HasType(CardType.Creature));
                }
                void NoSacrifice() { if (!chosen.HasType(CardType.Creature)) return; }
            }
            """;
        Scan(factory, "F.cs", inCosts: false).Select(s => s.What).Should().BeEquivalentTo(
            "SacrificeChoice.Eligible filter: is Creature",
            "SacrificeChoice.Eligible filter: HasType(CardType.Creature)",
            "SacrificeChoice.ChooseAsync filter: is Creature",
            "IsC: is Creature",
            "SacrificeChoice.Eligible filter: OfType<Creature>",
            "sacrifice pick re-checked by HasType(CardType.Creature)");

        const string cost = """
            class SacrificeFooCost {
                protected override bool IsKind(Permanent p) => p is Creature;
                bool B(Permanent p) => p.HasType(CardType.Creature);
                bool Ok(Permanent p) => p.IsEffectivelyCreature();
                Creature? Sacrificed => SacrificedPermanent as Creature;
            }
            """;
        Scan(cost, "SacrificeFooCost.cs", inCosts: true).Select(s => s.What).Should().BeEquivalentTo(
            "is Creature", "HasType(CardType.Creature)");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    /// <summary>The ways a filter reads the class or the printed types.</summary>
    private static IEnumerable<string> Shapes(SyntaxNode n)
    {
        foreach (var d in n.DescendantNodesAndSelf())
        {
            switch (d)
            {
                case IsPatternExpressionSyntax { Pattern: var p } when PatternType(p) == "Creature":
                case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.IsExpression) && b.Right.ToString() == "Creature":
                    yield return "is Creature"; break;
                case GenericNameSyntax { Identifier.Text: "OfType" } g when g.TypeArgumentList.Arguments.ToString() == "Creature":
                    yield return "OfType<Creature>"; break;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "HasType" } } i
                    when i.ArgumentList.Arguments.Count == 1 && i.ArgumentList.Arguments[0].ToString() == "CardType.Creature":
                    yield return "HasType(CardType.Creature)"; break;
            }
        }
    }

    private static string PatternType(PatternSyntax p) => p switch
    {
        DeclarationPatternSyntax d => d.Type.ToString(),
        TypePatternSyntax t => t.Type.ToString(),
        RecursivePatternSyntax { Type: { } rt } => rt.ToString(),
        _ => "",
    };

    internal static IEnumerable<Site> Scan(string source, string file, bool inCosts)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        Site At(SyntaxNode n, string what) => new(file, n.GetLocation().GetLineSpan().StartLinePosition.Line + 1, what);

        // 1. The filter handed to a SacrificeChoice chooser: a lambda, or a named method.
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax { Expression: var recv, Name.Identifier.Text: var method }
                || !ChooserMethods.Contains(method) || !recv.ToString().EndsWith("SacrificeChoice", StringComparison.Ordinal)) continue;
            foreach (var arg in call.ArgumentList.Arguments)
            {
                if (arg.Expression is IdentifierNameSyntax id)
                {
                    foreach (var decl in root.DescendantNodes().Where(x =>
                        (x is LocalFunctionStatementSyntax lf && lf.Identifier.Text == id.Identifier.Text)
                        || (x is MethodDeclarationSyntax m && m.Identifier.Text == id.Identifier.Text)))
                        foreach (var shape in Shapes(decl).Distinct()) yield return At(decl, $"{id.Identifier.Text}: {shape}");
                }
                else if (arg.Expression is LambdaExpressionSyntax)
                    foreach (var shape in Shapes(arg.Expression).Distinct()) yield return At(arg, $"SacrificeChoice.{method} filter: {shape}");
            }
        }

        // 2. A sacrifice cost class: nothing in it may test the class or the printed types.
        if (inCosts && file.StartsWith("Sacrifice", StringComparison.Ordinal))
            foreach (var shape in Shapes(root))
                yield return new Site(file, 0, shape);

        // 3. A sacrifice pick re-checked by the printed type.
        foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                     .Where(m => m.ToString().Contains("BotIntent.Sacrifice", StringComparison.Ordinal)))
            foreach (var i in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
                if (i.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax who, Name.Identifier.Text: "HasType" }
                    && PickNames.Contains(who.Identifier.Text)
                    && i.ArgumentList.Arguments.Count == 1 && i.ArgumentList.Arguments[0].ToString() == "CardType.Creature")
                    yield return At(i, "sacrifice pick re-checked by HasType(CardType.Creature)");
    }
}
