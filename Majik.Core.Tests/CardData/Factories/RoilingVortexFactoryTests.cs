using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Tests.Helpers;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for Roiling Vortex (Zendikar Rising, {1}{R}).
///
/// Oracle:
///   "At the beginning of each player's upkeep, this enchantment deals 1
///    damage to them.
///    Whenever a player casts a spell, if no mana was spent to cast that
///    spell, this enchantment deals 5 damage to that player.
///    {R}: Your opponents can't gain life this turn."
///
/// The in-game proofs are in Majik.Core.Api.Tests (LifeGainReplacementsInAGameTests).
/// </summary>
[Trait("Color", "R")]
public class RoilingVortexFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    [Fact]
    public void Create_HasEnchantmentShape_RedCost()
    {
        var vortex = RoilingVortexFactory.Create(_alice);

        vortex.Should().BeOfType<Enchantment>();
        vortex.Name.Should().Be("Roiling Vortex");
        vortex.ManaCost.Should().Be("{1}{R}");
        vortex.Owner.Should().BeSameAs(_alice);
        vortex.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void Create_HasTwoTriggers_AndTheRActivation()
    {
        var vortex = RoilingVortexFactory.Create(_alice);

        vortex.Abilities.OfType<TriggeredAbility>().Should().HaveCount(2);
        vortex.Abilities.OfType<ActivatedAbility>().Should().ContainSingle()
            .Which.Costs.OfType<ManaCostCost>().Should().ContainSingle();
    }

    [Fact]
    public void UpkeepTrigger_FiresOnEachPlayersUpkeep_AndHitsThatPlayer()
    {
        var bus = new EventBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);

        var vortex = RoilingVortexFactory.Create(_alice, triggers, replacements: null);
        _alice.Zones.Battlefield.AddCard(vortex);
        vortex.SetZone(ZoneType.Battlefield);

        bus.Publish(new StepStartedEvent(StepStateType.Upkeep, _bob));
        triggers.PendingCount.Should().Be(1, "it triggers on every player's upkeep");
        triggers.PutPendingTriggersOnStack(_alice);
        stack.Pop()!.Resolve();

        _bob.LifeTotal.Should().Be(19);
        _alice.LifeTotal.Should().Be(20);
    }

    // -----------------------------------------------------------------------
    // Free-cast trigger
    // -----------------------------------------------------------------------

    [Fact]
    public void FreeCastTrigger_FiresOnFreeCastSpell_AndDealsFive()
    {
        var bus = new EventBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);

        var vortex = RoilingVortexFactory.Create(_alice, triggers, replacements: null);
        _alice.Zones.Battlefield.AddCard(vortex);
        vortex.SetZone(ZoneType.Battlefield);

        // Bob casts a free spell (cascade / suspend / Memnite / pitch).
        // Construct a stand-in spell with WasFreeCast=true.
        var memnite = new Card("Memnite", "{0}");
        memnite.SetOwner(_bob);
        var freeSpell = new Majik.Core.Spells.Spell(memnite, _bob) { WasFreeCast = true };

        var bobLifeBefore = _bob.LifeTotal;
        var aliceLifeBefore = _alice.LifeTotal;

        bus.Publish(new SpellCastEvent(freeSpell));
        triggers.PendingCount.Should().Be(1, "free cast satisfies WasFreeCast — trigger queues");

        triggers.PutPendingTriggersOnStack(_alice);
        stack.Pop()!.Resolve();

        _bob.LifeTotal.Should().Be(bobLifeBefore - 5,
            "the player who cast the free spell takes 5 damage");
        _alice.LifeTotal.Should().Be(aliceLifeBefore,
            "non-casting players are unaffected");
    }

    [Fact]
    public void FreeCastTrigger_DoesNotFireOnNormalCast()
    {
        var bus = new EventBus();
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);

        var vortex = RoilingVortexFactory.Create(_alice, triggers, replacements: null);
        _alice.Zones.Battlefield.AddCard(vortex);
        vortex.SetZone(ZoneType.Battlefield);

        // Bob casts Lightning Bolt — a normal, mana-paid spell.
        // Spell.WasFreeCast defaults to false; predicate rejects.
        var bolt = new Card("Lightning Bolt", "{R}");
        bolt.SetOwner(_bob);
        var paidSpell = new Majik.Core.Spells.Spell(bolt, _bob);

        var bobLifeBefore = _bob.LifeTotal;

        bus.Publish(new SpellCastEvent(paidSpell));

        triggers.PendingCount.Should().Be(0,
            "WasFreeCast=false — Roiling Vortex's free-cast trigger ignores normal casts");
        _bob.LifeTotal.Should().Be(bobLifeBefore);
    }

    [Fact]
    public void R_OpponentsCantGainLifeThisTurn_ItsControllerCan()
    {
        var replacements = new ReplacementBus();
        _alice.AttachReplacementBus(replacements);
        _bob.AttachReplacementBus(replacements);
        var vortex = RoilingVortexFactory.Create(_alice, triggers: null, replacements);
        var r = vortex.Abilities.OfType<ActivatedAbility>().Single();

        foreach (var e in r.Effects) e.Execute();
        _bob.GainLife(4);
        _alice.GainLife(4);

        _bob.LifeTotal.Should().Be(20);
        _alice.LifeTotal.Should().Be(24);

        replacements.ExpireEndOfTurn();
        _bob.GainLife(4);
        _bob.LifeTotal.Should().Be(24, "the effect lasts this turn only (CR 514.2)");
    }
}
