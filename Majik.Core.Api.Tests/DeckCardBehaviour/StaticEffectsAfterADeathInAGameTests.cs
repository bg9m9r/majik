using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3805 — a permanent leaving the battlefield must not end a static ability's
/// effect that only does not apply at that moment. CR 611.3a: a static
/// ability's effect applies whenever its source is on the battlefield and any
/// stated condition is true; a condition false now can be true later, and a
/// card that has not entered yet still has its static abilities when it does.
/// It ends with its source object (CR 400.7): a card that leaves and returns
/// has its static ability once, not twice and not never.
/// </summary>
public class StaticEffectsAfterADeathInAGameTests
{
    /// <summary>
    /// CR 611.3a, 207.2c (delirium) — Dragon's Rage Channeler without delirium
    /// sees a creature die, then gets delirium: it is a 3/3 flier from then on.
    /// </summary>
    [Fact]
    public async Task DragonsRageChanneler_GetsDelirium_AfterACreatureDiedWithoutIt()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Lightning Bolt", "Lightning Bolt"],
                Battlefield: ["Mountain", "Mountain", "Dragon's Rage Channeler", "Ornithopter"],
                Graveyard: ["Forest", "Lightning Bolt"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var drc = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Dragon's Rage Channeler");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var thopter = t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
        var bolts = t.Alice.Zones.Hand.GetCards().Where(c => c.Name == "Lightning Bolt").ToList();
        var sawDeathWithoutDelirium = false;

        await t.RunAsync(t.InMain(
            () => Target(t, bears, LiveTable.Cast(bolts[0])),
            () =>
            {
                // The Bears died while Alice's graveyard held a land and an instant only.
                sawDeathWithoutDelirium = bears.Zone == ZoneType.Graveyard && drc.GetPower() == 1;
                return Target(t, thopter, LiveTable.Cast(bolts[1]));
            }));

        t.Problems.Should().BeEmpty();
        sawDeathWithoutDelirium.Should().BeTrue("control: the Bears died before delirium");
        thopter.Zone.Should().Be(ZoneType.Graveyard, "land, instant, artifact and creature give delirium");
        drc.GetPower().Should().Be(3, "CR 611.3a: delirium now holds, so DRC gets +2/+2");
        drc.GetToughness().Should().Be(3);
        drc.HasEffectiveKeyword("Flying").Should().BeTrue();
    }

    /// <summary>
    /// CR 611.3a, 301.5 — Bonesplitter's "equipped creature gets +2/+0" is a
    /// static ability of the Equipment. A creature dying before Bonesplitter is
    /// cast must not end it.
    /// </summary>
    [Fact]
    [Majik.Core.Api.Tests.DeckValidation.ProvesKeywordMechanism("equip", "Bonesplitter", "Equip")]
    public async Task Bonesplitter_CastAfterACreatureDied_GivesTheEquippedCreaturePlusTwo()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Lightning Bolt", "Bonesplitter"],
                Battlefield: ["Mountain", "Mountain", "Mountain", "Memnite"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var memnite = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var splitter = t.In(t.Alice, ZoneType.Hand, "Bonesplitter");

        await t.RunAsync(t.InMain(
            () => Target(t, bears, LiveTable.Cast(bolt)),
            () => LiveTable.Cast(splitter),
            () => Target(t, memnite, Equip(splitter))));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        ((Permanent)splitter).AttachedTo.Should().BeSameAs(memnite);
        memnite.GetPower().Should().Be(3, "Memnite is 1/1; equipped with Bonesplitter it gets +2/+0");
    }

