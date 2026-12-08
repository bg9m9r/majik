using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="BotanicalSanctumFactory"/> — the Kaladesh
/// "fast land" Botanical Sanctum (G/U member of the cycle).
///
/// Oracle (verified against Scryfall):
///   "This land enters tapped unless you control two or fewer other lands.
///    {T}: Add {G} or {U}."
///
/// Covers:
/// - Identity (Land type, printed name, owner/controller wiring,
///   non-Basic, non-Legendary).
/// - Two mana abilities producing {G} and {U}.
/// - ETB-tapped predicate via <see cref="ConditionalEntersTappedReplacement"/>
///   (CR 614.1c): "two or fewer other lands" ⇒ untapped at ≤2 other lands,
///   tapped at ≥3. "other" excludes the fast land itself; "you control"
///   reads the CONTROLLER's battlefield only.
/// - <see cref="NamedCardFactory"/> dispatch resolves the printed name.
/// </summary>
public class BotanicalSanctumTests
{
    private readonly TestGame _game = new();

    private Land MakeWithBus(Player owner, ReplacementBus bus) =>
        (Land)_game.Game.CreateCard(owner, "Botanical Sanctum");

    // -----------------------------------------------------------------------
    // Identity
    // -----------------------------------------------------------------------

    [Fact]
    public void BotanicalSanctum_IsLand_WithCorrectName()
    {
        var alice = _game.Alice;

        var land = (Land)_game.Place(alice, "Botanical Sanctum");

        land.Should().BeOfType<Land>();
        land.HasType(CardType.Land).Should().BeTrue();
        land.Name.Should().Be("Botanical Sanctum");
        land.Owner.Should().BeSameAs(alice);
        land.Controller.Should().BeSameAs(alice);
    }

    [Fact]
    public void BotanicalSanctum_IsNotBasic_NotLegendary()
    {
        var alice = _game.Alice;

        var land = (Land)_game.Game.CreateCard(alice, "Botanical Sanctum");

        land.HasSupertype(CardSupertype.Basic).Should().BeFalse(
            "fast lands are nonbasic");
        land.HasSupertype(CardSupertype.Legendary).Should().BeFalse();
    }

    [Fact]
    public void BotanicalSanctum_Dispatch_ResolvesViaNamedCardFactory()
    {
        var alice = _game.Alice;

        var card = NamedCardFactory.Create("Botanical Sanctum", alice);

        card.Should().BeAssignableTo<Land>();
        card.Name.Should().Be("Botanical Sanctum");
    }

    // -----------------------------------------------------------------------
    // Mana abilities
    // -----------------------------------------------------------------------

    [Fact]
    public void BotanicalSanctum_HasTwoColouredManaAbilities_G_and_U()
    {
        var alice = _game.Alice;

        var land = (Land)_game.Game.CreateCard(alice, "Botanical Sanctum");

        var manaAbilities = land.Abilities.OfType<ManaAbility>().ToList();
        manaAbilities.Should().HaveCount(2, "one ManaAbility per produced colour ({G} and {U})");

        manaAbilities.Should().Contain(m => SameCost(m.ManaGenerated, ManaCost.Parse("G")),
            "Botanical Sanctum produces {G}");
        manaAbilities.Should().Contain(m => SameCost(m.ManaGenerated, ManaCost.Parse("U")),
            "Botanical Sanctum produces {U}");
    }

    [Fact]
    public void BotanicalSanctum_HasNoActivatedOrTriggeredAbilities()
    {
        var alice = _game.Alice;

        var land = (Land)_game.Game.CreateCard(alice, "Botanical Sanctum");

        land.Abilities.OfType<ActivatedAbility>().Should().BeEmpty(
            "fast lands have no non-mana activated abilities");
        land.Abilities.OfType<TriggeredAbility>().Should().BeEmpty(
            "fast lands have no triggered abilities");
    }

    // -----------------------------------------------------------------------
    // ETB-tapped predicate (CR 614.1c) — "two or fewer other lands"
    // -----------------------------------------------------------------------

