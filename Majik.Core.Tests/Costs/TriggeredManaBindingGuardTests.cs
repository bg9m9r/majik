using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players.Agents;
using Majik.Core.CardData.Factories;
using Majik.TestSupport;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Majik.Core.Tests.Costs;

[Trait("Category", "Guard")]
public sealed class TriggeredManaBindingGuardTests
{
    [Theory]
    [InlineData("Manabarbs", false)]
    [InlineData("Forbidden Orchard", false)]
    [InlineData("Forbidden Orchard", true)]
    public async Task EveryOrdinaryListenerForAManaActivationHasANonManaEffect(string name, bool factory)
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var orchard = name == "Forbidden Orchard";
        var land = factory ? game.Place(alice, ForbiddenOrchardFactory.Create(alice))
            : game.Place(alice, orchard ? name : "Forest");
        if (orchard) game.Script(alice).QueueTargets([game.Bob]);
        else game.Enter(game.Bob, name);

        var ability = land.Abilities.OfType<IManaAbility>().First();
        (await game.ActAsync(alice, new PriorityAction.ActivateManaAbility(land, ability))).Should().BeTrue();
        var before = alice.ManaPool;
        await game.ResolveAsync();
        alice.ManaPool.Should().Be(before);
        game.Bob.ManaPool.IsEmpty.Should().BeTrue();
        if (orchard) game.Bob.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Spirit");
        else alice.LifeTotal.Should().Be(19);
    }

    [Fact]
    public void PoolReadsInEffectsAndDefinitionsUseTheDeclaredLinearQuantity()
    {
        var tree = Ratchet.Working;
        var reads = new List<string>();
        foreach (var path in tree.Files("Majik.Core").Where(p => p.EndsWith(".cs", StringComparison.Ordinal)))
        {
            var inEffects = new[] { "/Effects/", "/Layers/", "/Targeting/", "/Abilities/", "/CardData/" }
                .Any(dir => path.Replace('\\', '/').Contains(dir, StringComparison.Ordinal));
            if (!inEffects) continue;
            reads.AddRange(PoolReads(path, tree.Read(path)!));
        }
        reads.Should().BeEquivalentTo(new[]
        {
            "LegacyBoard.cs:Capture", "PtFormula.cs:Evaluate", "LiveDefinition.cs:Evaluate",
            "ContinuousEffectsService.cs:ManaReaders"
        });
        PoolReads("NewEffect.cs", "class Effect { bool Applies(Player p) => p.ManaPool.Green > 1; }")
            .Should().Equal("NewEffect.cs:Applies");
    }

    [Theory]
    [InlineData(1, 0, 3, 0, 7, 2)]  // green grows by two; two further cycles reach seven
    [InlineData(9, 0, 9, 2, 5, 2)]  // white gains on green; the strict comparison flips below five
    [InlineData(3, 2, 4, 3, 5, 0)]  // both operands grow equally
    public void DeterministicPoolComparisonsComputeTheirCrossing(int g0, int w0, int g1, int w1, int limit, long cycles)
    {
        var before = new Majik.Core.Mana.ManaReadSnapshot(1, [new(g0, w0, limit)]);
        var after = new Majik.Core.Mana.ManaReadSnapshot(1, [new(g1, w1, limit)]);
        after.CyclesUntilStable(before).Should().Be(cycles);
        (after with { BoardRevision = 2 }).CyclesUntilStable(before).Should().BeNull();
    }

    [Fact]
    public void EveryExpressionThatCanContainAPoolReaderIsTraversed()
    {
        Type[] expressions = [typeof(Majik.Core.Layers.Quantity), typeof(Majik.Core.Targeting.ObjectFilter), typeof(Majik.Core.Targeting.Selector),
            typeof(Majik.Core.Layers.LayerPart), typeof(Majik.Core.Layers.PtFormula), typeof(Majik.Core.Layers.ContinuousEffectDef)];
        bool IsOperand(Type type) => expressions.Any(t => t.IsAssignableFrom(type)) ||
            type.IsGenericType && type.GetGenericArguments().Any(t => expressions.Any(e => e.IsAssignableFrom(t)));
        var composites = typeof(Majik.Core.Layers.Quantity).Assembly.GetTypes().Where(t =>
            !t.IsAbstract && expressions.Any(e => e.IsAssignableFrom(t)) &&
            t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Any(p => IsOperand(p.PropertyType))).Select(t => t.Name);
        var source = Ratchet.Working.Read("Majik.Core/Layers/ManaPoolRead.cs")!;
        var handled = CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
            .OfType<DeclarationPatternSyntax>().Select(p => p.Type.ToString().Split('.').Last());
        composites.Should().BeSubsetOf(handled, "a new expression that nests an unspent-mana quantity must expose its operands");
    }

    private static IEnumerable<string> PoolReads(string file, string code)
    {
        if (!code.Contains("ManaPool") && !code.Contains("Unspent")) yield break;
        foreach (var name in CSharpSyntaxTree.ParseText(code).GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (name.Identifier.ValueText is not ("ManaPool" or "Unspent") ||
                name.Parent is not (MemberAccessExpressionSyntax or MemberBindingExpressionSyntax)) continue;
            // An activated ability can check its cost when the player has priority.
            // These activation checks do not run while the mana-added graph resolves.
            if (name.Ancestors().OfType<ArgumentSyntax>().Any(a =>
                    a.NameColon?.Name.Identifier.ValueText == "canActivateCheck")) continue;
            yield return $"{Path.GetFileName(file)}:{name.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText}";
        }
    }

    // CR 605.1b / 605.4a. Include the bodies of resolution delegates: a
    // temporary ability can be absent even from a scan of every printed face.
    [Fact]
    public void EveryManaActivationListenerHasABehaviouralProof()
    {
        var tree = Ratchet.Working;
        var uses = new List<string>();
        foreach (var path in tree.Files("Majik.Core").Where(p => p.EndsWith(".cs", StringComparison.Ordinal)))
        {
            var code = tree.Read(path)!;
            if (!code.Contains(nameof(ManaAbilityActivatedEvent), StringComparison.Ordinal)) continue;
            var syntax = CSharpSyntaxTree.ParseText(code).GetRoot();
            foreach (var name in syntax.DescendantNodes().OfType<IdentifierNameSyntax>()
                         .Where(n => n.Identifier.ValueText == nameof(ManaAbilityActivatedEvent)))
            {
                var method = name.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                uses.Add($"{Path.GetFileName(path)}:{method?.Identifier.ValueText}");
            }
        }

        uses.Should().BeEquivalentTo(new[]
        {
            "ManaAbilityActivator.cs:ProduceBase",       // publishes the event
            "TriggeredManaAbility.cs:",                  // immediate registration
            "ManabarbsFactory.cs:Create",                // damage
            "ForbiddenOrchardFactory.cs:Create",         // targeted Spirit token
            "OracleTriggeredAbilityBinder.cs:Bind",      // the same targeted Spirit
        }, "a new mana-producing listener, including one installed on resolution, belongs in TriggeredManaAbility");
    }
}
