using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3928 — CR 400.7: an object that moves from one zone to another becomes a
/// new object with no memory of its previous existence. An effect a resolved
/// spell or ability created for a permanent (CR 611.2) does not follow the
/// card back; marked damage and "this turn" restrictions stay with the old
/// object. A token, a copy and a transformed permanent do not change zones,
/// so they keep their effects. Real games through <see cref="GameFacade"/>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EffectsEndWhenTheObjectChangesZonesInAGameTests
{
    [Fact]
    public async Task Dismember_OnYoungWolf_UndyingReturnsItAsATwoTwo_ThatSurvives()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dismember"], Battlefield: ["Swamp", "Swamp", "Swamp"]),
            new Seat(Battlefield: ["Young Wolf"]));
        var wolf = (Creature)t.In(t.Bob, ZoneType.Battlefield, "Young Wolf");
        var dismember = t.In(t.Alice, ZoneType.Hand, "Dismember");
        t.PreferTargets.Add(wolf.InstanceId);
        var swamps = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Swamp").Select(c => c.InstanceId).ToArray();
        t.ManaAnswer = _ => new ChooseManaCommand(swamps);

        (int, int)? pt = null;
        ZoneType? zone = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(dismember),
            () => { zone = wolf.Zone; var c = t.Facade.ContinuousEffects.Compute(wolf); pt = (c.Power, c.Toughness); return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        dismember.Zone.Should().Be(ZoneType.Graveyard);
        zone.Should().Be(ZoneType.Battlefield, "undying returned it, and the -5/-5 belongs to the creature that died (CR 400.7)");
        pt.Should().Be((2, 2), "a 1/1 with a +1/+1 counter, measured this turn, while Dismember's effect would still last");
    }

    [Fact]
    public async Task GiantGrowth_ThenEphemerate_TheReturnedCreatureIsNotPumped()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Giant Growth", "Ephemerate"], Battlefield: ["Grizzly Bears", "Forest", "Plains"]),
            new Seat());
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var growth = t.In(t.Alice, ZoneType.Hand, "Giant Growth");
        var ephemerate = t.In(t.Alice, ZoneType.Hand, "Ephemerate");
        t.PreferTargets.Add(bears.InstanceId);
        (int, int)? pumped = null, after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(growth),
            () => { var p = t.Facade.ContinuousEffects.Compute(bears); pumped = (p.Power, p.Toughness); return LiveTable.Cast(ephemerate); },
            () => { var p = t.Facade.ContinuousEffects.Compute(bears); after = (p.Power, p.Toughness); return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        pumped.Should().Be((5, 5), "Giant Growth resolved on the Bears");
        bears.Zone.Should().Be(ZoneType.Battlefield, "Ephemerate returned it");
        after.Should().Be((2, 2), "the returned Bears is a new object; Giant Growth applied to the old one");
    }

    [Fact]
    public async Task GiantGrowth_FlickeredInResponse_DoesNotPumpTheReturnedCreature()
    {
        // The leak in the player's favour: the pump must not land on the new object.
        var t = LiveTable.Create(
            new Seat(Hand: ["Giant Growth", "Ephemerate"], Battlefield: ["Grizzly Bears", "Forest", "Plains"]),
            new Seat());
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var growth = t.In(t.Alice, ZoneType.Hand, "Giant Growth");
        var ephemerate = t.In(t.Alice, ZoneType.Hand, "Ephemerate");
        t.PreferTargets.Add(bears.InstanceId);
        var step = 0;
        (int, int)? after = null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (step == 0 && t.StackCount == 0) { step++; return LiveTable.Cast(growth); }
            if (step == 1 && t.StackCount == 1) { step++; return LiveTable.Cast(ephemerate); }
            if (step == 2 && t.StackCount == 0)
            {
                step++;
                var c = t.Facade.ContinuousEffects.Compute(bears);
                after = (c.Power, c.Toughness);
            }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        step.Should().Be(3);
        growth.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        after.Should().Be((2, 2), "its target became a new object, so Giant Growth did nothing (CR 608.2b, 400.7)");
    }

    [Fact]
    public async Task DamageMarked_ThenEphemerate_TheReturnedCreatureHasNoDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shock", "Ephemerate"], Battlefield: ["Hill Giant", "Mountain", "Plains"]),
            new Seat());
        var giant = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);
        int? damaged = null, after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock")),
            () => { damaged = giant.Damage; return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate")); },
            () => { after = giant.Damage; return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        damaged.Should().Be(2);
        giant.Zone.Should().Be(ZoneType.Battlefield);
        after.Should().Be(0, "damage is marked on an object; the returned Giant is a new one (CR 120.3, 400.7)");
    }

    // Refused while eternalize is never offered (#4863); runs as written once it is.
    [Fact]
    public Task CantBlockThisTurn_ThenEphemerate_TheReturnedCreatureCanBlock() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Earthshaker Khenra", CantBlockThisTurn_ThenEphemerate_TheReturnedCreatureCanBlock_WhenCast);

    private async Task CantBlockThisTurn_ThenEphemerate_TheReturnedCreatureCanBlock_WhenCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Earthshaker Khenra", "Ephemerate"], Battlefield: ["Grizzly Bears", "Mountain", "Mountain", "Plains"]),
            new Seat());
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        bool? restricted = null, after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Earthshaker Khenra")),
            () =>
            {
                restricted = t.Facade.ContinuousEffects.HasRestriction(bears, CombatRestriction.CannotBlock);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate"));
            },
            () => { after = t.Facade.ContinuousEffects.HasRestriction(bears, CombatRestriction.CannotBlock); return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        restricted.Should().BeTrue("Earthshaker Khenra's trigger resolved on the Bears: it can't block this turn");
        bears.Zone.Should().Be(ZoneType.Battlefield, "Ephemerate returned it");
        after.Should().BeFalse("the returned Bears is a new object, which can block (CR 400.7)");
    }

    [Fact]
    public async Task GiantGrowth_OnAToken_LastsTheTurn_WhileOtherObjectsMove()
    {
        // A token made in the game (Malevolent Rumble's Eldrazi Spawn) is the
        // same object all turn: its pump stays while another creature is flickered.
        var t = LiveTable.Create(
            new Seat(Hand: ["Malevolent Rumble", "Giant Growth", "Ephemerate"], Battlefield: ["Grizzly Bears", "Forest", "Forest", "Forest", "Plains"]),
            new Seat());
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        (int, int)? pumped = null, after = null;
        Creature? spawn = null;
        // Pay with lands only, so the Spawn is not sacrificed for mana.
        t.ManaAnswer = p =>
        {
            var lands = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Where(l => !l.IsTapped).ToList();
            var need = p.ManaPayment!.SourceName == "Ephemerate" ? lands.Where(l => l.Name == "Plains") : lands.Where(l => l.Name == "Forest");
            return new ChooseManaCommand(need.Take(p.ManaPayment.SourceName == "Malevolent Rumble" ? 2 : 1).Select(l => l.InstanceId).ToList());
        };

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Malevolent Rumble")),
            () =>
            {
                spawn = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().First(c => c.IsToken);
                t.PreferTargets.Add(spawn.InstanceId);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Giant Growth"));
            },
            () =>
            {
                var c = t.Facade.ContinuousEffects.Compute(spawn!);
                pumped = (c.Power, c.Toughness);
                t.PreferTargets.Clear();
                t.PreferTargets.Add(bears.InstanceId);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate"));
            },
            () => { var c = t.Facade.ContinuousEffects.Compute(spawn!); after = (c.Power, c.Toughness); return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        pumped.Should().Be((3, 4), "Giant Growth resolved on the Spawn");
        bears.Zone.Should().Be(ZoneType.Battlefield, "Ephemerate flickered the Bears");
        spawn!.Zone.Should().Be(ZoneType.Battlefield);
        after.Should().Be((3, 4), "the token is the same object all turn");
    }

    // Refused while a game builds Phantasmal Image with less than its factory gives (#4789, #4887); runs as written once it is built in full.
    [Fact]
    public Task PhantasmalImage_CopyingBears_IsATwoTwoIllusionBears() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Phantasmal Image", PhantasmalImage_CopyingBears_IsATwoTwoIllusionBears_WhenCast);

    private async Task PhantasmalImage_CopyingBears_IsATwoTwoIllusionBears_WhenCast()
    {
        // An effect created for a card as it enters (enters as a copy) applies
        // to the permanent it becomes.
        var t = LiveTable.Create(
            new Seat(Hand: ["Phantasmal Image"], Battlefield: ["Grizzly Bears", "Island", "Island"]),
            new Seat());
        var image = (Creature)t.In(t.Alice, ZoneType.Hand, "Phantasmal Image");
        t.PreferNames.Add("Grizzly Bears");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(image)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        image.Zone.Should().Be(ZoneType.Battlefield);
        var pt = t.Facade.ContinuousEffects.Compute(image);
        (pt.Power, pt.Toughness).Should().Be((2, 2), "it entered as a copy of Grizzly Bears");
    }

    [Fact]
    public async Task GiantGrowth_OnDelver_KeepsTheBonus_WhenItTransforms()
    {
        // Transforming is not a zone change (CR 712.18): the pump stays.
        var t = LiveTable.Create(
            new Seat(Hand: ["Giant Growth"], Battlefield: ["Delver of Secrets", "Forest"]),
            new Seat());
        var delver = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Delver of Secrets");
        t.PreferTargets.Add(delver.InstanceId);
        (int, int)? after = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Giant Growth")),
            () =>
            {
                ((Card)delver).MdfcState!.Transform();
                var c = t.Facade.ContinuousEffects.Compute(delver);
                after = (c.Power, c.Toughness);
                return null;
            }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        after.Should().Be((6, 5), "Insectile Aberration 3/2 with Giant Growth's +3/+3");
    }
}
