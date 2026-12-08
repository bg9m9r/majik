using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3973 / #4037 — CR 111.4, 111.1: a token is a permanent like any other. It
/// has the characteristics the effect that made it gives, and pumps, -X/-X,
/// "can't block", Equipment, anthems and copy effects affect it the same way
/// they affect a card. A token that leaves the battlefield ceases to exist
/// (CR 111.7, 704.5d), and it dies like any creature (CR 700.4), so "dies"
/// triggers see it. These are real games through <see cref="GameFacade"/>.
/// Each token is made in the game by a card: Malevolent Rumble's Eldrazi
/// Spawn, Orcish Bowmasters' Orc Army, Grist's Insect, and a Cackling
/// Counterpart copy.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class GameMadeTokensInAGameTests
{
    private static Creature Spawn(LiveTable t, Players.Player p) =>
        p.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken && c.Name.Contains("Spawn"));

    private static GameCommand Target(LiveTable t, ICard target, GameCommand command)
    {
        t.PreferTargets.Clear();
        t.PreferTargets.Add(target.InstanceId);
        return command;
    }

    /// <summary>Pay with lands only, so a Spawn is never sacrificed for mana.</summary>
    private static void LandsOnly(LiveTable t) => t.ManaAnswer = _ => null;

    [Fact]
    public async Task MutagenicGrowth_OnASpawn_ItIsTwoThree()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Rumble", "Mutagenic Growth"], Battlefield: ["Forest", "Forest", "Forest"]),
            new Seat());
        LandsOnly(t);
        Creature? spawn = null;
        (int?, int?)? shown = null;
        (int, int)? pt = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble")),
            () => { spawn = Spawn(t, t.Alice); return Target(t, spawn, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Mutagenic Growth"))); },
            () =>
            {
                var card = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id)
                    .Battlefield.Cards.Single(c => c.InstanceId == spawn!.InstanceId);
                shown = (card.Power, card.Toughness);
                pt = (spawn!.GetPower(), spawn.GetToughness());
                return null;
            }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        spawn.Should().NotBeNull();
        spawn!.ActiveEffects.Should().BeSameAs(t.Facade.ContinuousEffects, "a game-made token reads the game's layers");
        pt.Should().Be((2, 3), "the 0/1 Spawn got +2/+2 until end of turn");
        shown.Should().Be(((int?)2, (int?)3), "the client sees the pumped token");
    }

    [Fact]
    public async Task Dismember_OnASpawn_ItDies_AndTheTokenCeasesToExist()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Rumble", "Dismember"], Battlefield: ["Forest", "Forest", "Swamp", "Swamp", "Swamp"]),
            new Seat());
        LandsOnly(t);
        Creature? spawn = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble")),
            () => { spawn = Spawn(t, t.Alice); return Target(t, spawn, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Dismember"))); }),
            maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.In(t.Alice, ZoneType.Graveyard, "Dismember").Should().NotBeNull();
        spawn.Should().NotBeNull();
        t.Alice.Zones.Battlefield.ContainsCard(spawn!).Should().BeFalse("-5/-5 made the 0/1 Spawn's toughness 0 or less (CR 704.5f)");
        foreach (var zone in new[] { ZoneType.Graveyard, ZoneType.Exile, ZoneType.Hand, ZoneType.Library })
            t.Alice.Zones.GetZone(zone).ContainsCard(spawn).Should().BeFalse($"a token that left the battlefield ceases to exist (CR 704.5d), not in {zone}");
    }

    // Refused while eternalize is never offered (#4863); runs as written once it is.
    [Fact]
    public Task EarthshakerKhenra_OnASpawn_ItCantBlockThisTurn() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Earthshaker Khenra", EarthshakerKhenra_OnASpawn_ItCantBlockThisTurn_WhenCast);

    private async Task EarthshakerKhenra_OnASpawn_ItCantBlockThisTurn_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Rumble", "Earthshaker Khenra"], Battlefield: ["Forest", "Forest", "Mountain", "Mountain"]),
            new Seat());
        LandsOnly(t);
        Creature? spawn = null;
        bool? restricted = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble")),
            () => { spawn = Spawn(t, t.Alice); return Target(t, spawn, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Earthshaker Khenra"))); },
            () => { restricted = t.Facade.ContinuousEffects.HasRestriction(spawn!, CombatRestriction.CannotBlock); return null; }),
            maxTurns: 1);

        t.Problems.Should().BeEmpty();
        restricted.Should().BeTrue("Earthshaker Khenra's trigger resolved on the Spawn: it can't block this turn");
    }

    [Fact]
    public async Task Bonesplitter_EquippedToASpawn_ItGetsPlusTwo()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Rumble", "Bonesplitter"], Battlefield: ["Forest", "Forest", "Forest", "Forest"]),
            new Seat());
        LandsOnly(t);
        Creature? spawn = null;
        var splitter = t.In(t.Alice, ZoneType.Hand, "Bonesplitter");

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble")),
            () => { spawn = Spawn(t, t.Alice); return LiveTable.Cast(splitter); },
            () =>
            {
                var equip = ((Permanent)splitter).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
                return Target(t, spawn!, new ActivateAbilityCommand(splitter.InstanceId, equip.Id));
            }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        ((Permanent)splitter).AttachedTo.Should().BeSameAs(spawn, "Bonesplitter was attached to the token (CR 702.6)");
        spawn!.GetPower().Should().Be(2, "the 0/1 Spawn equipped with Bonesplitter gets +2/+0");
    }

    [Fact]
    public async Task IntangibleVirtue_ASpawnMadeAfterIt_GetsPlusOne_AndVigilance()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Rumble"], Battlefield: ["Intangible Virtue", "Forest", "Forest"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        LandsOnly(t);
        Creature? spawn = null;
        CardSnapshotDto? shown = null;
        (int, int)? pt = null;
        bool? vigilance = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble")),
            () =>
            {
                spawn = Spawn(t, t.Alice);
                shown = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id)
                    .Battlefield.Cards.Single(c => c.InstanceId == spawn.InstanceId);
                pt = (spawn.GetPower(), spawn.GetToughness());
                vigilance = Majik.Core.Combat.CombatAbilities.HasVigilance(spawn);
                return null;
            }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        pt.Should().Be((1, 2), "creature tokens you control get +1/+1");
        vigilance.Should().BeTrue("and have vigilance");
        (shown!.Power, shown.Toughness).Should().Be(((int?)1, (int?)2), "the client sees the anthem on the token");
        var bears = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        (bears.GetPower(), bears.GetToughness()).Should().Be((2, 2), "the nontoken Bears of another player are not affected");
    }

    [Fact]
    public async Task BloodArtist_ASpawnDies_ItTriggers()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Rumble", "Shock"], Battlefield: ["Blood Artist", "Forest", "Forest", "Mountain"]),
            new Seat());
        LandsOnly(t);
        Creature? spawn = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble")),
            () => { spawn = Spawn(t, t.Alice); return Target(t, spawn, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"))); },
            () => { t.PreferTargets.Clear(); return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Battlefield.ContainsCard(spawn!).Should().BeFalse("Shock killed the Spawn");
        t.Bob.LifeTotal.Should().Be(19, "Blood Artist: a creature died, so target player loses 1 life (CR 700.4: a token dies too)");
        t.Alice.LifeTotal.Should().Be(21, "and Alice gains 1 life");
    }

    [Fact]
    public async Task CacklingCounterpart_TheTokenCopy_IsPumpedByGiantGrowth()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cackling Counterpart", "Giant Growth"], Battlefield: ["Grizzly Bears", "Island", "Island", "Island", "Forest"]),
            new Seat());
        LandsOnly(t);
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        Creature? copy = null;
        (int, int)? pt = null, orig = null;

        await t.RunAsync(t.InMain(
            () => Target(t, bears, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart"))),
            () =>
            {
                copy = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken);
                return Target(t, copy, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Giant Growth")));
            },
            () => { pt = (copy!.GetPower(), copy.GetToughness()); orig = (bears.GetPower(), bears.GetToughness()); return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        copy.Should().NotBeNull("Cackling Counterpart made a token copy of the Bears");
        copy!.GetEffectiveName().Should().Be("Grizzly Bears", "a token copy has the copied card's name (CR 707.2)");
        pt.Should().Be((5, 5), "the 2/2 copy got +3/+3");
        orig.Should().Be((2, 2), "the original is not pumped");
    }

    [Fact]
    public async Task OrcishBowmasters_TheOrcArmy_IsPumpedByGiantGrowth()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Orcish Bowmasters", "Giant Growth"], Battlefield: ["Swamp", "Swamp", "Forest"]),
            new Seat());
        LandsOnly(t);
        Creature? army = null;
        (int, int)? pt = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Orcish Bowmasters")),
            () =>
            {
                army = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken);
                return Target(t, army, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Giant Growth")));
            },
            () => { pt = (army!.GetPower(), army.GetToughness()); return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        army.Should().NotBeNull("amass Orcs 1 made a 0/0 Orc Army with a +1/+1 counter");
        pt.Should().Be((4, 4), "the 1/1 Army got +3/+3");
    }

    [Fact]
    public async Task Grist_TheInsectToken_IsPumpedByGiantGrowth()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Giant Growth"], Battlefield: ["Grist, the Hunger Tide", "Forest"]),
            new Seat());
        LandsOnly(t);
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grist, the Hunger Tide");
        Creature? insect = null;
        (int, int)? pt = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!sent)
            {
                sent = true;
                var plus = grist.Abilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == 1);
                return new ActivateLoyaltyAbilityCommand(grist.InstanceId, plus.Id);
            }
            if (insect is null)
            {
                insect = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().FirstOrDefault(c => c.IsToken);
                if (insect is not null) return Target(t, insect, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Giant Growth")));
            }
            else if (pt is null) pt = (insect.GetPower(), insect.GetToughness());
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        insect.Should().NotBeNull("Grist's +1 made a 1/1 Insect");
        pt.Should().Be((4, 4), "the 1/1 Insect got +3/+3");
    }
}
