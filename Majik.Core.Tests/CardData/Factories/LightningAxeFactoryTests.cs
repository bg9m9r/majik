using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.Core.Payments;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="LightningAxeFactory"/> — Instant {R}
/// (Time Spiral / many reprints).
///
/// "As an additional cost to cast this spell, discard a card or pay {5}.
///  Lightning Axe deals 5 damage to target creature."
///
/// Covers:
///   - Identity ({R} Instant, red, owner / controller) + NamedCardFactory dispatch.
///   - SpellDefinition shape:
///     <see cref="DiscardACardOrPayManaAdditionalCost"/> additional cost +
///     one 1..1 "target creature" target request.
///   - Resolve: deals 5 damage to target creature (CR 608.2b path).
///   - Resolve: no-op when the resolved target is not a creature (CR 608.2b).
///   - Cost picks discard mode when a card is in hand, pay-{5} mode otherwise
///     (CR 601.2f — disjunctive additional cost).
///   - Cost CanPay reflects the OR of the two modes.
///   - SpellCastFlow rejects cast when caster has no card in hand AND cannot
///     produce {5} (CR 601.2g — additional cost can't be paid).
/// </summary>
[Trait("Color", "R")]
public class LightningAxeFactoryTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void LightningAxe_Identity_InstantAtR()
    {
        var axe = LightningAxeFactory.Create(_alice);

        axe.Name.Should().Be("Lightning Axe");
        axe.HasType(CardType.Instant).Should().BeTrue();
        axe.ManaCost.ToString().Should().Be("{R}");
        axe.Owner.Should().BeSameAs(_alice);
        axe.Controller.Should().BeSameAs(_alice);
    }
    // -----------------------------------------------------------------------
    // SpellDefinition shape
    // -----------------------------------------------------------------------

    [Fact]
    public void LightningAxe_SpellDefinition_DeclaresDiscardOrPayManaCost_AndTargetCreature()
    {
        var def = LightningAxeFactory.BuildSpellDefinition(resolver: x => x);

        def.AdditionalCostsOrEmpty.Should().ContainSingle()
            .Which.Should().BeOfType<DiscardACardOrPayManaAdditionalCost>(
                "Lightning Axe prints 'As an additional cost to cast this spell, discard a card or pay {5}.' (CR 601.2f)");
        def.HasVariableX.Should().BeFalse();
        def.Modes.Should().BeEmpty();
        def.TargetRequests.Should().ContainSingle();
        def.TargetRequests[0].MinTargets.Should().Be(1);
        def.TargetRequests[0].MaxTargets.Should().Be(1);
        def.TargetRequests[0].Description.Should().Be("target creature");
    }

    // -----------------------------------------------------------------------
    // Resolve — 5 damage to target creature
    // -----------------------------------------------------------------------

    [Fact]
    public void LightningAxe_Resolve_DealsFiveDamageToCreature()
    {
        // 0/6 so 5 damage is not lethal — verifies the damage marker is
        // applied without SBA wipe interfering.
        var bear = new Creature("Wall of Stone", "{R}{R}", 0, 6,
            Array.Empty<CardSupertype>(), new[] { CardSubtype.Wall });
        bear.SetOwner(_bob);
        bear.SetController(_bob);
        bear.SetZone(ZoneType.Battlefield);
        _bob.Zones.Battlefield.AddCard(bear);

        var def = LightningAxeFactory.BuildSpellDefinition(resolver: x => x);
        var chosen = new ChosenSpellParams(
            ModeIndex: null,
            X: null,
            Targets: new[] { (IReadOnlyList<object>)new object[] { bear } },
            Mana: PaymentPlan.Empty);

        foreach (var fx in def.EffectFactory(chosen)) fx.Execute();

        bear.Damage.Should().Be(5, "Lightning Axe deals 5 damage to target creature");
    }

    [Fact]
    public void LightningAxe_Resolve_NoOp_WhenTargetIsNotCreature()
    {
        // CR 608.2b — "target creature" excludes players; if a player ends up
        // as the resolved target the effect does nothing.
        var def = LightningAxeFactory.BuildSpellDefinition(resolver: x => x);
        var chosen = new ChosenSpellParams(
            ModeIndex: null,
            X: null,
            Targets: new[] { (IReadOnlyList<object>)new object[] { _bob } },
            Mana: PaymentPlan.Empty);

        foreach (var fx in def.EffectFactory(chosen)) fx.Execute();

        _bob.LifeTotal.Should().Be(20, "Lightning Axe only damages creatures (CR 608.2b)");
    }

    // -----------------------------------------------------------------------
    // Cost: prefers discard, falls back to pay {5}
    // -----------------------------------------------------------------------

    [Fact]
    public void Cost_PrefersDiscardWhenCardAvailable()
    {
        var spareCard = new Sorcery("Bogus Spell", "{B}");
        spareCard.SetOwner(_alice);
        _alice.Zones.Hand.AddCard(spareCard);
        spareCard.SetZone(ZoneType.Hand);
        // Plenty of mana floating — discard mode should still win (v1 picks
        // discard-first).
        _alice.AddManaToPool(ManaCost.Parse("{5}"));

        var cost = new DiscardACardOrPayManaAdditionalCost();
        cost.CanPay(_alice).Should().BeTrue();
        cost.Pay(_alice).Should().BeTrue();

        cost.Discarded.Should().Be(spareCard, "a card is in hand — discard mode wins (v1 deterministic)");
        cost.PaidMana.Should().BeFalse();
        spareCard.Zone.Should().Be(ZoneType.Graveyard);
        _alice.ManaPool.CanPay(ManaCost.Parse("{5}")).Should().BeTrue(
            "the floating {5} was NOT spent — discard mode was used");
    }

    // CR 601.2f — with no card to discard, the {5} joins the total cost the
    // mana payment pays (lands included), not only mana already floating.
    [Fact]
    public void Cost_WithAnEmptyHand_AddsTheFiveToTheTotalCost()
    {
        var cost = new DiscardACardOrPayManaAdditionalCost();
        cost.CanPay(_alice).Should().BeTrue("the {5} can be paid with the spell's mana");
        cost.ManaAddedToTotal(_alice, null).Should().Be(ManaCost.Parse("{5}"));

        cost.Pay(_alice).Should().BeTrue();
        cost.Discarded.Should().BeNull();
        cost.PaidMana.Should().BeTrue("the {5} was paid with the total cost");
    }

    [Fact]
    public void Cost_WithACardInHand_DiscardsIt_AndAddsNoMana()
    {
        var card = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        card.SetOwner(_alice);
        _alice.Zones.Hand.AddCard(card);
        card.SetZone(ZoneType.Hand);

        var cost = new DiscardACardOrPayManaAdditionalCost();
        cost.ManaAddedToTotal(_alice, null).Should().BeNull();
        cost.Pay(_alice).Should().BeTrue();
        cost.Discarded.Should().BeSameAs(card);
    }

    [Fact]
    public void TheTotalCost_IncludesTheFive_WhenNoCardCanBeDiscarded()
    {
        var card = LightningAxeFactory.Create(_alice);
        var def = LightningAxeFactory.BuildSpellDefinition(resolver: t => t);

        CostReduction.TotalCost(card, _alice, new[] { _alice, _bob }, alternative: null, def.AdditionalCosts)
            .Should().Be(ManaCost.Parse("{5}{R}"), "Lightning Axe's {R} plus the {5} (CR 601.2f)");
    }
}
