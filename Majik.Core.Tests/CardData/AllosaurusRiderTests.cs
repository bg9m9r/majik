using Majik.Core.Tests.Helpers;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// End-to-end tests for Allosaurus Rider (Coldsnap, {5}{G}{G}).
///
/// Creature — Elf Warrior
/// Oracle:
///   "You may exile two green cards from your hand rather than pay this
///    spell's mana cost.
///    Allosaurus Rider's power and toughness are each equal to 1 plus
///    the number of lands you control."
///
/// Validates:
///   - Card identity: Elf Warrior, {5}{G}{G}, MV 7, green.
///   - NamedCardFactory dispatch.
///   - Layer 7a CDA: P/T = (1 + lands controlled) both axes.
///   - 5 lands → 6/6; 0 lands → 1/1.
///   - P/T updates live as lands change (CDA re-evaluates on Compute).
///   - Alt-cost: ExileTwoColoredCardsAlternativeCost(Green) — CanCastFor /
///     rejection tests.
/// </summary>
public class AllosaurusRiderTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Effects.ContinuousEffectsService _effects => _game.Services.Effects;
    private Majik.Core.Services.ZoneService _zones => _game.Services.Zones;

    // ── Card identity ────────────────────────────────────────────────────

    [Fact]
    public void AllosaurusRider_IsElfWarrior_At5GG()
    {
        var rider = (Creature)_game.Game.CreateCard(_alice, "Allosaurus Rider");

        rider.Name.Should().Be("Allosaurus Rider");
        rider.ManaCost.Should().Be("{5}{G}{G}");
        rider.HasType(CardType.Creature).Should().BeTrue();
        rider.HasSubtype(CardSubtype.Elf).Should().BeTrue();
        rider.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        rider.Owner.Should().BeSameAs(_alice);
        rider.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void AllosaurusRider_IsGreen()
    {
        var rider = (Creature)_game.Game.CreateCard(_alice, "Allosaurus Rider");

        CardColors.GetColors(rider).Should().Contain(ManaColor.Green);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_AllosaurusRider()
    {
        var card = NamedCardFactory.Create("Allosaurus Rider", _alice);

        card.Should().BeOfType<Creature>();
        card.Name.Should().Be("Allosaurus Rider");
        card.HasSubtype(CardSubtype.Elf).Should().BeTrue();
        card.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
    }

    // ── Layer 7a CDA: P/T = 1 + lands ───────────────────────────────────

    private Creature WireRider(Player owner)
    {
        var rider = ((Creature)_game.Game.CreateCard(owner, "Allosaurus Rider")).InGame(_effects, _alice, _bob);
        rider.ActiveEffects = _effects;
        return rider;
    }

    private Land MakeLand(Player owner)
    {
        var land = new Land("Forest");
        land.SetOwner(owner);
        land.SetController(owner);
        return land;
    }

    [Fact]
    public void AllosaurusRider_ZeroLands_Is_1_1()
    {
        var rider = WireRider(_alice);
        _zones.MoveCard(rider, ZoneType.Library, ZoneType.Battlefield, _alice);

        rider.Power.Should().Be(1);
        rider.Toughness.Should().Be(1);
    }

    [Fact]
    public void AllosaurusRider_FiveLands_Is_6_6()
    {
        var rider = WireRider(_alice);
        _zones.MoveCard(rider, ZoneType.Library, ZoneType.Battlefield, _alice);

        for (var i = 0; i < 5; i++)
        {
            var land = MakeLand(_alice);
            _game.Place(_alice, land);
        }

        rider.Power.Should().Be(6);
        rider.Toughness.Should().Be(6);
    }

    [Fact]
    public void AllosaurusRider_OneLand_Is_2_2()
    {
        var rider = WireRider(_alice);
        _zones.MoveCard(rider, ZoneType.Library, ZoneType.Battlefield, _alice);

        var land = MakeLand(_alice);
        _game.Place(_alice, land);

        rider.Power.Should().Be(2);
        rider.Toughness.Should().Be(2);
    }

    [Fact]
    public void AllosaurusRider_CdaUpdatesLive_WhenLandIsAdded()
    {
        var rider = WireRider(_alice);
        _zones.MoveCard(rider, ZoneType.Library, ZoneType.Battlefield, _alice);

        // No lands → 1/1.
        rider.Power.Should().Be(1);
        rider.Toughness.Should().Be(1);

        // Add a land — CDA re-evaluates immediately. Wire the bystander's
        // ActiveEffects so its zone entry invalidates the layer-system cache
        // (as production does for battlefield permanents).
        var land = MakeLand(_alice);
        _game.Place(_alice, land);

        ExpectedFailure.Because(4161, () =>
        {
            rider.Power.Should().Be(2);
            rider.Toughness.Should().Be(2);
        });
    }

    [Fact]
    public void AllosaurusRider_OpponentLands_DoNotCount()
    {
        // Only lands the rider's controller controls count (CR 109.5).
        var rider = WireRider(_alice);
        _zones.MoveCard(rider, ZoneType.Library, ZoneType.Battlefield, _alice);

        // Bob controls 3 lands; Alice controls 0.
        for (var i = 0; i < 3; i++)
        {
            var land = MakeLand(_bob);
            _game.Place(_bob, land);
        }

        // Alice controls 0 lands → still 1/1.
        rider.Power.Should().Be(1);
        rider.Toughness.Should().Be(1);
    }

    [Fact]
    public void AllosaurusRider_CdaInactive_WhenNotOnBattlefield()
    {
        // Shape-only — no lifecycle wiring; base P/T is 0/0.
        var rider = (Creature)_game.Game.CreateCard(_alice, "Allosaurus Rider");

        // Off-battlefield — CDA gate returns false; base values exposed.
        rider.BasePower.Should().Be(0);
        rider.BaseToughness.Should().Be(0);
    }

    // ── Alt-cost: exile two green cards from hand ────────────────────────

    [Fact]
    public void AltCost_TwoGreenCards_CanCastFor_IsTrue()
    {
        var rider = (Creature)_game.Game.CreateCard(_alice, "Allosaurus Rider");
        _game.Place(_alice, rider, ZoneType.Hand);

        var pitch1 = new Creature("Llanowar Elves", "{G}", 1, 1);
        _game.Place(_alice, pitch1, ZoneType.Hand);

        var pitch2 = new Sorcery("Giant Growth", "{G}");
        _game.Place(_alice, pitch2, ZoneType.Hand);

        var cost = new ExileTwoColoredCardsAlternativeCost(
            ManaColor.Green, pitch1, pitch2);

        cost.CanCastFor(rider, _alice).Should().BeTrue();
    }

    [Fact]
    public void AltCost_ExilesTwoPitchedCards_PayAtCast()
    {
        var rider = (Creature)_game.Game.CreateCard(_alice, "Allosaurus Rider");

        var pitch1 = new Creature("Llanowar Elves", "{G}", 1, 1);
        _game.Place(_alice, pitch1, ZoneType.Hand);

        var pitch2 = new Sorcery("Giant Growth", "{G}");
        _game.Place(_alice, pitch2, ZoneType.Hand);

        var cost = new ExileTwoColoredCardsAlternativeCost(
            ManaColor.Green, pitch1, pitch2);

        cost.PayAtCast(rider, _alice);

        pitch1.Zone.Should().Be(ZoneType.Exile);
        pitch2.Zone.Should().Be(ZoneType.Exile);
        _alice.Zones.Exile.GetCards().Should().Contain(new ICard[] { pitch1, pitch2 });
    }

    [Fact]
    public void AltCost_RejectsNonGreenCard()
    {
        var rider = (Creature)_game.Game.CreateCard(_alice, "Allosaurus Rider");

        var greenCard = new Creature("Llanowar Elves", "{G}", 1, 1);
        _game.Place(_alice, greenCard, ZoneType.Hand);

        var blueCard = new Instant("Counterspell", "{U}{U}");
        _game.Place(_alice, blueCard, ZoneType.Hand);

        var cost = new ExileTwoColoredCardsAlternativeCost(
            ManaColor.Green, greenCard, blueCard);

        cost.CanCastFor(rider, _alice).Should().BeFalse(
            "both pitched cards must be green");
    }

    [Fact]
    public void AltCost_RejectsSameCardTwice()
    {
        var rider = (Creature)_game.Game.CreateCard(_alice, "Allosaurus Rider");

        var greenCard = new Creature("Llanowar Elves", "{G}", 1, 1);
        _game.Place(_alice, greenCard, ZoneType.Hand);

        var cost = new ExileTwoColoredCardsAlternativeCost(
            ManaColor.Green, greenCard, greenCard);

        cost.CanCastFor(rider, _alice).Should().BeFalse(
            "both pitched cards must be distinct references");
    }

    [Fact]
    public void AltCost_AlternativeManaCost_IsZero()
    {
        var greenCard1 = new Creature("Llanowar Elves", "{G}", 1, 1);
        greenCard1.SetOwner(_alice);
        _game.Place(_alice, greenCard1, ZoneType.Hand);

        var greenCard2 = new Creature("Elvish Mystic", "{G}", 1, 1);
        greenCard2.SetOwner(_alice);
        _game.Place(_alice, greenCard2, ZoneType.Hand);

        var cost = new ExileTwoColoredCardsAlternativeCost(
            ManaColor.Green, greenCard1, greenCard2);

        cost.AlternativeManaCost.Should().Be(ManaCost.Zero,
            "exiling the two cards IS the entire cost; no mana is paid");
    }
}
