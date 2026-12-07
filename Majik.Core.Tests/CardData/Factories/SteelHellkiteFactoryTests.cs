using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for Steel Hellkite (Scars of Mirrodin, {6}, Artifact Creature —
/// Dragon 5/5).
///
/// Covers:
/// - Identity (name, types, cost, P/T, subtype), Flying.
/// - {2}: +1/+0 EOT activated ability registers a
///   <see cref="PumpUntilEndOfTurnEffect"/>.
/// - {X}: destroys nonland permanents with mana value X whose controller was
///   dealt combat damage by this creature this turn.
/// - Activated once each turn, with no other timing restriction.
/// </summary>
[Trait("Color", "C")]
public class SteelHellkiteFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private IEventBus _bus => _game.Services.EventBus;

    private Creature Hellkite() => (Creature)_game.Place(_alice, "Steel Hellkite");

    private Creature MakePermanent(Player owner, string name, string cost, int p = 1, int t = 1)
    {
        var c = new Creature(name, cost, p, t);
        _game.Place(owner, c);
        return c;
    }

    private static ActivatedAbility Sweep(ICard hellkite) =>
        hellkite.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<ManaCostCost>().Any(m => m.Description == "X"));

    private void ResolveSweep(ICard hellkite, int x)
    {
        var sweep = Sweep(hellkite);
        sweep.SetChosenX(x);
        ContextResolve.Resolve(sweep, _alice, _alice, _bob);
    }

    [Fact]
    public void Identity_NameTypesCostPT()
    {
        var c = SteelHellkiteFactory.Create(_alice);

        c.Name.Should().Be("Steel Hellkite");
        c.ManaCost.Should().Be("{6}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasType(CardType.Artifact).Should().BeTrue(
            "Steel Hellkite is an Artifact Creature — multi-type via AddCardType.");
        c.HasSubtype(CardSubtype.Dragon).Should().BeTrue();
        c.BasePower.Should().Be(5);
        c.BaseToughness.Should().Be(5);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
        c.ManaCostValue.TotalValue.Should().Be(6);
    }

    [Fact]
    public void HasFlyingKeyword()
    {
        var c = SteelHellkiteFactory.Create(_alice);
        c.Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Flying");
    }

    [Fact]
    public void HasTwoActivatedAbilities_PumpAndDestructionSweep()
    {
        var c = SteelHellkiteFactory.Create(_alice);
        c.Abilities.OfType<ActivatedAbility>().Should().HaveCount(2,
            "Steel Hellkite prints two activated abilities — the {2} pump and the {X} destruction sweep.");
    }

    [Fact]
    public void DestructionSweep_HasNoSorcerySpeedRestriction()
    {
        Sweep(Hellkite()).IsSorcerySpeed.Should().BeFalse(
            "the printed ability is limited only to once each turn");
    }

    [Fact]
    public async Task DestructionSweep_IsActivatedOnlyOnceEachTurn()
    {
        var hellkite = Hellkite();
        var sweep = Sweep(hellkite);
        _game.AddMana(_alice, "4");
        _game.Script(_alice).QueueX(1);

        (await _game.ActivateAsync(_alice, sweep)).Should().BeTrue();

        sweep.CanActivateNow().Should().BeFalse("CR 602.5b — once each turn, while it is still on the stack");
        _bus.Publish(new TurnStartedEvent(_bob, turnNumber: 2));
        sweep.CanActivateNow().Should().BeTrue("a new turn");
    }

    [Fact]
    public void PumpAbility_GrantsPlusOnePlusZeroEot()
    {
        var hellkite = Hellkite();

        var pump = hellkite.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<ManaCostCost>().Any(m => m.Description == "2"));

        foreach (var e in pump.Effects) e.Execute();

        hellkite.GetPower().Should().Be(6, "5 base + 1 from the pump rider.");
        hellkite.GetToughness().Should().Be(5, "the pump is +1/+0.");
    }

    [Fact]
    public void DestructionSweep_DestroysPermanentsWithMatchingMv()
    {
        var hellkite = Hellkite();

        // Bob is dealt combat damage below.
        var bobBear = MakePermanent(_bob, "Grizzly Bears", "{1}{G}", 2, 2); // mv 2 — destroyed.
        var bobOgre = MakePermanent(_bob, "Hill Giant", "{3}{R}", 3, 3);    // mv 4 — survives.

        // Alice is not.
        var aliceBear = MakePermanent(_alice, "Friendly Bear", "{1}{G}", 2, 2);

        _bus.Publish(new CombatDamageDealtEvent(hellkite, _bob, amount: 3));

        ResolveSweep(hellkite, 2);

        _bob.Zones.Graveyard.GetCards().Should().Contain(bobBear,
            "Bob took combat damage; his mv-2 permanent is destroyed.");
        _bob.Zones.Battlefield.GetCards().Should().Contain(bobOgre,
            "mv-4 permanent does not match X=2.");
        _alice.Zones.Battlefield.GetCards().Should().Contain(aliceBear,
            "Alice took no combat damage from Steel Hellkite → her permanents are not in scope.");
    }

    [Fact]
    public void DestructionSweep_DamageToACreature_DoesNotCountItsController()
    {
        var hellkite = Hellkite();
        var bobBlocker = MakePermanent(_bob, "Memnite", "{0}", 1, 1);
        var bobOne = MakePermanent(_bob, "Birds of Paradise", "{G}", 0, 1); // mv 1.

        _bus.Publish(new CombatDamageDealtEvent(hellkite, target: bobBlocker, amount: 1));

        ResolveSweep(hellkite, 1);

        _bob.Zones.Battlefield.GetCards().Should().Contain(bobOne,
            "damage dealt to Bob's creature is not damage dealt to Bob");
    }

    [Fact]
    public void DestructionSweep_NoVictims_IsNoOp()
    {
        var hellkite = Hellkite();
        var bobBear = MakePermanent(_bob, "Grizzly Bears", "{1}{G}", 2, 2);

        ResolveSweep(hellkite, 2);

        _bob.Zones.Battlefield.GetCards().Should().Contain(bobBear,
            "no combat damage → no victims → no destruction.");
    }

    [Fact]
    public void VictimSet_IsClearedOnTurnStart()
    {
        var hellkite = Hellkite();
        _bus.Publish(new CombatDamageDealtEvent(hellkite, _bob, amount: 3));
        _bus.Publish(new TurnStartedEvent(_bob, turnNumber: 2));
        var bobBear = MakePermanent(_bob, "Grizzly Bears", "{1}{G}", 2, 2);

        ResolveSweep(hellkite, 2);

        _bob.Zones.Battlefield.GetCards().Should().Contain(bobBear,
            "the victim set was cleared at turn start — Bob no longer counts as having been dealt combat damage this turn.");
    }

    [Fact]
    public void DestructionSweep_ExcludesLands_NotTokens()
    {
        // "Destroy each NONLAND permanent…". A nonland TOKEN with the matching
        // mv IS destroyed; a LAND never is (lands have mv 0).
        var hellkite = Hellkite();
        var bobToken = MakePermanent(_bob, "Soldier", "{0}", 1, 1);
        bobToken.MarkAsToken();
        var bobLand = new Majik.Core.Cards.Land("Wastes");
        _game.Place(_bob, bobLand);

        _bus.Publish(new CombatDamageDealtEvent(hellkite, _bob, amount: 1));

        ResolveSweep(hellkite, 0);

        _bob.Zones.Battlefield.GetCards().Should().NotContain(bobToken,
            "a nonland token with mv = X is destroyed (oracle: 'each nonland permanent').");
        _bob.Zones.Battlefield.GetCards().Should().Contain(bobLand,
            "lands are never destroyed by Steel Hellkite's sweep.");
    }

    [Fact]
    public void DestructionSweep_LeavesAnIndestructiblePermanent()
    {
        var hellkite = Hellkite();
        var colossus = MakePermanent(_bob, "Colossus", "{2}", 2, 2);
        colossus.AddAbility(new KeywordAbility("Indestructible", colossus, _bob));
        _bus.Publish(new CombatDamageDealtEvent(hellkite, _bob, amount: 5));

        ResolveSweep(hellkite, 2);

        _bob.Zones.Battlefield.GetCards().Should().Contain(colossus, "CR 702.12b");
    }

    [Fact]
    public void DestructionSweep_KeysVictimsBySource_NotForeignDamage()
    {
        var hellkite = Hellkite();
        var bobBear = MakePermanent(_bob, "Grizzly Bears", "{1}{G}", 2, 2);
        var otherAttacker = MakePermanent(_alice, "Random Beater", "{2}", 3, 3);
        _bus.Publish(new CombatDamageDealtEvent(otherAttacker, _bob, amount: 3));

        ResolveSweep(hellkite, 2);

        _bob.Zones.Battlefield.GetCards().Should().Contain(bobBear,
            "only damage dealt BY THE SWEEP'S SOURCE this turn populates its victim set.");
    }

    [Fact]
    public void DestructionSweep_IsRebindSafe()
    {
        // The {X} sweep reads its source + X + victim set off the live
        // ResolutionContext, so Agatha's Soul Cauldron may re-home it to a
        // bearer via ActivatedAbility.RebindTo (CR 707.2 / 613.1f).
        Sweep(SteelHellkiteFactory.Create(_alice)).RebindSafe.Should().BeTrue(
            "the re-sourced sweep reads ResolutionContext.Source for the 'damaged by this creature this turn' linkage.");
    }
}