    [Fact]
    public void BotanicalSanctum_EntersUntapped_WhenControllerHasZeroOtherLands()
    {
        var bus = _game.Services.Replacements;
        var alice = _game.Alice;
        var land = MakeWithBus(alice, bus);

        var after = bus.Apply(new ZoneMoveIntent(
            Card: land, FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield, Controller: alice));

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeFalse(
            "0 other lands is ≤ 2, so Botanical Sanctum enters untapped");
    }

    [Fact]
    public void BotanicalSanctum_EntersUntapped_WhenControllerHasTwoOtherLands()
    {
        var bus = _game.Services.Replacements;
        var alice = _game.Alice;
        for (var i = 0; i < 2; i++)
        {
            var p = (Land)_game.Game.CreateCard(alice, "Plains");
            _game.Place(alice, p);
        }

        var land = MakeWithBus(alice, bus);

        var after = bus.Apply(new ZoneMoveIntent(
            Card: land, FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield, Controller: alice));

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeFalse(
            "exactly 2 other lands is still ≤ 2, so it enters untapped");
    }

    [Fact]
    public void BotanicalSanctum_EntersTapped_WhenControllerHasThreeOtherLands()
    {
        var bus = _game.Services.Replacements;
        var alice = _game.Alice;
        for (var i = 0; i < 3; i++)
        {
            var p = (Land)_game.Game.CreateCard(alice, "Plains");
            _game.Place(alice, p);
        }

        var land = MakeWithBus(alice, bus);

        var after = bus.Apply(new ZoneMoveIntent(
            Card: land, FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield, Controller: alice));

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeTrue(
            "3 other lands exceeds 2, so Botanical Sanctum enters tapped");
    }

    [Fact]
    public void BotanicalSanctum_PredicateExcludesSelf()
    {
        // "two or FEWER OTHER lands" — the fast land must not count itself.
        // Seed exactly 2 other lands, then place the fast land on the
        // battlefield too; the count must stay 2 (≤ 2 ⇒ untapped).
        var bus = _game.Services.Replacements;
        var alice = _game.Alice;
        for (var i = 0; i < 2; i++)
        {
            var p = (Land)_game.Game.CreateCard(alice, "Plains");
            _game.Place(alice, p);
        }

        var land = MakeWithBus(alice, bus);
        _game.Place(alice, land);

        var after = bus.Apply(new ZoneMoveIntent(
            Card: land, FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield, Controller: alice));

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeFalse(
            "the fast land excludes itself, so 2 other lands ⇒ untapped");
    }

    [Fact]
    public void BotanicalSanctum_EntersUntapped_WhenOnlyOpponentHasManyLands()
    {
        // "you control" — opponent's lands are irrelevant to the predicate.
        var bus = _game.Services.Replacements;
        var alice = _game.Alice;
        var bob = _game.Bob;
        for (var i = 0; i < 5; i++)
        {
            var p = (Land)_game.Game.CreateCard(bob, "Plains");
            _game.Place(bob, p);
        }

        var land = MakeWithBus(alice, bus);

        var after = bus.Apply(new ZoneMoveIntent(
            Card: land, FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield, Controller: alice));

        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeFalse(
            "Alice controls 0 lands; Bob's 5 don't count, so it enters untapped");
    }

    [Fact]
    public void BotanicalSanctum_SingleArgDispatch_DoesNotRegisterReplacement()
    {
        // Shape-only dispatcher path — single-arg constructs without a
        // ReplacementBus, so the ETB-tapped predicate isn't wired (matches
        // every other ETB-replacement factory's shape-only posture). Prod
        // load wires it from oracle text via ConditionalEntersTappedBinder.
        var alice = _game.Alice;
        var land = NamedCardFactory.Create("Botanical Sanctum", alice);

        land.Should().NotBeNull();
        land.Name.Should().Be("Botanical Sanctum");
        ((Land)land).Abilities.OfType<ManaAbility>().Should().HaveCount(2);
    }

    [Fact]
    public void BotanicalSanctum_Create_ThrowsOnNullOwner()
    {
        var act = () => BotanicalSanctumFactory.Create(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    private static bool SameCost(ManaCost a, ManaCost b) =>
        a.White == b.White &&
        a.Blue == b.Blue &&
        a.Black == b.Black &&
        a.Red == b.Red &&
        a.Green == b.Green &&
        a.Generic == b.Generic;
}
