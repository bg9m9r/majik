using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4216 — five printed additional-cost wordings (#4014) proved at engine
/// level, CR 601.2f-h. Their only cards (Rite of Oblivion, Devour in Flames,
/// Titan's Presence, Betrayer's Bargain, Kinsbaile Aspirant) are not
/// implemented in full, so a real game refuses to cast them (#4156). Each test
/// takes the card's cost from the binding path a cast uses
/// (<see cref="PrintedAdditionalCost.Attach"/> for an instant or sorcery,
/// <see cref="PrintedAdditionalCost.ForPermanentSpell"/> for a permanent
/// spell, on the card's own entity) and checks the cost is payable exactly
/// when the rules say and pays what it says. Nothing here casts a refused
/// card; the spells' effects are proved when #4156 lets them be cast.
/// </summary>
public sealed class PrintedAdditionalCostWordingsTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary><paramref name="card"/>'s single printed additional cost, as
    /// the binding a cast uses attaches it to the card's spell definition.</summary>
    private static IAdditionalCost CostOf(string card)
    {
        var entity = Repo.GetByName(card)!;
        var isPermanentSpell = !(entity.TypeLine ?? "").Contains("Instant") && !(entity.TypeLine ?? "").Contains("Sorcery");
        var bound = isPermanentSpell
            ? PrintedAdditionalCost.ForPermanentSpell(entity, eventBus: null)
            : PrintedAdditionalCost.Attach(SpellDefinition.Vanilla(_ => Array.Empty<IEffect>()), entity, eventBus: null);
        bound.Should().NotBeNull($"{card}'s printed additional cost is modelled");
        bound!.AdditionalCostsOrEmpty.Should().ContainSingle($"{card} prints one additional cost");
        return bound.AdditionalCostsOrEmpty[0];
    }

    private static T OnBattlefield<T>(Player p, T card) where T : Card
    {
        card.SetOwner(p);
        p.Zones.Battlefield.AddCard(card);
        card.SetZone(ZoneType.Battlefield);
        return card;
    }

    private static T InHand<T>(Player p, T card) where T : Card
    {
        card.SetOwner(p);
        p.Zones.Hand.AddCard(card);
        card.SetZone(ZoneType.Hand);
        return card;
    }

    // Rite of Oblivion: "sacrifice a nonland permanent."
    [Fact]
    public void SacrificeANonlandPermanent_TakesTheCreature_NotTheLand()
    {
        var cost = CostOf("Rite of Oblivion");
        var alice = new Player("Alice", 20);
        var land = OnBattlefield(alice, new Land("Plains", subtypes: new[] { CardSubtype.Plains }));

        cost.CanPay(alice).Should().BeFalse("a land is not a nonland permanent (CR 601.2g)");

        var memnite = OnBattlefield(alice, new Creature("Memnite", "{0}", 1, 1));
        cost.CanPay(alice).Should().BeTrue();
        cost.Pay(alice).Should().BeTrue();

        alice.Zones.Graveyard.GetCards().Should().Contain(memnite, "Memnite paid the cost");
        alice.Zones.Battlefield.GetCards().Should().Contain(land);
    }

    // Devour in Flames: "return a land you control to its owner's hand."
    [Fact]
    public void ReturnALandYouControl_PutsTheLandInItsOwnersHand()
    {
        var cost = CostOf("Devour in Flames");
        var alice = new Player("Alice", 20);
        OnBattlefield(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        cost.CanPay(alice).Should().BeFalse("a creature is not a land (CR 601.2g)");

        var mountain = OnBattlefield(alice, new Land("Mountain", subtypes: new[] { CardSubtype.Mountain }));
        cost.Pay(alice).Should().BeTrue();

        mountain.Zone.Should().Be(ZoneType.Hand, "a land was returned to pay the cost");
        alice.Zones.Hand.GetCards().Should().Contain(mountain);
    }

    // Titan's Presence: "reveal a colorless creature card from your hand."
    [Fact]
    public void RevealAColorlessCreatureCard_NeedsOne_AndTheCardStaysInHand()
    {
        var cost = CostOf("Titan's Presence");
        var alice = new Player("Alice", 20);
        var spell = InHand(alice, new Instant("Titan's Presence", "{3}"));
        InHand(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));

        cost.CanPayToCast(alice, spell).Should().BeFalse("a green creature card is not colorless (CR 601.2g)");

        var memnite = InHand(alice, new Creature("Memnite", "{0}", 1, 1));
        cost.CanPayToCast(alice, spell).Should().BeTrue();
        cost.Pay(alice).Should().BeTrue();

        ((RevealACardAdditionalCost)cost).Revealed.Should().BeSameAs(memnite);
        memnite.Zone.Should().Be(ZoneType.Hand, "a revealed card stays in hand (CR 701.20a)");
    }

    // Betrayer's Bargain: "sacrifice a creature or enchantment or pay {2}."
    [Fact]
    public void SacrificeACreatureOrEnchantmentOrPayTwo_AddsTheTwoToTheTotal_OnlyWithNothingToSacrifice()
    {
        var cost = (IAddsManaToTotalCost)CostOf("Betrayer's Bargain");
        var alice = new Player("Alice", 20);
        var spell = InHand(alice, new Instant("Betrayer's Bargain", "{1}{R}"));

        cost.ManaAddedToTotal(alice, spell).Should().Be(ManaCost.Parse("{2}"));
        CostReduction.TotalCost(spell, alice, new[] { alice }, alternative: null, new IAdditionalCost[] { cost })
            .Should().Be(ManaCost.Parse("{3}{R}"), "the {2} joins the total cost, so lands pay it (CR 601.2f)");

        var bears = OnBattlefield(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        cost.ManaAddedToTotal(alice, spell).Should().BeNull("a creature to sacrifice pays it");
        cost.Pay(alice).Should().BeTrue();
        alice.Zones.Graveyard.GetCards().Should().Contain(bears);
    }

    // Kinsbaile Aspirant: "behold a Kithkin or pay {2}."
    [Fact]
    public void BeholdAKithkinOrPayTwo_AddsTheTwo_WithNoKithkin_AndBeholdsOneInHand()
    {
        var cost = (IAddsManaToTotalCost)CostOf("Kinsbaile Aspirant");
        var alice = new Player("Alice", 20);
        var aspirant = InHand(alice, new Creature("Kinsbaile Aspirant", "{W}", 2, 1,
            subtypes: new[] { CardSubtype.Kithkin, CardSubtype.Citizen }));

        cost.ManaAddedToTotal(alice, aspirant).Should().Be(ManaCost.Parse("{2}"), "it cannot behold itself (CR 601.2a)");
        CostReduction.TotalCost(aspirant, alice, new[] { alice }, alternative: null, new IAdditionalCost[] { cost })
            .Should().Be(ManaCost.Parse("{2}{W}"));

        var other = InHand(alice, new Creature("Kinsbaile Lurker", "{2}{W}", 2, 2, subtypes: new[] { CardSubtype.Kithkin }));
        cost.ManaAddedToTotal(alice, aspirant).Should().BeNull("a Kithkin card in hand is beheld");

        // CR 601.2a, 601.2h: the spell is on the stack when its costs are paid.
        alice.Zones.Hand.RemoveCard(aspirant);
        aspirant.SetZone(ZoneType.Stack);
        cost.Pay(alice).Should().BeTrue();
        var paid = ((OneOfAdditionalCost)cost).Paid.Should().BeOfType<BeholdAdditionalCost>().Subject;
        paid.Beheld.Should().BeSameAs(other, "the Lurker is beheld, not the Aspirant being cast");
        other.Zone.Should().Be(ZoneType.Hand, "beholding moves nothing (CR 701.62)");
    }
}
