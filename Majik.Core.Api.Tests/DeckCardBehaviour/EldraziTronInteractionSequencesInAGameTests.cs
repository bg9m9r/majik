using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4367 — the Eldrazi Tron deck's known interactions played as sequences in one game with deck-built cards:
/// Tron completed by Expedition Map, Chalice of the Void against Burn, Devourer of Destiny against Yawgmoth, and
/// Reality Smasher against Burn. The single-card lines are in the other <c>EldraziTron*InAGameTests</c> files.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EldraziTronInteractionSequencesInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    private static ActivateAbilityCommand Ability(ICard card, int index)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).ElementAt(index);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    [Fact]
    public async Task Tron_ExpeditionMapFindsTheMissingPiece_ThenTheThreeLandsPaySevenMana()
    {
        // Mine and Power Plant are in play with two Wastes for the Map's {2}; the Tower is in the library. Without it the two
        // Urza's lands make 2 mana: Reality Smasher ({4}{C}) is cast only once the Tower is found and played (2+2+3 = 7).
        var t = LiveTable.Create(
            new Seat(Hand: ["Reality Smasher"], Battlefield: ["Urza's Mine", "Urza's Power Plant", "Expedition Map", .. Wastes(2)], Library: ["Urza's Tower"]), new Seat());
        var map = t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        var tower = t.In(t.Alice, ZoneType.Library, "Urza's Tower");
        var smasher = t.In(t.Alice, ZoneType.Hand, "Reality Smasher");
        t.PreferTargets.Add(tower.InstanceId);
        bool? castableBefore = null;
        var wastes = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Wastes").Select(c => c.InstanceId).ToList();
        var mine = t.In(t.Alice, ZoneType.Battlefield, "Urza's Mine");
        var plant = t.In(t.Alice, ZoneType.Battlefield, "Urza's Power Plant");
        // Pay the Map's {2} with the Wastes, not the Urza's lands, so the Tron lands are untapped for the Smasher.
        var payments = 0;
        t.ManaAnswer = _ => payments++ == 0
            ? new ChooseManaCommand(wastes)
            : new ChooseManaCommand([mine.InstanceId, plant.InstanceId, tower.InstanceId]);
        await t.RunAsync(t.InMain(
            () => { castableBefore = t.Prompts.Last().LegalActions?.CastableCardIds.Contains(smasher.InstanceId); return Ability(map, 0); },
            () => new PlayLandCommand(tower.InstanceId),
            () => LiveTable.Cast(smasher)));
        t.Problems.Should().BeEmpty();
        castableBefore.Should().BeFalse("with Mine and Power Plant alone the Smasher's five mana are not there");
        tower.Zone.Should().Be(ZoneType.Battlefield, "the Map fetched the Tower and it was played");
        smasher.Zone.Should().Be(ZoneType.Battlefield, "Mine {C}{C} + Power Plant {C}{C} + Tower {C}{C}{C} with all three in play");
    }

    [Fact]
    public async Task ChaliceAtOne_AgainstBurn_CountersTheirBolt_ButNotTheirCharm()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Chalice of the Void"], Battlefield: Wastes(2)),
            new Seat(Hand: ["Lightning Bolt", "Boros Charm"], Battlefield: ["Mountain", "Mountain", "Plains"]));
        var chalice = t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        var charm = t.In(t.Bob, ZoneType.Hand, "Boros Charm");
        t.PreferTargets.Add(t.Alice.Id);
        t.ModeAnswer = 0;
        var cast = 0;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, 1)), p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (cast == 0) { cast = 1; return LiveTable.Cast(bolt); }
            if (cast == 1 && bolt.Zone == ZoneType.Graveyard) { cast = 2; return LiveTable.Cast(charm); }
            return null;
        }, maxTurns: 2);
        t.Problems.Should().BeEmpty();
        cast.Should().Be(2);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        charm.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(16, "Lightning Bolt (mana value 1) was countered; Boros Charm (mana value 2) dealt its 4");
    }

    [Fact]
    public async Task DevourerOfDestiny_AgainstYawgmoth_ExilesYawgmoth_WhenItIsCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Devourer of Destiny"], Battlefield: Wastes(7)),
            new Seat(Battlefield: ["Yawgmoth, Thran Physician", "Agatha's Soul Cauldron", "Forest"]));
        var devourer = t.In(t.Alice, ZoneType.Hand, "Devourer of Destiny");
        var yawgmoth = t.In(t.Bob, ZoneType.Battlefield, "Yawgmoth, Thran Physician");
        var cauldron = t.In(t.Bob, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        t.YesNoAnswer = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(devourer)));
        t.Problems.Should().BeEmpty();
        var offered = t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.Candidates is { Count: > 0 } && p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
            .SelectMany(p => p.Candidates!).Select(c => c.Name).ToList();
        offered.Should().Contain("Yawgmoth, Thran Physician");
        offered.Should().NotContain(["Agatha's Soul Cauldron", "Forest"], "the Cauldron is a colorless artifact and Forest a land");
        yawgmoth.Zone.Should().Be(ZoneType.Exile, "the cast trigger resolves before the Devourer");
        cauldron.Zone.Should().Be(ZoneType.Battlefield);
        devourer.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task RealitySmasher_AgainstBurn_AttacksWithHaste_AndAGoblinGuideThatBlocksDies()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Reality Smasher"], Battlefield: Wastes(5)), new Seat(Battlefield: ["Goblin Guide"]));
        var smasher = t.In(t.Alice, ZoneType.Hand, "Reality Smasher");
        var guide = t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.Attack.Add(smasher.InstanceId);
        t.Blocks.Add((guide.InstanceId, smasher.InstanceId));
        await t.RunAsync(t.InMain(() => LiveTable.Cast(smasher)));
        t.Problems.Should().BeEmpty();
        guide.Zone.Should().Be(ZoneType.Graveyard);
        smasher.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(17, "5 trample damage: 2 lethal to the 2/2 Goblin Guide, 3 through (CR 702.19b)");
    }
}
