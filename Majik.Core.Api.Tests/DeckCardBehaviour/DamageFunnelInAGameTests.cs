using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3991 — noncombat damage goes through the one damage funnel in a real game
/// with deck-built cards: it has its source (the resolving spell or ability,
/// CR 609.7) and the game's replacement bus applies to it (CR 615). Each test
/// has a control the prevention does not cover. Every LiveTable game also
/// fails on damage with no source or damage marked outside the funnel.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DamageFunnelInAGameTests
{
    /// <summary>Alice casts Surge of Salvation ("prevent all damage that black
    /// and/or red sources would deal to ... permanents you control this
    /// turn"). Bob then casts Fiery Cannonade (red, 2 damage to each creature
    /// that isn't a Pirate): Alice's Grizzly Bears takes none, Bob's Savannah
    /// Lions dies. The sweeper's source is Fiery Cannonade.</summary>
    [Fact]
    public async Task ASweepersDamage_ToACreature_IsPreventedByAShield()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Surge of Salvation" }, Battlefield: new[] { "Plains", "Grizzly Bears" }),
            new Seat(Hand: new[] { "Fiery Cannonade" }, Battlefield: new[] { "Mountain", "Mountain", "Mountain", "Savannah Lions" }));
        var surge = t.In(t.Alice, ZoneType.Hand, "Surge of Salvation");
        var cannonade = t.In(t.Bob, ZoneType.Hand, "Fiery Cannonade");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var lions = t.In(t.Bob, ZoneType.Battlefield, "Savannah Lions");
        var cannonadeCast = false;

        GameCommand? Bob(PromptDto p)
        {
            if (cannonadeCast || !t.AliceTurn || !t.IsMain || t.StackCount > 0 || surge.Zone != ZoneType.Graveyard) return null;
            cannonadeCast = true;
            return LiveTable.Cast(cannonade);
        }

        await t.RunAsync(t.InMain(() => LiveTable.Cast(surge)), Bob);

        t.Problems.Should().BeEmpty();
        cannonadeCast.Should().BeTrue();
        cannonade.Zone.Should().Be(ZoneType.Graveyard, "Fiery Cannonade resolved");
        lions.Zone.Should().Be(ZoneType.Graveyard, "the shield covers only Alice's permanents");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.Damage.Should().Be(0, "a red source's damage to Alice's creature is prevented (CR 615)");
    }

    /// <summary>Alice casts Endure ("Prevent all damage that would be dealt
    /// to you and permanents you control this turn"), then Lightning Bolt at
    /// Bob. Bob's Eidolon of the Great Revel triggers on Bolt (Endure's mana
    /// value is 5, so it doesn't trigger on Endure) and its 2 damage to Alice
    /// is prevented. Bolt's damage to Bob is dealt (the control).</summary>
    [Fact]
    public async Task ATriggersDamage_ToAPlayer_IsPreventedByAShield()
    {
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Endure", "Lightning Bolt" }, Battlefield: new[] { "Plains", "Plains", "Plains", "Plains", "Plains", "Mountain" }),
            new Seat(Battlefield: new[] { "Eidolon of the Great Revel" }));
        var endure = t.In(t.Alice, ZoneType.Hand, "Endure");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(endure), () => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        endure.Zone.Should().Be(ZoneType.Graveyard, "Endure resolved");
        bolt.Zone.Should().Be(ZoneType.Graveyard, "Lightning Bolt resolved");
        t.Bob.LifeTotal.Should().Be(17, "Bolt's 3 damage to Bob is dealt");
        t.Alice.LifeTotal.Should().Be(20, "the Eidolon trigger's 2 damage to Alice is prevented (CR 615)");
    }
}
