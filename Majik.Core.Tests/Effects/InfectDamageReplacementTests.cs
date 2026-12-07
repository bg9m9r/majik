using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Rules.Sba.Checks;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// CR 702.90 — Infect damage replacement tests. Each test wires a
/// <see cref="ReplacementBus"/> with one <see cref="InfectDamageReplacement"/>
/// registration and shoves a <see cref="DamageIntent"/> through the bus,
/// asserting on the resulting poison-counter / -1/-1-counter state.
/// </summary>
public class InfectDamageReplacementTests
{
    private readonly TestGame _game = new();

    private Creature MakeInfectAttacker(Player owner, string name = "Glistener Elf")
    {
        var c = _game.Place(owner, new Creature(name, "G", 1, 1));
        c.AddAbility(new KeywordAbility(InfectDamageReplacement.InfectKeyword, source: c, controller: owner));
        return c;
    }

    private Creature MakeVanillaAttacker(Player owner, string name = "Grizzly Bears")
    {
        return _game.Place(owner, new Creature(name, "1G", 2, 2));
    }

    [Fact]
    public void InfectSource_DealingDamageToPlayer_AddsPoisonCountersAndCancelsLifeLoss()
    {
        // Glistener Elf attacks unblocked → opponent gains 1 poison, no life loss.
        var attackerPlayer = _game.Alice;
        var defender = _game.Bob;
        var elf = MakeInfectAttacker(attackerPlayer);

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        var intent = new DamageIntent(elf, 1, TargetPlayer: defender) { IsCombatDamage = true };
        var result = bus.Apply(intent);

        result.Should().BeNull("Infect replaces the damage with poison counters (CR 702.90b)");
        defender.PoisonCounters.Should().Be(1);
        defender.LifeTotal.Should().Be(20, "the life-loss path is replaced, not stacked");
    }

    [Fact]
    public void InfectSource_DealingMultipleDamage_AddsThatManyPoisonCounters()
    {
        // Phyrexian Crusader's 2 damage → 2 poison counters.
        var attackerPlayer = _game.Alice;
        var defender = _game.Bob;
        var crusader = MakeInfectAttacker(attackerPlayer, "Phyrexian Crusader");

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        var intent = new DamageIntent(crusader, 2, TargetPlayer: defender) { IsCombatDamage = true };
        bus.Apply(intent).Should().BeNull();
        defender.PoisonCounters.Should().Be(2);
    }

    [Fact]
    public void InfectSource_DealingDamageToCreature_AddsMinusOneMinusOneCountersAndCancelsMarkedDamage()
    {
        // Plague Stinger's 1 combat damage to a creature → one -1/-1 counter.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var stinger = MakeInfectAttacker(alice, "Plague Stinger");
        var bear = _game.Place(bob, new Creature("Bear", "1G", 2, 2));

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        var intent = new DamageIntent(stinger, 1, TargetCreature: bear) { IsCombatDamage = true };
        bus.Apply(intent).Should().BeNull();

        bear.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1);
        bear.Damage.Should().Be(0, "Infect replaces marked damage with counters (CR 702.90c)");
    }

    [Fact]
    public void NonInfectSource_DealingDamage_PassesThroughUnchanged()
    {
        // Regression: vanilla Grizzly Bears combat damage hits life normally.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bears = MakeVanillaAttacker(alice);

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        var intent = new DamageIntent(bears, 2, TargetPlayer: bob) { IsCombatDamage = true };
        var result = bus.Apply(intent);

        result.Should().NotBeNull("non-Infect damage isn't replaced");
        result!.Amount.Should().Be(2);
        bob.PoisonCounters.Should().Be(0);
    }

    [Fact]
    public void NonInfectSource_DealingDamageToCreature_PassesThroughUnchanged()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        var bears = MakeVanillaAttacker(alice);
        var target = _game.Place(bob, new Creature("Target", "2", 2, 2));

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        var intent = new DamageIntent(bears, 2, TargetCreature: target) { IsCombatDamage = true };
        var result = bus.Apply(intent);

        result.Should().NotBeNull();
        result!.Amount.Should().Be(2);
        target.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(0);
    }

    [Fact]
    public void InfectSource_OffBattlefield_DoesNotReplace()
    {
        // CR 702.90 — Infect only applies while the source is on the battlefield.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var elf = MakeInfectAttacker(alice);
        _game.Services.Zones.MoveCard(elf, ZoneType.Battlefield, ZoneType.Graveyard); // gone

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        var intent = new DamageIntent(elf, 1, TargetPlayer: bob);
        var result = bus.Apply(intent);

        result.Should().NotBeNull();
        result!.Amount.Should().Be(1);
        bob.PoisonCounters.Should().Be(0);
    }

    [Fact]
    public void TenPoisonCountersFromInfect_TriggersPlayerLoss_OnSbaPass()
    {
        // Integration: drive enough Infect damage to push the defender to 10
        // poison counters, then run the SBA loop and assert HasLost.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var crusader = MakeInfectAttacker(alice, "Phyrexian Crusader");

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        // Five swings × 2 damage = 10 poison counters.
        for (var i = 0; i < 5; i++)
        {
            bus.Apply(new DamageIntent(crusader, 2, TargetPlayer: bob) { IsCombatDamage = true });
        }

        bob.PoisonCounters.Should().Be(10);
        bob.LifeTotal.Should().Be(20, "Infect bypasses life loss entirely");

        // Drive the SBA loop directly via the PlayerLifeCheck so the test
        // doesn't depend on a full Game wiring.
        var check = new PlayerLifeCheck();
        var ctx = new Majik.Core.Rules.Sba.SbaContext(
            new List<Player> { alice, bob },
            new List<ICard>(),
            eventBus: null,
            zoneService: null,
            triggerManager: null,
            replacements: null);
        check.Execute(ctx).Should().BeTrue("10+ poison counters triggers CR 704.5c");
        bob.HasLost.Should().BeTrue();
    }

    [Fact]
    public void PlaneswalkerDamageFromInfectSource_PassesThroughUnchanged()
    {
        // CR 702.90 covers damage-to-player and damage-to-creature; the
        // Damage-to-planeswalker redirection on the printed pre-MoM oracle
        // is not in scope here. Verify the intent isn't replaced.
        var alice = _game.Alice;
        var bob = _game.Bob;
        var elf = MakeInfectAttacker(alice);
        var jace = _game.Place(bob, new Planeswalker("Jace", "2UU", 4));

        var bus = _game.Services.Replacements;
        InfectDamageReplacement.RegisterGlobal(bus);

        var intent = new DamageIntent(elf, 2, TargetPlaneswalker: jace) { IsCombatDamage = true };
        var result = bus.Apply(intent);

        result.Should().NotBeNull();
        result!.Amount.Should().Be(2);
        bob.PoisonCounters.Should().Be(0);
    }
}
