using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3827: the Burn deck's last printed lines proved in real games with the
/// deck-built cards: Boltwave line 1, Eidolon of the Great Revel line 1,
/// Lightning Bolt line 1 and Deflecting Palm line 1.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BurnRemainingLinesInAGameTests
{
    private static readonly string[] Mountains = ["Mountain", "Mountain", "Mountain", "Mountain"];

    // ── Boltwave ────────────────────────────────────────────────────────

    [Fact]
    [Validates("Boltwave", 1)]
    public async Task Boltwave_DealsThreeToEachOpponent_AndToNothingElse()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Boltwave"], Battlefield: ["Mountain", "Hill Giant"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var spell = t.In(t.Alice, ZoneType.Hand, "Boltwave");
        var aliceGiant = t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var bobGiant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell)));

        t.Problems.Should().BeEmpty();
        spell.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(17, "Boltwave deals 3 damage to each opponent (CR 608.2c)");
        t.Alice.LifeTotal.Should().Be(20, "its caster is not an opponent");
        aliceGiant.Zone.Should().Be(ZoneType.Battlefield, "only opponents are dealt damage, no creature");
        bobGiant.Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── Lightning Bolt ──────────────────────────────────────────────────

    [Fact]
    [Validates("Lightning Bolt", 1)]
    public async Task LightningBolt_ToACreature_ThreeDamageDestroysAThreeToughnessCreature_NoPlayerIsHurt()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]),
            new Seat(Battlefield: ["Hill Giant", "Wurmcoil Engine"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        var engine = t.In(t.Bob, ZoneType.Battlefield, "Wurmcoil Engine");
        t.PreferTargets.Add(giant.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        giant.Zone.Should().Be(ZoneType.Graveyard, "3 damage to a 3/3 creature destroys it (CR 704.5g)");
        engine.Zone.Should().Be(ZoneType.Battlefield, "only the target is dealt damage");
        t.Bob.LifeTotal.Should().Be(20, "a creature was the target, not its controller");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Lightning Bolt", 1)]
    public async Task LightningBolt_ToAPlayer_ThreeDamage()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]),
            new Seat(Battlefield: ["Hill Giant"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var giant = t.In(t.Bob, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(17, "3 damage to a player is 3 life lost (CR 120.3a)");
        giant.Zone.Should().Be(ZoneType.Battlefield);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [Validates("Lightning Bolt", 1)]
    public async Task LightningBolt_ToAPlaneswalker_RemovesThreeLoyalty_AndTheController_IsNotHurt()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]),
            new Seat(Battlefield: ["Karn, the Great Creator"]));
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var karn = (Planeswalker)t.In(t.Bob, ZoneType.Battlefield, "Karn, the Great Creator");
        var before = karn.Loyalty;
        t.PreferTargets.Add(karn.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)));

        t.Problems.Should().BeEmpty();
        before.Should().Be(5);
        karn.Zone.Should().Be(ZoneType.Battlefield);
        karn.Loyalty.Should().Be(2, "3 damage to a planeswalker removes 3 loyalty counters (CR 120.3c)");
        t.Bob.LifeTotal.Should().Be(20, "the planeswalker, not its controller, was the target");
    }

    // ── Eidolon of the Great Revel ──────────────────────────────────────

    [Fact]
    [Validates("Eidolon of the Great Revel", 1)]
    public async Task Eidolon_ItsControllersOwnSpells_OfManaValueThreeOrLess_EachCostTheCasterTwo()
    {
        // Lightning Bolt is mana value 1 and Skewer the Critics 3 (the boundary): "3 or less".
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt", "Skewer the Critics"], Battlefield: [.. Mountains, "Eidolon of the Great Revel"]),
            new Seat());
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var skewer = t.In(t.Alice, ZoneType.Hand, "Skewer the Critics");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt), () => LiveTable.Cast(skewer)));

        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        skewer.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(14, "the two spells deal 3 damage each to Bob");
        t.Alice.LifeTotal.Should().Be(16, "Eidolon deals 2 damage to its controller for each spell cast with mana value 3 or less (CR 603.2)");
    }

    [Fact]
    [Validates("Eidolon of the Great Revel", 1)]
    public async Task Eidolon_AnOpponentsSpell_DealsTwoToThatOpponent_NotToEidolonsController()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Eidolon of the Great Revel"]),
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Mountain"]));
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Alice.Id);

        await t.RunAsync(_ => null, p => bolt.Zone == ZoneType.Hand && !t.AliceTurn && t.IsMain && t.StackCount == 0
            ? LiveTable.Cast(bolt) : null, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(18, "Eidolon deals 2 damage to the player who cast the spell, an opponent included (\"that player\")");
        t.Alice.LifeTotal.Should().Be(17, "only the Bolt's 3 damage: Eidolon's damage goes to the caster, not its controller");
    }

    [Fact]
    [Validates("Eidolon of the Great Revel", 1)]
    public async Task Eidolon_ASpellOfManaValueFour_DoesNotTrigger()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Hill Giant"], Battlefield: [.. Mountains, "Eidolon of the Great Revel"]),
            new Seat());
        var giant = t.In(t.Alice, ZoneType.Hand, "Hill Giant");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(giant)));

        t.Problems.Should().BeEmpty();
        giant.Zone.Should().Be(ZoneType.Battlefield, "Hill Giant ({3}{R}, mana value 4) was cast and resolved");
        t.Alice.LifeTotal.Should().Be(20, "a spell with mana value 4 does not trigger Eidolon");
    }

    // ── Deflecting Palm ─────────────────────────────────────────────────

    [Fact]
    [Validates("Deflecting Palm", 1)]
    public async Task DeflectingPalm_PreventsTheSourcesDamage_AndReflectsExactlyThatMuch_OnlyTheNextTime()
    {
        // Boros Charm deals 4, a different amount from the Bolt's 3, so the
        // reflected damage is the prevented amount, not a fixed number. The
        // Bolt Bob casts after it is a different source: not prevented.
        var t = LiveTable.Create(
            new Seat(Hand: ["Deflecting Palm"], Battlefield: ["Mountain", "Plains"]),
            new Seat(Hand: ["Boros Charm", "Lightning Bolt"], Battlefield: ["Mountain", "Mountain", "Plains"]));
        var palm = t.In(t.Alice, ZoneType.Hand, "Deflecting Palm");
        var charm = t.In(t.Bob, ZoneType.Hand, "Boros Charm");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.PreferTargets.Add(t.Alice.Id);
        t.ModeAnswer = 0;
        int? aliceAfterCharm = null, bobAfterCharm = null;

        GameCommand? Alice(PromptDto p) =>
            palm.Zone == ZoneType.Hand && !t.AliceTurn && t.StackCount == 1 && charm.Zone == ZoneType.Stack ? LiveTable.Cast(palm) : null;
        GameCommand? Bob(PromptDto p)
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (charm.Zone == ZoneType.Hand) return LiveTable.Cast(charm);
            if (charm.Zone == ZoneType.Graveyard && bolt.Zone == ZoneType.Hand)
            {
                aliceAfterCharm = t.Alice.LifeTotal;
                bobAfterCharm = t.Bob.LifeTotal;
                return LiveTable.Cast(bolt);
            }
            return null;
        }

        await t.RunAsync(Alice, Bob, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        palm.Zone.Should().Be(ZoneType.Graveyard, "Alice cast Deflecting Palm in response to Boros Charm");
        aliceAfterCharm.Should().Be(20, "the Charm's 4 damage to Alice is prevented");
        bobAfterCharm.Should().Be(16, "Deflecting Palm deals exactly the prevented 4 damage to the Charm's controller");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(17, "\"the next time\" a chosen source deals damage: the Bolt is another source, so its 3 damage is not prevented");
        t.Bob.LifeTotal.Should().Be(16, "nothing more is reflected for the Bolt");
    }
}
