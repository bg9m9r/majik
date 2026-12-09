using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using Xunit.Abstractions;
using static Majik.Core.Tests.Helpers.SyntaxScope;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #5204 — a granted ability's "you" is the player who controls the bearer when
/// the ability is used (CR 109.5, 113.8, 603.3a), which can be another player
/// than at the grant: Kataki's artifact, an equipped or enchanted creature that
/// is taken. So the code that builds a granted ability may hold a player only
/// to say who the ability is built for (its <c>controller:</c> argument, which
/// the ability replaces with the live controller). Its condition and effects
/// read "you" as they run: <c>rc.Controller</c> / <c>rc.You(bearer)</c>, or
/// <c>bearer.Controller</c> inside the lambda.
///
/// <para>The reader is syntactic (Roslyn): from the builder of every
/// <c>GrantedAbility.Triggered/Activated/ActivatedSet/Of/Other</c> it follows
/// names through the file and looks at every use of a player taken before the
/// ability runs: a <c>Player</c> parameter, a local set from a
/// <c>.Controller</c> or <c>.Owner</c> outside any lambda, or such a read in an
/// argument.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class GrantedAbilityPlayerCaptureGuardTests(ITestOutputHelper output)
{
    /// <summary>Helpers in other files that take the player only as the one the
    /// ability is built for, or as the fallback of a live read.</summary>
    private static readonly string[] Reviewed =
    [
        "Exalted.Build",                       // source.Controller ?? controller; the game's combat
        "WardTriggerWiring.Build",             // permanent.Controller ?? owner
        "ToResolveEffect()",                   // ctx.Controller ?? controller
        "Triggers.OnStepBegin",                // the source's controller (StepTriggerYouGuardTests)
        "GrantedActivatedAbilities.For",       // a "you control" grant: it is made again on a change
        "ArgumentNullException.ThrowIfNull",
    ];

    [Fact]
    public void NoGrantedAbility_UsesAPlayerTakenBeforeItRuns()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var sites = new List<(string File, int Line, string? Why)>();
        foreach (var f in Directory.GetFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            var text = File.ReadAllText(f);
            if (!text.Contains("GrantedAbility.", StringComparison.Ordinal)) continue;
            sites.AddRange(SitesIn(Path.GetFileName(f), text));
        }

        foreach (var s in sites) output.WriteLine($"{s.File}:{s.Line} {s.Why}");
        sites.Count.Should().BeGreaterThan(20, "the inventory finds the grants");
        sites.Where(s => s.Why is not null).Select(s => $"{s.File}:{s.Line} -> {s.Why}").Should().BeEmpty(
            "a granted ability reads \"you\" as it runs (rc.Controller, rc.You(bearer)), not the player at the grant");
    }

    [Theory]
    // The player in an effect.
    [InlineData("""
        class F { static void M(Player caster, Creature c) {
            var g = GrantedAbility.Of(Build(c, caster), "x"); }
        static TriggeredAbility Build(Creature c, Player caster) => new TriggeredAbility(c, caster, cond,
            effects: new[] { new Effect("x", rc => CreateTreasure(caster)) }); }
        """, true)]
    // The bearer's controller at the grant, in a condition.
    [InlineData("""
        class F { static void M() { var g = GrantedAbility.Triggered("x", Build); }
        static IAbility Build(Permanent b) { var you = b.Controller!;
            return new TriggeredAbility(b, you, Triggers.OnLandEntersUnderControl(you)); } }
        """, true)]
    [InlineData("""
        class F { static void M() { var g = GrantedAbility.Triggered("x",
            b => new TriggeredAbility(b, b.Controller!, Triggers.OnCardDrawnByPlayer(b.Controller!))); } }
        """, true)]
    // Built for the bearer's controller; read live.
    [InlineData("""
        class F { static void M(Player owner) { var g = GrantedAbility.Activated("x", b => Build(b, owner)); }
        static IAbility Build(Permanent b, Player owner) => new ActivatedAbility(
            source: b, controller: b.Controller ?? owner,
            effects: new[] { new Effect("x", rc => { var o = b.Owner; Make(rc.Controller ?? owner); }) }); }
        """, false)]
    public void TheReader_FindsAPlayerTakenAtTheGrant(string code, bool captures) =>
        SitesIn("sample.cs", code).Single().Why.Should().Match(why => (why != null) == captures);

    private static IEnumerable<(string File, int Line, string? Why)> SitesIn(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax member
                || !member.Expression.ToString().EndsWith("GrantedAbility", StringComparison.Ordinal)) continue;
            var index = member.Name.Identifier.Text switch
            {
                "Triggered" or "Activated" or "ActivatedSet" or "Other" => 1,
                "Of" => 0,
                _ => -1,
            };
            if (index < 0 || call.ArgumentList.Arguments.Count <= index) continue;
            var line = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            yield return (file, line, Captured(call.ArgumentList.Arguments[index].Expression));
        }
    }

    /// <summary>The first use, in what the builder reaches, of a player taken
    /// before the ability runs; null when there is none.</summary>
    private static string? Captured(ExpressionSyntax builder)
    {
        var seen = new HashSet<SyntaxNode>();
        // Later: reached from a condition or effect, so what it reads is read as it runs.
        var work = new Stack<(SyntaxNode Node, bool Later)>();
        work.Push((builder, false));
        while (work.Count > 0)
        {
            var (node, later) = work.Pop();
            if (!seen.Add(node)) continue;
            foreach (var read in node.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>())
            {
                if (read.Name.Identifier.Text is not ("Controller" or "Owner")) continue;
                if (later || RunsLater(read, builder)) continue;
                var value = Value(read);
                if (value.Parent is ArgumentSyntax argument && !MayTake(argument)) return Where(argument.Parent!.Parent!);
            }
            foreach (var id in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                if (id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id) continue;
                if (id.Parent is NameColonSyntax) continue;
                var decl = Bind(id);
                if (IsEarlierPlayer(decl) && !(later && decl is VariableDeclaratorSyntax))
                {
                    if (!MayUse(id)) return Where(id.Ancestors().FirstOrDefault(a => a is InvocationExpressionSyntax or MemberAccessExpressionSyntax) ?? id);
                    continue;
                }
                var next = later || RunsLater(id, builder);
                switch (decl)
                {
                    // A card is no way to a player: what is read off it is looked at where it is read.
                    case VariableDeclaratorSyntax { Initializer: { } init }
                        when !init.Value.ToString().Contains("CardDefinitionFactory.Build", StringComparison.Ordinal):
                        work.Push((init.Value, next));
                        break;
                    case LocalFunctionStatementSyntax local:
                        work.Push((local, next));
                        break;
                    case null:
                        foreach (var method in MethodsNamed(id)) work.Push((method, next));
                        break;
                }
            }
        }
        return null;
    }

    private static IEnumerable<MethodDeclarationSyntax> MethodsNamed(IdentifierNameSyntax id) =>
        id.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Members
            .OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.Text == id.Identifier.Text)
        ?? Enumerable.Empty<MethodDeclarationSyntax>();

    /// <summary>A player fixed before the ability runs.</summary>
    private static bool IsEarlierPlayer(SyntaxNode? decl) => decl switch
    {
        ParameterSyntax p => p.Type?.ToString().TrimEnd('?') == "Player",
        VariableDeclaratorSyntax { Initializer.Value: var value } v =>
            !v.Ancestors().Any(a => a is LambdaExpressionSyntax)
            && value.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
                .Any(m => m.Name.Identifier.Text is "Controller" or "Owner"
                    && Value(m) == value),
        _ => false,
    };

    /// <summary>Whether <paramref name="node"/> is in a lambda inside what is
    /// built (a condition or an effect), not in the builder itself.</summary>
    private static bool RunsLater(SyntaxNode node, ExpressionSyntax builder) =>
        node.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => l != builder);

    /// <summary>The expression <paramref name="node"/>'s player is the value of:
    /// around it any <c>!</c>, parentheses and <c>??</c>.</summary>
    private static ExpressionSyntax Value(ExpressionSyntax node)
    {
        while (node.Parent is ExpressionSyntax parent
               && (parent is ParenthesizedExpressionSyntax
                   || parent.IsKind(SyntaxKind.SuppressNullableWarningExpression)
                   || parent.IsKind(SyntaxKind.CoalesceExpression)))
        {
            node = parent;
        }
        return node;
    }

    private static bool MayUse(IdentifierNameSyntax id)
    {
        // "x.Controller ?? player": a live read, the player only its fallback.
        for (SyntaxNode node = id; node.Parent is ExpressionSyntax parent; node = parent)
        {
            if (parent is BinaryExpressionSyntax coalesce && coalesce.IsKind(SyntaxKind.CoalesceExpression)
                && coalesce.Right == node && coalesce.Left.ToString().Contains(".Controller", StringComparison.Ordinal))
                return true;
        }
        var value = Value(id);
        return value.Parent switch
        {
            ArgumentSyntax argument => MayTake(argument),
            // Kept under another name: that name is read the same way.
            EqualsValueClauseSyntax => true,
            // A null check.
            BinaryExpressionSyntax test => test.IsKind(SyntaxKind.EqualsExpression) || test.IsKind(SyntaxKind.NotEqualsExpression),
            IsPatternExpressionSyntax => true,
            _ => false,
        };
    }

    /// <summary>Whether a player may be passed here: as the player an ability is
    /// built for, to a method of this file (read there), or to a reviewed
    /// helper.</summary>
    private static bool MayTake(ArgumentSyntax argument)
    {
        var list = (BaseArgumentListSyntax)argument.Parent!;
        switch (list.Parent)
        {
            case ObjectCreationExpressionSyntax creation when creation.Type.ToString().EndsWith("Ability", StringComparison.Ordinal):
                return argument.NameColon?.Name.Identifier.Text == "controller"
                    || (argument.NameColon is null && list.Arguments.IndexOf(argument) == 1);
            case ImplicitObjectCreationExpressionSyntax:
                return argument.NameColon?.Name.Identifier.Text == "controller";
            case InvocationExpressionSyntax call:
                var callee = call.Expression.ToString();
                if (call.Expression is InvocationExpressionSyntax made)
                    callee = made.Expression.ToString() + "()";
                if (Reviewed.Any(r => callee.EndsWith(r, StringComparison.Ordinal))) return true;
                return call.Expression is IdentifierNameSyntax name && MethodsNamed(name).Any();
            default:
                return false;
        }
    }

    private static string Where(SyntaxNode node)
    {
        var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var text = string.Join(' ', node.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        return $"line {line}: {(text.Length > 100 ? text[..100] : text)}";
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
