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
/// Tests for <see cref="BounceLandCycleFactory"/> — the Ravnica /
/// Ravnica Allegiance bounce-land ("Karoo") cycle (10 members):
///
/// "This land enters tapped.
///  When this land enters, return a land you control to its owner's hand.
///  {T}: Add {A}{B}."
///
/// Covers:
/// - 10 land identities + dispatcher routing.
/// - Mana ability produces the right colour pair per member.
/// - ETB bounce trigger: controller picks one land → returned to hand.
/// - ETB bounce with no eligible lands → no-op (CR 608.2b).
/// - ETB-tapped replacement is registered when a <see cref="ReplacementBus"/>
///   is wired (unconditional — bounce lands always enter tapped).
/// </summary>
[Trait("Color", "C")]
public class BounceLandCycleTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    // -----------------------------------------------------------------------
    // Cycle membership — 10 lands dispatched through NamedCardFactory
    // -----------------------------------------------------------------------

    public static IEnumerable<object[]> AllBounceLands => new[]
    {
        // cardName, colourA, colourB
        new object[] { "Azorius Chancery",     "W", "U" },
        new object[] { "Boros Garrison",       "R", "W" },
        new object[] { "Dimir Aqueduct",       "U", "B" },
        new object[] { "Golgari Rot Farm",     "B", "G" },
        new object[] { "Gruul Turf",           "R", "G" },
        new object[] { "Izzet Boilerworks",    "U", "R" },
        new object[] { "Orzhov Basilica",      "W", "B" },
        new object[] { "Rakdos Carnarium",     "B", "R" },
        new object[] { "Selesnya Sanctuary",   "G", "W" },
        new object[] { "Simic Growth Chamber", "G", "U" },
    };
    [Theory]
    [MemberData(nameof(AllBounceLands))]
    public void BounceLand_HasManaAbility_ProducingColourPair(
        string cardName, string colourA, string colourB)
    {
        var land = (Land)_game.Game.CreateCard(_alice, cardName);

        var manaAbilities = land.Abilities.OfType<ManaAbility>().ToList();
        manaAbilities.Should().HaveCount(1, "single {T}: Add {A}{B} ability");

        var produced = manaAbilities[0].ManaGenerated;
        ColourCount(produced, colourA).Should().BeGreaterThanOrEqualTo(1,
            $"{cardName} produces one {colourA}");
        ColourCount(produced, colourB).Should().BeGreaterThanOrEqualTo(1,
            $"{cardName} produces one {colourB}");
        (produced.White + produced.Blue + produced.Black + produced.Red + produced.Green)
            .Should().Be(2, "exactly one of each colour, no extras");
    }

    [Theory]
    [MemberData(nameof(AllBounceLands))]
    public void BounceLand_HasEtbBounceTrigger(string cardName, string _a, string _b)
    {
        _ = _a; _ = _b;

        var land = (Land)_game.Game.CreateCard(_alice, cardName);

        land.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1,
            "single ETB bounce trigger");
    }

    // -----------------------------------------------------------------------
    // ETB-tapped replacement (unconditional)
    // -----------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(AllBounceLands))]
    public void BounceLand_RegistersUnconditionalEtbTappedReplacement_WhenBusWired(
        string cardName, string a, string b)
    {
        var bus = _game.Services.Replacements;
        var alice = _game.Alice;
        var land = BounceLandCycleFactory.Create(
            alice,
            new[] { cardName, a, b },
            zoneService: null,
            eventBus: null,
            triggers: null,
            replacements: bus);

        var intent = new ZoneMoveIntent(
            Card: land,
            FromZone: ZoneType.Hand,
            ToZone: ZoneType.Battlefield,
            Controller: alice);

        var after = bus.Apply(intent);
        after.Should().NotBeNull();
        after!.EntersTapped.Should().BeTrue(
            "bounce lands always enter tapped (CR 614.1c)");
    }
    // -----------------------------------------------------------------------
    // ETB bounce — controller picks one land, returned to its owner's hand
    // -----------------------------------------------------------------------

    [Fact]
    public void Etb_Bounce_ReturnsAnotherLandControllerControls_ToOwnersHand()
    {
        var chancery = (Land)_game.Game.CreateCard(_alice, "Azorius Chancery");
        var island = (Land)_game.Game.CreateCard(_alice, "Island");
        _game.Place(_alice, chancery);
        _game.Place(_alice, island);

        _game.Script(_alice).QueueFromBattlefield(island);

        var etb = chancery.Abilities.OfType<TriggeredAbility>().Single();
        etb.Resolve();

        _alice.Zones.Hand.GetCards().Should().Contain(island,
            "the controller's other land returns to its owner's hand");
        _alice.Zones.Battlefield.GetCards().Should().NotContain(island);
        island.Zone.Should().Be(ZoneType.Hand);
        _alice.Zones.Battlefield.GetCards().Should().Contain(chancery,
            "the bounce land itself stays on the battlefield");
    }

    [Fact]
    public void Etb_Bounce_WithNoOtherLands_IsNoOp()
    {
        // CR 608.2b — no legal pick → effect does nothing.
        // The factory's own trigger is the subject. A game builds this land from its
        // text, where it may return itself (#4701).
        var aqueduct = (Land)NamedCardFactory.Create("Dimir Aqueduct", _alice);
        _game.Place(_alice, aqueduct);

        var etb = aqueduct.Abilities.OfType<TriggeredAbility>().Single();
        etb.Resolve();

        _alice.Zones.Hand.GetCards().Should().BeEmpty(
            "no other lands → nothing to bounce");
        _alice.Zones.Battlefield.GetCards().Should().Contain(aqueduct,
            "the bounce land remains on the battlefield");
    }

    [Fact]
    public void Etb_Bounce_DoesNotPickSelf()
    {
        // The bounce land is on the battlefield when its own ETB resolves;
        // v1 filters self out of the candidate list to match the standard
        // "return another land" reading.
        // The factory's own trigger is the subject. A game builds this land from its
        // text, where it may return itself (#4701).
        var growth = (Land)NamedCardFactory.Create("Simic Growth Chamber", _alice);
        _game.Place(_alice, growth);

        var etb = growth.Abilities.OfType<TriggeredAbility>().Single();
        etb.Resolve();

        _alice.Zones.Hand.GetCards().Should().NotContain(growth,
            "the bounce land never bounces itself");
        _alice.Zones.Battlefield.GetCards().Should().Contain(growth);
    }

    [Fact]
    public void Etb_Bounce_DoesNotBounceOpponentsLand()
    {
        // "Return a land you control" — opponent's lands aren't candidates.
        var bob = _game.Bob;
        var rotFarm = (Land)_game.Game.CreateCard(_alice, "Golgari Rot Farm");
        var bobForest = (Land)_game.Game.CreateCard(bob, "Forest");
        _game.Place(_alice, rotFarm);
        _game.Place(bob, bobForest);

        var etb = rotFarm.Abilities.OfType<TriggeredAbility>().Single();
        etb.Resolve();

        bob.Zones.Battlefield.GetCards().Should().Contain(bobForest,
            "opponent's lands aren't eligible for the bounce");
        bob.Zones.Hand.GetCards().Should().NotContain(bobForest);
    }

    [Theory]
    [MemberData(nameof(AllBounceLands))]
    public void Etb_Bounce_AllMembers_BounceFirstControllerLand(
        string cardName, string a, string b)
    {
        _ = a; _ = b;

        var alice = _game.Alice;
        var bounceLand = (Land)_game.Game.CreateCard(alice, cardName);
        var basic = (Land)_game.Game.CreateCard(alice, "Plains");

        _game.Place(alice, bounceLand);
        _game.Place(alice, basic);

        _game.Script(alice).QueueFromBattlefield(basic);

        var etb = bounceLand.Abilities.OfType<TriggeredAbility>().Single();
        etb.Resolve();

        alice.Zones.Hand.GetCards().Should().Contain(basic,
            $"{cardName} returns a controller-owned land to hand");
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static int ColourCount(ManaCost cost, string colour) => colour switch
    {
        "W" => cost.White,
        "U" => cost.Blue,
        "B" => cost.Black,
        "R" => cost.Red,
        "G" => cost.Green,
        _ => 0,
    };
}
