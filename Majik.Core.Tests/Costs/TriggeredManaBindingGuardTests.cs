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
