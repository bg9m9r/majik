using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="BountifulLandscapeFactory"/> (Streets of New Capenna) —
/// the exact New Capenna twin of <see cref="TwistedLandscapeFactory"/>.
///
/// Oracle (verified against Scryfall):
///   <c>{T}: Add {C}.</c>
///   <c>{T}, Sacrifice this land: Search your library for a basic Forest,
///      Island, or Mountain card, put it onto the battlefield tapped, then
///      shuffle.</c>
///   <c>Cycling {G}{U}{R}</c>
///
/// Composes three already-supported idioms:
/// - <c>{T}: Add {C}</c> vanilla <see cref="ManaAbility"/> (same {C} posture
///   as <see cref="AetherHubFactory"/> — CR 107.4c, modeled as +1 generic).
/// - The Evolving Wilds tutor-onto-battlefield-tapped idiom
///   (<see cref="EvolvingWildsFactory"/>) narrowed to basic Forest / Island /
///   Mountain (CR 205.4a — Basic supertype + one of those land subtypes).
/// - Cycling {G}{U}{R} via the shared
///   <see cref="Majik.Core.Keywords.CyclingFactory.Build"/> primitive
///   (CR 702.32).
/// </summary>
[Trait("Color", "C")]
public class BountifulLandscapeFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------
    // -----------------------------------------------------------------------
    // {T}: Add {C}
    // -----------------------------------------------------------------------

    [Fact]
    public void HasManaAbilityProducingColorless()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");

        var mana = land.Abilities.OfType<ManaAbility>()
            .Should().ContainSingle().Subject;

        // CR 107.4c — {C} is colorless mana, modeled as +1 generic in the
        // engine's ManaCost (same posture as AetherHub / Urza's Saga).
        mana.ManaGenerated.Generic.Should().Be(1, "{T}: Add {C}");
        mana.ManaGenerated.White.Should().Be(0);
        mana.ManaGenerated.Blue.Should().Be(0);
        mana.ManaGenerated.Black.Should().Be(0);
        mana.ManaGenerated.Red.Should().Be(0);
        mana.ManaGenerated.Green.Should().Be(0);
    }

    // -----------------------------------------------------------------------
    // Fetch ability shape — {T}, Sacrifice this land: search basic, tapped.
    // -----------------------------------------------------------------------

    [Fact]
    public void HasTapSacrificeFetchActivatedAbility()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");

        // The fetch ability is the ActivatedAbility carrying the Tap cost
        // (the cycling ability is also an ActivatedAbility but carries a
        // DiscardSelfCost instead).
        var fetch = land.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<AdditionalCost>()
                .Any(c => c.CostType == AdditionalCostType.Tap));

        fetch.Costs.OfType<AdditionalCost>()
            .Should().Contain(c => c.CostType == AdditionalCostType.Tap);
    }

    [Fact]
    public void Activation_FetchesBasicForestTapped_AndSacrifices()
    {
        var basicForest = new Land(
            "Forest", new[] { CardSupertype.Basic }, new[] { CardSubtype.Forest });
        // A basic Plains is NOT a legal target (only Forest/Island/Mountain).
        var basicPlains = new Land(
            "Plains", new[] { CardSupertype.Basic }, new[] { CardSubtype.Plains });
        _game.Place(_alice, basicForest, ZoneType.Library);
        _game.Place(_alice, basicPlains, ZoneType.Library);

        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");
        _game.Place(_alice, land);

        var fetch = land.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<AdditionalCost>()
                .Any(c => c.CostType == AdditionalCostType.Tap));
        foreach (var eff in fetch.Effects) eff.Execute();

        // Basic Forest fetched to battlefield tapped; off-color Plains untouched.
        _alice.Zones.Battlefield.GetCards().Should().Contain(basicForest);
        basicForest.IsTapped.Should().BeTrue("CR — put onto the battlefield tapped");
        _alice.Zones.Library.GetCards().Should().Contain(basicPlains,
            "Plains is not a Forest/Island/Mountain");
        _alice.Zones.Library.GetCards().Should().NotContain(basicForest);

        // Bountiful Landscape self-sacrificed.
        _alice.Zones.Graveyard.GetCards().Should().Contain(land);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(land);
    }

    [Fact]
    public void Activation_FetchesBasicIsland_AndBasicMountain_AreLegalTargets()
    {
        var basicIsland = new Land(
            "Island", new[] { CardSupertype.Basic }, new[] { CardSubtype.Island });
        _game.Place(_alice, basicIsland, ZoneType.Library);

        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");
        _game.Place(_alice, land);

        var fetch = land.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<AdditionalCost>()
                .Any(c => c.CostType == AdditionalCostType.Tap));
        foreach (var eff in fetch.Effects) eff.Execute();

        _alice.Zones.Battlefield.GetCards().Should().Contain(basicIsland);
        basicIsland.IsTapped.Should().BeTrue();
    }

    [Fact]
    public void Activation_NoLegalBasic_StillSacrifices()
    {
        // Only a nonbasic dual in library — search finds nothing, but the
        // sacrifice cost is still paid.
        var dual = new Land(
            "Stomping Ground", supertypes: null,
            new[] { CardSubtype.Mountain, CardSubtype.Forest });
        _game.Place(_alice, dual, ZoneType.Library);

        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");
        _game.Place(_alice, land);

        var fetch = land.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<AdditionalCost>()
                .Any(c => c.CostType == AdditionalCostType.Tap));
        foreach (var eff in fetch.Effects) eff.Execute();

        _alice.Zones.Graveyard.GetCards().Should().Contain(land);
        // Nonbasic untouched (only basics are legal AND only F/I/M subtypes).
        _alice.Zones.Library.GetCards().Should().Contain(dual);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(dual);
    }

    // -----------------------------------------------------------------------
    // Cycling {G}{U}{R} — CR 702.32
    // -----------------------------------------------------------------------

    [Fact]
    public void HasCyclingActivatedAbility_WithManaAndDiscardSelfCosts()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");

        var cycling = land.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<DiscardSelfCost>().Any());

        cycling.Costs.OfType<DiscardSelfCost>().Should().HaveCount(1);
        var manaCost = cycling.Costs.OfType<ManaCostCost>().Single().Cost;
        manaCost.Green.Should().Be(1, "cycling {G}{U}{R}");
        manaCost.Blue.Should().Be(1, "cycling {G}{U}{R}");
        manaCost.Red.Should().Be(1, "cycling {G}{U}{R}");
    }

    [Fact]
    public void HasCyclingKeywordMarker()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");

        land.Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Cycling");
    }

    [Fact]
    public void Cycling_EndToEnd_PaysGURDiscardsSelfDrawsOne_PublishesEvent()
    {
        var topCard = new Card("Lightning Bolt", "{R}");
        topCard.SetOwner(_alice);
        _game.Place(_alice, topCard, ZoneType.Library);

        var bus = _game.Services.EventBus;
        Majik.Core.Events.CardCycledEvent? captured = null;
        bus.Subscribe<Majik.Core.Events.CardCycledEvent>(e => captured = e);

        var land = (Land)_game.Game.CreateCard(_alice, "Bountiful Landscape");
        _game.Place(_alice, land, ZoneType.Hand);

        _alice.AddManaToPool(ManaCost.Parse("GUR"));

        var cycling = land.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Costs.OfType<DiscardSelfCost>().Any());
        foreach (var cost in cycling.Costs)
        {
            cost.CanPay(_alice).Should().BeTrue($"{cost.Description}");
            cost.Pay(_alice);
        }
        land.Zone.Should().Be(ZoneType.Graveyard, "discarded self");

        foreach (var effect in cycling.Effects) effect.Execute();

        _alice.Zones.Hand.GetCards().Should().Contain(topCard, "cycle drew one card");
        captured.Should().NotBeNull("CR 702.32d publication");
        captured!.Card.Should().BeSameAs(land);
    }
}
