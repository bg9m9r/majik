using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="BoonReflectionFactory"/>.
///
/// Card: Boon Reflection — Enchantment {4}{W} (Tenth Edition).
///   "If you would gain life, you gain twice that much life instead."
///
/// Covers:
///   - Identity (name, type, mana cost, owner/controller).
///   - <see cref="NamedCardFactory"/> dispatch.
///   - Single-arg shape path: no replacement registered.
///   - Asymmetric life-gain doubling: controller's gains double; opponent's
///     gains unaffected.
///   - Battlefield gate: doubling only fires while the card is on the
///     battlefield.
///   - Stacking: two copies of Boon Reflection quadruple a single gain.
/// </summary>
[Trait("Color", "W")]
public class BoonReflectionFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // ── Identity + dispatch ─────────────────────────────────────────────

    [Fact]
    public void BoonReflection_Identity()
    {
        var c = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");

        c.Name.Should().Be("Boon Reflection");
        c.ManaCost.Should().Be("{4}{W}");
        c.HasType(CardType.Enchantment).Should().BeTrue();
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }
    [Fact]
    public void BoonReflection_SingleArgPath_DoesNotRegisterReplacement()
    {
        var bus = _game.Services.Replacements;
        _ = BoonReflectionFactory.Create(_alice);

        var intent = new LifeGainIntent(_alice, 3);
        bus.Apply(intent)!.Amount.Should().Be(3,
            "single-arg dispatcher path never registers on the bus");
    }

    // ── Life-gain doubling ──────────────────────────────────────────────

    [Fact]
    public void BoonReflection_DoublesControllersLifeGain_OnBattlefield()
    {
        var bus = _game.Services.Replacements;
        var card = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");
        _game.Place(_alice, card);

        var intent = new LifeGainIntent(_alice, 3);
        var replaced = bus.Apply(intent);

        replaced!.Amount.Should().Be(6, "Boon Reflection doubles Alice's life gain (3 → 6)");
    }

    [Fact]
    public void BoonReflection_DoesNotDoubleOpponentsLifeGain()
    {
        var bus = _game.Services.Replacements;
        var card = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");
        _game.Place(_alice, card);

        var intent = new LifeGainIntent(_bob, 3);
        var replaced = bus.Apply(intent);

        replaced!.Amount.Should().Be(3,
            "Boon Reflection is asymmetric — only the controller's gains double");
    }

    [Fact]
    public void BoonReflection_OffBattlefield_DoesNotDouble()
    {
        // Card defaults to ZoneType.Library (or whatever the Card ctor sets).
        // It's not on the battlefield, so the predicate refuses.
        var bus = _game.Services.Replacements;
        var card = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");
        _game.Place(_alice, card, ZoneType.Graveyard);

        var intent = new LifeGainIntent(_alice, 3);
        var replaced = bus.Apply(intent);

        replaced!.Amount.Should().Be(3,
            "the doubling clause is gated on Boon Reflection being on the battlefield");
    }

    [Fact]
    public void BoonReflection_ZeroAmountGain_ShortCircuited()
    {
        // Defensive — zero / negative intents are filtered by the applies
        // predicate so the rewrite never inflates 0 → 0 redundantly. Real-
        // world relevance: Roiling Vortex stacked above the doubling
        // returns Amount=0 first; downstream doublers must not turn that
        // back into a nonzero gain.
        var bus = _game.Services.Replacements;
        var card = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");
        _game.Place(_alice, card);

        var intent = new LifeGainIntent(_alice, 0);
        var replaced = bus.Apply(intent);

        replaced!.Amount.Should().Be(0);
    }

    [Fact]
    public void BoonReflection_StacksWithSecondCopy_Quadruples()
    {
        // Two Boon Reflections on the battlefield → 3 → 6 → 12 (per-effect
        // dedup tag is the card instance; each card fires once per intent
        // via the standard apply-each-eligible-replacement loop).
        var bus = _game.Services.Replacements;
        var first = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");
        _game.Place(_alice, first);
        var second = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");
        _game.Place(_alice, second);

        var intent = new LifeGainIntent(_alice, 3);
        var replaced = bus.Apply(intent);

        replaced!.Amount.Should().Be(12, "two Boon Reflections quadruple the gain");
    }

    [Fact]
    public void BoonReflection_RoutesThroughPlayerGainLife_WhenBusAttached()
    {
        // Integration: Player.GainLife → ReplacementBus → doubled amount
        // committed to the life total. Confirms the wiring at the Player
        // boundary (Player.AttachReplacementBus + Replacements!.Apply call
        // in Player.GainLife) actually picks up the registered effect.
        var bus = _game.Services.Replacements;
        var card = (Enchantment)_game.Game.CreateCard(_alice, "Boon Reflection");
        _game.Place(_alice, card);

        var before = _alice.LifeTotal;
        _alice.GainLife(3);
        var after = _alice.LifeTotal;

        (after - before).Should().Be(6, "Boon Reflection doubled the 3 → 6 gain at the player boundary");
    }
}
