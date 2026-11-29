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

        await t.RunAsync(t.InMain(() => LiveTable.Cast(dismember)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        dismember.Zone.Should().Be(ZoneType.Graveyard);
        wolf.Zone.Should().Be(ZoneType.Battlefield, "undying returned it, and the -5/-5 belongs to the creature that died (CR 400.7)");
        var pt = t.Facade.ContinuousEffects.Compute(wolf);
        (pt.Power, pt.Toughness).Should().Be((2, 2), "a 1/1 with a +1/+1 counter");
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
        (int, int)? pumped = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(growth),
            () => { var p = t.Facade.ContinuousEffects.Compute(bears); pumped = (p.Power, p.Toughness); return LiveTable.Cast(ephemerate); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        pumped.Should().Be((5, 5), "Giant Growth resolved on the Bears");
        bears.Zone.Should().Be(ZoneType.Battlefield, "Ephemerate returned it");
        var pt = t.Facade.ContinuousEffects.Compute(bears);
        (pt.Power, pt.Toughness).Should().Be((2, 2), "the returned Bears is a new object; Giant Growth applied to the old one");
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

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (step == 0 && t.StackCount == 0) { step++; return LiveTable.Cast(growth); }
            if (step == 1 && t.StackCount == 1) { step++; return LiveTable.Cast(ephemerate); }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        step.Should().Be(2);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        var pt = t.Facade.ContinuousEffects.Compute(bears);
        (pt.Power, pt.Toughness).Should().Be((2, 2), "its target became a new object, so Giant Growth did nothing (CR 608.2b, 400.7)");
    }

    [Fact]
    public async Task DamageMarked_ThenEphemerate_TheReturnedCreatureHasNoDamage()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shock", "Ephemerate"], Battlefield: ["Hill Giant", "Mountain", "Plains"]),
            new Seat());
        var giant = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(giant.InstanceId);
        int? damaged = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock")),
            () => { damaged = giant.Damage; return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate")); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        damaged.Should().Be(2);
        giant.Zone.Should().Be(ZoneType.Battlefield);
        giant.Damage.Should().Be(0, "damage is marked on an object; the returned Giant is a new one (CR 120.3, 400.7)");
    }

    [Fact]
    public async Task CantBlockThisTurn_ThenEphemerate_TheReturnedCreatureCanBlock()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Ephemerate"], Battlefield: ["Sandstorm Verge", "Grizzly Bears", "Plains", "Plains", "Plains", "Plains"]),
            new Seat());
        var verge = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Sandstorm Verge");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        bool? restricted = null;
        var cantBlock = verge.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);

        await t.RunAsync(t.InMain(
            () => new ActivateAbilityCommand(verge.InstanceId, cantBlock.Id),
            () =>
            {
                restricted = t.Facade.ContinuousEffects.HasRestriction(bears, CombatRestriction.CannotBlock);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate"));
            }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        restricted.Should().BeTrue("Sandstorm Verge's ability resolved on the Bears");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        t.Facade.ContinuousEffects.HasRestriction(bears, CombatRestriction.CannotBlock)
            .Should().BeFalse("the returned Bears is a new object (CR 400.7)");
    }

    [Fact]
    public async Task GiantGrowth_OnAToken_LastsTheTurn_WhileOtherObjectsMove()
    {
        // A token never changes zones on the battlefield: its pump stays.
        var t = LiveTable.Create(
            new Seat(Hand: ["Giant Growth", "Ephemerate"], Battlefield: ["Grizzly Bears", "Forest", "Plains"]),
            new Seat());
        var spawn = (Creature)TokenFactory.CreateEldraziSpawn(t.Alice);
        if (spawn.Zone != ZoneType.Battlefield) t.PlaceBuilt(t.Alice, spawn);
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(spawn.InstanceId);
        t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Giant Growth")),
            () => { t.PreferTargets.Remove(spawn.InstanceId); return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Ephemerate")); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var pt = t.Facade.ContinuousEffects.Compute(spawn);
        (pt.Power, pt.Toughness).Should().Be((3, 4), "the token is the same object all turn");
    }

    [Fact]
    public async Task PhantasmalImage_CopyingBears_IsATwoTwoIllusionBears()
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
        var transformed = false;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Giant Growth")),
            () => { ((Card)delver).MdfcState!.Transform(); transformed = true; return null; }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        transformed.Should().BeTrue();
        var pt = t.Facade.ContinuousEffects.Compute(delver);
        (pt.Power, pt.Toughness).Should().Be((6, 5), "Insectile Aberration 3/2 with Giant Growth's +3/+3");
    }
}