    /// <summary>
    /// CR 400.7, 611.3a — Bonesplitter bounced and recast is a new object with
    /// the same static ability: re-equipped, Memnite gets +2/+0 once (3/1), not
    /// twice and not never, and one Bonesplitter effect is registered.
    /// </summary>
    [Fact]
    public async Task Bonesplitter_BouncedAndRecast_GivesPlusTwoOnce()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Bonesplitter", "Boomerang"],
                Battlefield: ["Island", "Island", "Island", "Island", "Island", "Island", "Memnite"]),
            new Seat());
        var memnite = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var splitter = t.In(t.Alice, ZoneType.Hand, "Bonesplitter");
        var boomerang = t.In(t.Alice, ZoneType.Hand, "Boomerang");
        var bounced = false;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(splitter),
            () => Target(t, memnite, Equip(splitter)),
            () => Target(t, splitter, LiveTable.Cast(boomerang)),
            () => { bounced = splitter.Zone == ZoneType.Hand && memnite.GetPower() == 1; return LiveTable.Cast(splitter); },
            () => Target(t, memnite, Equip(splitter))));

        t.Problems.Should().BeEmpty();
        bounced.Should().BeTrue("control: Boomerang returned Bonesplitter and Memnite lost the bonus");
        ((Permanent)splitter).AttachedTo.Should().BeSameAs(memnite);
        memnite.GetPower().Should().Be(3, "the bonus applies once");
        EffectsFrom(t, splitter).Should().HaveCount(1);
    }

    /// <summary>
    /// CR 400.7, 611.3a — Dragon's Rage Channeler with delirium, bounced by
    /// Boomerang and recast, is a new object that is a 3/3 flier: its static
    /// ability applies once, and the old object's effects are gone. (Flicker
    /// spells leave the creature in exile in a real game today, #3741.)
    /// </summary>
    [Fact]
    public async Task DragonsRageChanneler_BouncedAndRecast_HasItsDeliriumBonusOnce()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Boomerang"],
                Battlefield: ["Island", "Island", "Mountain", "Dragon's Rage Channeler"],
                Graveyard: ["Forest", "Lightning Bolt", "Ornithopter"]),
            new Seat());
        var drc = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Dragon's Rage Channeler");
        var boomerang = t.In(t.Alice, ZoneType.Hand, "Boomerang");
        int before = 0;
        var bounced = false;

        await t.RunAsync(t.InMain(
            () => { before = EffectsFrom(t, drc).Count; return Target(t, drc, LiveTable.Cast(boomerang)); },
            () => { bounced = drc.Zone == ZoneType.Hand; return LiveTable.Cast(drc); }));

        t.Problems.Should().BeEmpty();
        bounced.Should().BeTrue("control: Boomerang returned DRC to its owner's hand");
        drc.Zone.Should().Be(ZoneType.Battlefield);
        drc.GetPower().Should().Be(3, "delirium: +2/+2 once, not +4/+4");
        drc.GetToughness().Should().Be(3);
        drc.HasEffectiveKeyword("Flying").Should().BeTrue();
        before.Should().BeGreaterThan(0);
        EffectsFrom(t, drc).Should().HaveCount(before, "the old object's effects left with it");
    }

    /// <summary>
    /// CR 611.3a — a card that never enters leaves nothing that applies:
    /// Bonesplitter starting in the graveyard gives Memnite nothing after a
    /// creature dies (its static ability works only on the battlefield).
    /// </summary>
    [Fact]
    public async Task Bonesplitter_ThatNeverEntered_GivesNothing()
    {
        var t = LiveTable.Create(
            new Seat(
                Hand: ["Lightning Bolt"],
                Battlefield: ["Mountain", "Memnite"],
                Graveyard: ["Bonesplitter"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var memnite = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Memnite");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var splitter = t.In(t.Alice, ZoneType.Graveyard, "Bonesplitter");

        await t.RunAsync(t.InMain(() => Target(t, bears, LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Lightning Bolt")))));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        memnite.GetPower().Should().Be(1);
        EffectsFrom(t, splitter).Should().OnlyContain(e => !e.IsActive());
    }

    /// <summary>
    /// The bot's look-ahead sees what the live game sees: a clone taken while
    /// Dragon's Rage Channeler lacks delirium keeps its static ability, so in
    /// the clone it becomes a 3/3 flier once delirium holds (CR 611.3a).
    /// </summary>
    [Fact]
    public void Clone_OfDragonsRageChannelerWithoutDelirium_GetsTheBonusWhenDeliriumHolds()
    {
        var t = LiveTable.Create(
            new Seat(
                Battlefield: ["Mountain", "Dragon's Rage Channeler"],
                Graveyard: ["Forest", "Lightning Bolt"],
                Library: ["Ornithopter"]),
            new Seat());
        var drc = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Dragon's Rage Channeler");
        var thopter = t.In(t.Alice, ZoneType.Library, "Ornithopter");
        drc.GetPower().Should().Be(1, "control: no delirium yet");

        var clone = GameStateCloner.Clone(new[] { t.Alice, t.Bob });
        var clonedDrc = (Creature)clone.CardMap[drc.InstanceId];
        var clonedThopter = clone.CardMap[thopter.InstanceId];
        var clonedAlice = clone.PlayerMap[t.Alice];
        clonedAlice.Zones.Library.RemoveCard(clonedThopter);
        clonedAlice.Zones.Graveyard.AddCard(clonedThopter);
        clonedThopter.SetZone(ZoneType.Graveyard);

        clonedDrc.GetPower().Should().Be(3, "the clone kept the static ability whose condition was false");
        clonedDrc.HasEffectiveKeyword("Flying").Should().BeTrue();
        drc.GetPower().Should().Be(1, "the live game is untouched");
    }

    private static GameCommand Target(LiveTable t, ICard target, GameCommand command)
    {
        t.PreferTargets.Clear();
        t.PreferTargets.Add(target.InstanceId);
        return command;
    }

    private static GameCommand Equip(ICard equipment)
    {
        var equip = ((Permanent)equipment).EffectiveAbilities.OfType<IActivatedAbility>()
            .First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(equipment.InstanceId, equip.Id);
    }

    private static List<ContinuousEffect> EffectsFrom(LiveTable t, ICard source) =>
        t.Facade.ContinuousEffects.RegisteredEffects
            .Where(e => e is StaticAbilityEffect s && ReferenceEquals(s.StaticSource, source))
            .ToList();
}
