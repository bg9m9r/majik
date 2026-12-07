using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4384 — CR 106.6: a payment prefers mana with an effect on the spell it pays
/// for (Cavern of Souls, Delighted Halfling), but never at a price: no extra
/// source, no life, no exert.
/// </summary>
public class RiderManaPaymentTests
{
    private readonly Player _alice = new("Alice", 20);

    private T OnBattlefield<T>(T card) where T : Permanent
    {
        _alice.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);
        return card;
    }

    private static Creature Eldrazi(string cost) =>
        new("Test Eldrazi", manaCost: cost, power: 2, toughness: 2, subtypes: [CardSubtype.Eldrazi]);

    private Land Cavern() => OnBattlefield(CavernOfSoulsFactory.Create(_alice, _ => CardSubtype.Eldrazi));

    private bool AutoSelect(ManaCost cost, ICard spell, out ManaPayment payment) =>
        new ManaPaymentResolver().TryAutoSelectSources(_alice, cost, out payment, exclude: null,
            ManaSpendContext.ForProspectiveCast(spell, _alice));

    private bool Pay(ManaCost cost, ICard spell, params ICard[] sources) =>
        new ManaPaymentResolver().Pay(_alice, cost, new ManaPayment(sources), spentOn: spell, out _, out _);

    [Fact]
    public void AutoPay_DoesNotTapASecondSourceForARider()
    {
        var temple = OnBattlefield(EldraziTempleFactory.Create(_alice));
        Cavern();

        AutoSelect(ManaCost.Parse("{2}"), Eldrazi("{2}"), out var payment).Should().BeTrue();

        payment.Sources.Should().Equal(temple);
    }

    [Fact]
    public void AutoPay_DoesNotPayLifeForARider()
    {
        OnBattlefield(BoseijuWhoSheltersAllFactory.Create(_alice));
        var wastes = OnBattlefield(new Land("Wastes"));
        wastes.SetController(_alice);
        wastes.AddAbility(new Majik.Core.Abilities.ManaAbility(wastes, _alice, ManaCost.Parse("C")));
        var instant = new Instant("Test Instant", manaCost: "1");

        AutoSelect(ManaCost.Parse("{1}"), instant, out var payment).Should().BeTrue();

        payment.Sources.Should().Equal(wastes);
    }

    [Fact]
    public void ANamedArenaOfGlory_IsNotExertedForItsRider()
    {
        var arena = OnBattlefield(ArenaOfGloryFactory.Create(_alice));
        _alice.AddManaToPool(ManaCost.Parse("R"));
        var creature = new Creature("Test Creature", manaCost: "RR", power: 2, toughness: 2);

        Pay(ManaCost.Parse("{R}{R}"), creature, arena).Should().BeTrue("floating {R} and Arena's plain {R}");

        Majik.Core.Effects.UntapStepRestrictions.ShouldSkipUntap(arena, _alice)
            .Should().BeFalse("the player did not choose to exert it");
    }

    [Fact]
    public void TheManaWithTheRider_IsSpentBeforeOtherManaThatCouldPay()
    {
        var cavern = Cavern();
        _alice.AddManaToPool(ManaCost.Parse("C"));
        var eldrazi = Eldrazi("{1}");

        Pay(ManaCost.Parse("{1}"), eldrazi, cavern).Should().BeTrue();

        eldrazi.PendingCastUncounterable.Should().BeTrue();
        _alice.ManaPool.Colorless.Should().Be(1, "the floating {C} is what stays");
    }

    [Theory]
    [InlineData(false, 2, 0)] // the haste does nothing for an instant: the {W} pays, as before
    [InlineData(true, 1, 1)]  // for a creature spell the exert mana pays (CR 106.6)
    public void FloatingExertMana_IsSpentFirst_OnlyOnASpellItsEffectApplies(bool creatureSpell, int redLeft, int whiteLeft)
    {
        var arena = OnBattlefield(ArenaOfGloryFactory.Create(_alice));
        _alice.AddManaToPool(ManaCost.Parse("R"));
        new Majik.Core.Services.ManaAbilityActivator().ActivateManaAbility(
            arena.Abilities.OfType<Majik.Core.Abilities.ManaAbility>().Single(a => a.ProvenanceReaction is not null),
            _alice);
        _alice.AddManaToPool(ManaCost.Parse("W"));
        ICard spell = creatureSpell
            ? new Creature("Test Creature", manaCost: "1", power: 1, toughness: 1)
            : new Instant("Test Instant", manaCost: "1");

        new ManaPaymentResolver().Pay(_alice, ManaCost.Parse("{1}"), ManaPayment.Empty, spentOn: spell, out _, out _)
            .Should().BeTrue();

        _alice.ManaPool.Red.Should().Be(redLeft);
        _alice.ManaPool.White.Should().Be(whiteLeft);
    }
}
