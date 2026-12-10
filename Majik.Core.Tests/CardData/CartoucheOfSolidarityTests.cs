using System.Linq;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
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
/// Unit tests for <see cref="CartoucheOfSolidarityFactory"/>.
///
/// Card: Cartouche of Solidarity — Enchantment — Aura Cartouche {W}
/// (Amonkhet).
///   "Enchant creature you control
///    When this Aura enters, create a 1/1 white Warrior creature token with
///    vigilance.
///    Enchanted creature gets +1/+1 and has first strike."
///
/// Covers:
///   - Identity / dispatch (Aura + Cartouche subtypes, {W}, white).
///   - +1/+1 boost + First Strike via AttachedBoostEffect (Layers 7c / 6).
///   - Boost inert while unattached.
///   - ETB trigger mints a 1/1 white Warrior token with Vigilance.
///   - Target predicate: only creatures the caster controls are legal.
/// </summary>
public class CartoucheOfSolidarityTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void CartoucheOfSolidarity_Identity()
    {
        var c = (Enchantment)_game.Game.CreateCard(_alice, "Cartouche of Solidarity");

        c.Name.Should().Be("Cartouche of Solidarity");
        c.ManaCost.Should().Be("{W}");
        c.HasType(CardType.Enchantment).Should().BeTrue();
        c.HasSubtype(CardSubtype.Aura).Should().BeTrue();
        c.HasSubtype(CardSubtype.Cartouche).Should().BeTrue();
    }

    [Fact]
    public void NamedCardFactory_Dispatches_CartoucheOfSolidarity()
    {
        var card = NamedCardFactory.Create("Cartouche of Solidarity", _alice);

        card.Should().BeOfType<Enchantment>();
        card.Name.Should().Be("Cartouche of Solidarity");
        card.HasSubtype(CardSubtype.Aura).Should().BeTrue();
        card.HasSubtype(CardSubtype.Cartouche).Should().BeTrue();
    }

    // -----------------------------------------------------------------------
    // Static boost — +1/+1 + first strike
    // -----------------------------------------------------------------------

    [Fact]
    public void Static_PlusOnePlusOne_AppliesToAttachedCreature()
    {
        var effects = _game.Services.Effects;
        var cartouche = (Enchantment)_game.Game.CreateCard(_alice, "Cartouche of Solidarity");
        PlaceOnBattlefield(cartouche, _alice);

        var bear = NewCreatureOnBattlefield("Bear", _alice);
        cartouche.AttachTo(bear);

        var chars = effects.Compute(bear);
        ExpectedFailure.Because(4206, () =>
        {
            chars.Power.Should().Be(3, "2 + 1 = 3");
            chars.Toughness.Should().Be(3, "2 + 1 = 3");
        });
    }

    [Fact]
    public void Static_GrantsFirstStrike()
    {
        var effects = _game.Services.Effects;
        var cartouche = (Enchantment)_game.Game.CreateCard(_alice, "Cartouche of Solidarity");
        PlaceOnBattlefield(cartouche, _alice);

        var bear = NewCreatureOnBattlefield("Bear", _alice);
        cartouche.AttachTo(bear);

        var chars = effects.Compute(bear);
        ExpectedFailure.Because(4206, () =>
        {
            chars.Keywords.Should().Contain("First Strike");
        });
    }

    [Fact]
    public void Static_Inert_WhileUnattached()
    {
        var effects = _game.Services.Effects;
        var cartouche = (Enchantment)_game.Game.CreateCard(_alice, "Cartouche of Solidarity");
        PlaceOnBattlefield(cartouche, _alice);

        var bear = NewCreatureOnBattlefield("Bear", _alice);

        // Don't attach.
        var chars = effects.Compute(bear);
        chars.Power.Should().Be(2);
        chars.Toughness.Should().Be(2);
        chars.Keywords.Should().NotContain("First Strike");
    }

    // -----------------------------------------------------------------------
    // ETB trigger — create a 1/1 white Warrior token with vigilance
    // -----------------------------------------------------------------------

    [Fact]
    public void Etb_HasExactlyOneTriggeredAbility()
    {
        var cartouche = (Enchantment)_game.Game.CreateCard(_alice, "Cartouche of Solidarity");
        cartouche.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1,
            "Cartouche of Solidarity has exactly one triggered ability (the ETB token trigger)");
    }

    [Fact]
    public void Etb_CreatesOneWhiteWarriorTokenWithVigilance()
    {
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var zones = _game.Services.Zones;

        var cartouche = (Enchantment)_game.Game.CreateCard(_alice, "Cartouche of Solidarity");

        // Move the Aura onto the battlefield via ZoneService so the ETB
        // CardMovedEvent fires (CR 603.6a / 603.6d).
        var host = NewCreatureOnBattlefield("Bear", _alice);
        _game.Place(_alice, cartouche, ZoneType.Hand);
        zones.MoveCard(cartouche, ZoneType.Hand, ZoneType.Battlefield, _alice);
        cartouche.AttachedTo.Should().BeSameAs(host);

        triggers.PendingCount.Should().Be(1,
            "the ETB trigger must queue when the Aura enters the battlefield");
        triggers.PutPendingTriggersOnStack(_alice);
        stack.Pop()!.Resolve();

        var tokens = _alice.Zones.Battlefield.GetCards()
            .OfType<Creature>()
            .Where(c => c.IsToken)
            .ToList();

        tokens.Should().HaveCount(1,
            "exactly one Warrior token is created when the Aura enters");

        var token = tokens.Single();
        token.Name.Should().Be("Warrior");
        token.BasePower.Should().Be(1);
        token.BaseToughness.Should().Be(1);
        token.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        token.Controller.Should().BeSameAs(_alice,
            "the token is under the controller's control (CR 111.4)");
        token.Abilities.OfType<KeywordAbility>()
            .Should().Contain(k => k.Keyword == "Vigilance",
                "the Warrior token has Vigilance (CR 702.20)");
        token.TokenColorsOverride.Should().NotBeNull();
        token.TokenColorsOverride!.Should().Contain(ManaColor.White,
            "the Warrior token is white (CR 105 / CR 111.4)");
    }

    // -----------------------------------------------------------------------
    // Target predicate — "creature you control"
    // -----------------------------------------------------------------------

    [Fact]
    public void IsCreatureYouControl_AcceptsOwnCreature()
    {
        var bear = NewCreatureOnBattlefield("Bear", _alice);
        CartoucheOfSolidarityFactory.IsCreatureYouControl(bear, _alice).Should().BeTrue();
    }

    [Fact]
    public void IsCreatureYouControl_RejectsOpponentCreature()
    {
        var bear = NewCreatureOnBattlefield("Bear", _bob);
        CartoucheOfSolidarityFactory.IsCreatureYouControl(bear, _alice).Should().BeFalse(
            "the printed clause is 'creature you control'");
    }

    [Fact]
    public void IsCreatureYouControl_RejectsNonCreature()
    {
        var land = new Land("Plains");
        land.SetController(_alice);
        CartoucheOfSolidarityFactory.IsCreatureYouControl(land, _alice).Should().BeFalse();
    }

    [Fact]
    public void BuildSpellDefinition_FiltersOnlyControlledCreatures()
    {
        var cartouche = (Enchantment)_game.Game.CreateCard(_alice, "Cartouche of Solidarity");

        var myBear = NewCreatureOnBattlefield("My Bear", _alice);
        var theirBear = NewCreatureOnBattlefield("Their Bear", _bob);
        var myLand = new Land("Plains");
        myLand.SetController(_alice);

        var battlefield = new Permanent[] { myBear, theirBear, myLand };
        var def = CartoucheOfSolidarityFactory.BuildSpellDefinition(cartouche, _alice, battlefield);

        def.TargetRequests.Should().HaveCount(1);
        var candidates = def.TargetRequests[0].LegalCandidates.Cast<Permanent>().ToList();

        candidates.Should().Contain(myBear);
        candidates.Should().NotContain(theirBear);
        candidates.Should().NotContain(myLand);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private Creature NewCreatureOnBattlefield(string name, Player controller)
    {
        var bear = new Creature(name, "{1}{G}", 2, 2);
        _game.Place(controller, bear);
        return bear;
    }

    private void PlaceOnBattlefield(Enchantment cartouche, Player owner)
    {
        _game.Place(owner, cartouche);
    }
}
