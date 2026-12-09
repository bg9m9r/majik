using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Players;
using Majik.Core.Tests.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4781 — there is no defending player of a combat. "Defending player" is
/// about one attacking creature (CR 508.5, 802.2a), and with several defending
/// players a value held for the combat is the last attacker's. So:
/// <list type="bullet">
/// <item>no code stores the defender of an attack in anything that outlives the
/// function that read it (a captured variable, a field, a list of either);</item>
/// <item>no member answers "the defending player" without being about one
/// attack, attacker or firing.</item>
/// </list>
/// Card behaviour reads <c>ResolutionContext.DefendingPlayer</c> or
/// <c>TriggeredAbility.DefendingPlayer</c>; the engine asks
/// <c>CombatState.DefendingPlayerOf(creature)</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class DefendingPlayerGuardTests
{
    private static readonly string[] EventMembers = ["DefendingPlayer", "DefendingPlayerOrPlaneswalker"];

    /// <summary>Members that name one defender, and the one attack each is about.</summary>
    private static readonly Dictionary<string, string> OfOneAttack = new()
    {
        ["AttackTarget.DefendingPlayer"] = "what one attacking creature attacks (CR 508.1b)",
        ["AttackerDeclaration.DefendingPlayerOrPlaneswalker"] = "one declared attacker (CR 508.1b)",
        ["CreatureAttacksEvent.DefendingPlayerOrPlaneswalker"] = "one attacker's event",
        ["CreatureAttacksEvent.DefendingPlayer"] = "one attacker's event (CR 508.5)",
        ["TriggeringAttack.DefendingPlayer"] = "the attack one firing triggered on (CR 508.5)",
        ["TriggeringAttack.Defender"] = "the attack one firing triggered on (CR 508.5)",
        ["TriggeredAbility.DefendingPlayer"] = "this firing's attack, or its source's (CR 802.2a)",
        ["ResolutionContext.DefendingPlayer"] = "the resolving ability's firing, or its source (CR 802.2a)",
        ["AttackingCreature.Defending"] = "one attacking creature's damage assignment (CR 510.1)",
        ["AttackerDeclarationDto.DefenderId"] = "one declared attacker, on the wire",
        ["DeclaredAttackerPayload.DefendingPlayerId"] = "one declared attacker, on the wire",
        ["DeclaredAttackerPayload.DefendingPermanentId"] = "one declared attacker, on the wire",
        ["CreatureAttacksPayload.DefendingPlayerId"] = "one attacker's event, on the wire",
        ["CreatureAttacksPayload.DefendingPermanentId"] = "one attacker's event, on the wire",
        ["BlockRequest.Defender"] = "the one player declaring these blocks; one request each (CR 802.4)",
        ["BlockersDeclaredPayload.DefendingPlayerId"] = "the one player who declared these blocks (CR 802.4)",
    };

    [Fact]
    public void NoCode_KeepsTheDefenderOfAnAttack()
    {
        var root = ApnapOrderGuardTests.RepoRoot();
        var kept = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(static f => Kept(File.ReadAllText(f)).Select(line => $"{Path.GetFileName(f)}: {line}"))
            .ToList();

        kept.Should().BeEmpty(
            "a stored defender is one defending player for the whole combat (CR 802.2a); "
            + "read ctx.DefendingPlayer or TriggeredAbility.DefendingPlayer at the time of use");
    }

    [Fact]
    public void NoMember_AnswersTheDefendingPlayerOfACombat()
    {
        var found = new[] { typeof(Player).Assembly, typeof(Majik.Core.Api.GameFacade).Assembly, typeof(Majik.Bot.BotSeat).Assembly }
            .SelectMany(static a => a.GetTypes())
            .Where(static t => !t.IsDefined(typeof(CompilerGeneratedAttribute), false) && !t.Name.Contains('<'))
            .SelectMany(OneDefenderMembers)
            .ToList();

        found.Except(OfOneAttack.Keys).Should().BeEmpty(
            "a member that names one defending player without an attacker is wrong in a game "
            + "of three or more (CR 802.2); take the attacking creature, or return all of them");
        OfOneAttack.Keys.Except(found).Should().BeEmpty("an entry whose member is gone comes out of the list");
    }

    /// <summary>The members of <paramref name="type"/> that are one player, or
    /// one thing attacked, named for the defence and given no attacker.</summary>
    private static IEnumerable<string> OneDefenderMembers(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;

        return type.GetMembers(all)
            .Where(static m => !m.IsDefined(typeof(CompilerGeneratedAttribute), false) && !m.Name.Contains('<'))
            .Select(static m => (m.Name, Type: m switch
            {
                PropertyInfo p when p.GetIndexParameters().Length == 0 => p.PropertyType,
                FieldInfo f => f.FieldType,
                MethodInfo { IsSpecialName: false } method when method.GetParameters().Length == 0 => method.ReturnType,
                _ => null,
            }))
            .Where(static m => m.Type is not null
                && (m.Name.Contains("Defending", StringComparison.OrdinalIgnoreCase)
                    || m.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase))
                && (m.Type == typeof(Player) || m.Type == typeof(object) || m.Type == typeof(Guid) || m.Type == typeof(Guid?)))
            .Select(m => $"{type.Name}.{m.Name}");
    }

    /// <summary>Each line of <paramref name="source"/> that puts the defender
    /// read from an attack into something declared outside the function.</summary>
    private static IEnumerable<string> Kept(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var functions = root.DescendantNodes().Where(static n =>
            n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax);

        foreach (var function in functions)
        {
            var locals = function.DescendantNodes().Select(static n => n switch
            {
                VariableDeclaratorSyntax v => v.Identifier.Text,
                SingleVariableDesignationSyntax d => d.Identifier.Text,
                ForEachStatementSyntax f => f.Identifier.Text,
                _ => null,
            }).OfType<string>().ToHashSet();

            // Locals that hold what was read, so a copy through one is seen.
            var read = function.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .Where(static v => v.Initializer is { } i && ReadsADefender(i.Value))
                .Select(static v => v.Identifier.Text)
                .ToHashSet();

            bool Carries(ExpressionSyntax value) => ReadsADefender(value)
                || value.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(i => read.Contains(i.Identifier.Text));

            bool Outlives(ExpressionSyntax target) => RootOf(target) is { } name && !locals.Contains(name);

            foreach (var node in function.DescendantNodes())
            {
                var kept = node switch
                {
                    AssignmentExpressionSyntax a when a.Parent is not InitializerExpressionSyntax =>
                        Outlives(a.Left) && Carries(a.Right),
                    InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Add" or "Enqueue" or "Push" or "TryAdd" } m,
                    } call => Outlives(m.Expression) && call.ArgumentList.Arguments.Any(x => Carries(x.Expression)),
                    _ => false,
                };
                if (kept) yield return node.ToString();
            }
        }
    }

    private static bool ReadsADefender(ExpressionSyntax value) =>
        value.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
            .Any(static m => EventMembers.Contains(m.Name.Identifier.Text));

    private static string? RootOf(ExpressionSyntax target) => target switch
    {
        IdentifierNameSyntax i => i.Identifier.Text,
        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } m => m.Name.Identifier.Text,
        MemberAccessExpressionSyntax m => RootOf(m.Expression),
        ElementAccessExpressionSyntax e => RootOf(e.Expression),
        _ => null,
    };

    [Theory]
    // The shape of the old card code: the condition captures the defender.
    [InlineData("void M() { Player? d = null; var c = new Cond((e, _) => { d = e.DefendingPlayer; return true; }); }", true)]
    [InlineData("object? _d; void M(Ev e) { _d = e.DefendingPlayerOrPlaneswalker; }", true)]
    [InlineData("void M() { Player? d = null; Bus.Subscribe(e => { var p = e.DefendingPlayer; d = p; }); }", true)]
    [InlineData("List<object> _seen; void M(Ev e) { _seen.Add(e.DefendingPlayer); }", true)]
    // Reading it for the work at hand is the point of the member.
    [InlineData("bool M(Ev e, Player me) { var d = e.DefendingPlayer; return d == me; }", false)]
    [InlineData("void M(Ctx ctx) { Player? d; d = ctx.DefendingPlayer; Use(d); }", false)]
    public void TheGuard_SeesAKeptDefender(string members, bool kept) =>
        Kept($"class C {{ {members} }}").Any().Should().Be(kept);
}
