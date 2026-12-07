using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="AgnaQelaFactory"/> (Murders at Karlov Manor).
///
/// Oracle:
///   "This land enters tapped unless you control a basic land.
///    {T}: Add {U}.
///    {2}{U}, {T}: Draw a card, then discard a card."
///
/// Covers:
/// - Identity (Land, name "Agna Qel'a", non-basic, owner/controller).
/// - <see cref="NamedCardFactory"/> dispatch resolves the name.
/// - One ManaAbility producing {U}.
/// - One ActivatedAbility (rummage) with cost {2}{U} + {T}.
/// - ETB-tapped predicate: no basic → tapped; any basic → untapped;
///   opponent's basic → still tapped (predicate is "you control").
/// - Rummage activation: draws 1 card then discards 1 card.
/// </summary>
[Trait("Color", "C")]
public class AgnaQelaFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private Land PlaceOnBattlefield()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");
        _game.Place(_alice, land);
        return land;
    }

    private Land AddBasicIsland(Player controller)
    {
        var island = new Land(
            "Island",
            supertypes: new[] { CardSupertype.Basic },
            subtypes: new[] { CardSubtype.Island });
        island.SetOwner(controller);
        island.SetController(controller);
        _game.Place(controller, island);
        return island;
    }

    private Land AddBasicPlains(Player controller)
    {
        var plains = new Land(
            "Plains",
            supertypes: new[] { CardSupertype.Basic },
            subtypes: new[] { CardSubtype.Plains });
        plains.SetOwner(controller);
        plains.SetController(controller);
        _game.Place(controller, plains);
        return plains;
    }

    private static ICard MakeLibraryCard(Player owner, string name = "Draw Bait")
    {
        var card = new Instant(name, "{U}") { Owner = owner };
        return card;
    }

    private static ICard MakeHandCard(Player owner, string name = "Discard Me")
    {
        var card = new Instant(name, "{R}") { Owner = owner };
        return card;
    }

    // -----------------------------------------------------------------------
    // Identity
    // -----------------------------------------------------------------------

    [Fact]
    public void AgnaQela_IsLand_WithCorrectName()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        land.Should().BeOfType<Land>();
        land.HasType(CardType.Land).Should().BeTrue();
        land.Name.Should().Be("Agna Qel'a");
        land.Owner.Should().BeSameAs(_alice);
        land.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void AgnaQela_IsNotBasic_NotLegendary()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        land.HasSupertype(CardSupertype.Basic).Should().BeFalse(
            "Agna Qel'a is a nonbasic land");
        land.HasSupertype(CardSupertype.Legendary).Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    // Dispatch
    // -----------------------------------------------------------------------
    // -----------------------------------------------------------------------
    // Mana ability: {T}: Add {U}
    // -----------------------------------------------------------------------

    [Fact]
    public void AgnaQela_HasExactlyOneManaAbility_ProducingBlue()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        var manaAbilities = land.Abilities.OfType<ManaAbility>().ToList();
        manaAbilities.Should().HaveCount(1, "exactly one basic mana ability: {T}: Add {U}");

        var blue = ManaCost.Parse("U");
        manaAbilities[0].ManaGenerated.Blue.Should().Be(1,
            "the mana ability produces exactly 1 blue pip");
        manaAbilities[0].ManaGenerated.Generic.Should().Be(0);
        manaAbilities[0].ManaGenerated.White.Should().Be(0);
    }

    // -----------------------------------------------------------------------
    // Rummage activated ability: {2}{U}, {T}: Draw a card, then discard a card
    // -----------------------------------------------------------------------

    [Fact]
    public void AgnaQela_HasExactlyOneActivatedAbility_WithCorrectCosts()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        var activated = land.Abilities.OfType<ActivatedAbility>().ToList();
        activated.Should().HaveCount(1,
            "exactly one non-mana activated ability: the {2}{U},{T} rummage");

        var ability = activated[0];
        ability.Costs.OfType<ManaCostCost>().Should().HaveCount(1,
            "the {2}{U} mana cost is declared as a ManaCostCost");
        ability.Costs.OfType<AdditionalCost>().Should().HaveCount(1,
            "the {T} is declared as an AdditionalCost.Tap");
    }

    [Fact]
    public void AgnaQela_RummageActivation_DrawsOneThenDiscardsOne()
    {
        var land = PlaceOnBattlefield();

        // Seed library with one card to draw.
        var libTop = MakeLibraryCard(_alice, "Top of Library");
        _game.Place(_alice, libTop, ZoneType.Library);

        // Seed hand with one card to discard.
        var handCard = MakeHandCard(_alice, "Hand Card");
        _game.Place(_alice, handCard, ZoneType.Hand);

        var ability = land.Abilities.OfType<ActivatedAbility>().Single();

        // Execute the effect directly (cost payment handled separately in
        // full activation flow; same posture as UnderworldCookbookTests).
        foreach (var effect in ability.Effects)
            effect.Execute();

        // Drew one card.
        _alice.Zones.Hand.GetCards().Should().Contain(libTop,
            "the draw moved the top library card to hand");
        libTop.Zone.Should().Be(ZoneType.Hand);

        // Discarded one card.
        _alice.Zones.Graveyard.GetCards().Should().Contain(handCard,
            "the discard moved the first hand card to graveyard");
        handCard.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void AgnaQela_RummageActivation_EmptyLibrary_DiscardsButNoDrawError()
    {
        // Empty library + one hand card. Draw from empty library is a no-op
        // via Fx.DrawCards (marks tried-to-draw flag); discard still fires.
        var land = PlaceOnBattlefield();

        var handCard = MakeHandCard(_alice, "Hand Card");
        _game.Place(_alice, handCard, ZoneType.Hand);

        var ability = land.Abilities.OfType<ActivatedAbility>().Single();

        var act = () =>
        {
            foreach (var effect in ability.Effects)
                effect.Execute();
        };

        act.Should().NotThrow("empty-library draw is handled gracefully");
        _alice.Zones.Graveyard.GetCards().Should().Contain(handCard,
            "discard still executes even when library is empty");
    }

    // -----------------------------------------------------------------------
    // ETB-tapped predicate (CR 614.1c)
    // -----------------------------------------------------------------------

    [Fact]
    public void AgnaQela_EntersTapped_WhenControllerHasNoBasicLand()
    {
        var bus = _game.Services.Replacements;
        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        var intent = new ZoneMoveIntent(
            Card: land,
            FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield,
            Controller: _alice);

        var after = bus.Apply(intent);

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeTrue(
            "Agna Qel'a enters tapped when controller controls no basic land");
    }

    [Fact]
    public void AgnaQela_EntersUntapped_WhenControllerHasBasicIsland()
    {
        var bus = _game.Services.Replacements;
        AddBasicIsland(_alice);

        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        var intent = new ZoneMoveIntent(
            Card: land,
            FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield,
            Controller: _alice);

        var after = bus.Apply(intent);

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeFalse(
            "Agna Qel'a enters untapped when controller controls a basic Island");
    }

    [Fact]
    public void AgnaQela_EntersUntapped_WhenControllerHasAnyBasicLand()
    {
        var bus = _game.Services.Replacements;
        AddBasicPlains(_alice);

        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        var intent = new ZoneMoveIntent(
            Card: land,
            FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield,
            Controller: _alice);

        var after = bus.Apply(intent);

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeFalse(
            "Agna Qel'a enters untapped when controller controls a basic Plains");
    }

    [Fact]
    public void AgnaQela_EntersTapped_WhenOnlyOpponentControlsBasicLand()
    {
        var bus = _game.Services.Replacements;
        var bob = _game.Bob;
        AddBasicIsland(bob); // Bob's land — Alice controls none.

        var land = (Land)_game.Game.CreateCard(_alice, "Agna Qel'a");

        var intent = new ZoneMoveIntent(
            Card: land,
            FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield,
            Controller: _alice);

        var after = bus.Apply(intent);

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeTrue(
            "the predicate checks 'you control' — opponent's basics don't count");
    }
}
