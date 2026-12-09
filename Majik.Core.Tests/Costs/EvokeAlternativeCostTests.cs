using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// Unit tests for <see cref="EvokeAlternativeCost"/> (CR 702.74 + CR 117.11).
/// Exercises both the pure-mana evoke (classic Lorwyn — Mulldrifter "Evoke
/// {3}{U}") and pitch-evoke (MH2 incarnation cycle — Solitude "Evoke—Exile
/// a white card from your hand") shapes.
/// </summary>
public class EvokeAlternativeCostTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // ── Pure-mana evoke (Mulldrifter style) ──────────────────────────────────

    [Fact]
    public void PureMana_CanCastFor_CardInHand_OwnedBySelf_True()
    {
        var mulldrifter = MakeCreatureInHand(_alice, "Mulldrifter", "{4}{U}", power: 2, toughness: 2);
        var cost = new EvokeAlternativeCost(ManaCost.Parse("3U"));

        cost.CanCastFor(mulldrifter, _alice).Should().BeTrue();
        cost.AlternativeManaCost.Should().Be(ManaCost.Parse("3U"));
        cost.PitchColor.Should().BeNull();
    }

    [Fact]
    public void PureMana_OnResolved_SetsEvokeWasPaidOnCreature()
    {
        var mulldrifter = MakeCreatureInHand(_alice, "Mulldrifter", "{4}{U}", 2, 2);
        var cost = new EvokeAlternativeCost(ManaCost.Parse("3U"));

        cost.OnResolved(mulldrifter, _alice);

        mulldrifter.EvokeWasPaid.Should().BeTrue();
    }

    // ── Pitch evoke (Solitude style) ─────────────────────────────────────────

    [Fact]
    public void Pitch_CanCastFor_WhiteCardInHand_True()
    {
        var solitude = MakeCreatureInHand(_alice, "Solitude", "{3}{W}{W}", 3, 2);
        var pitch = MakeCreatureInHand(_alice, "Savannah Lions", "{W}", 2, 1);

        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, pitch);

        cost.CanCastFor(solitude, _alice).Should().BeTrue();
        cost.AlternativeManaCost.Should().Be(ManaCost.Zero);
        cost.PitchColor.Should().Be(ManaColor.White);
    }

    [Fact]
    public void Pitch_CanCastFor_NonWhitePitchCard_False()
    {
        var solitude = MakeCreatureInHand(_alice, "Solitude", "{3}{W}{W}", 3, 2);
        var blackPitch = MakeCreatureInHand(_alice, "Walking Corpse", "{1}{B}", 2, 2);

        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, blackPitch);

        cost.CanCastFor(solitude, _alice).Should().BeFalse();
    }

    [Fact]
    public void Pitch_CanCastFor_PitchCardOwnedByOpponent_False()
    {
        var solitude = MakeCreatureInHand(_alice, "Solitude", "{3}{W}{W}", 3, 2);
        var pitch = MakeCreatureInHand(_bob, "Savannah Lions", "{W}", 2, 1);

        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, pitch);

        cost.CanCastFor(solitude, _alice).Should().BeFalse();
    }

    [Fact]
    public void Pitch_CanCastFor_PitchCardSameAsSpell_False()
    {
        // Sanity: cannot pitch the spell itself to itself.
        var solitude = MakeCreatureInHand(_alice, "Solitude", "{3}{W}{W}", 3, 2);

        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, solitude);

        cost.CanCastFor(solitude, _alice).Should().BeFalse();
    }

    [Fact]
    public void Pitch_CanCastFor_SpellNotInHand_LeavesTheZoneToCastFrom()
    {
        // #5246: evoke no longer judges the zone; CastFrom does (CR 601.3), and any
        // zone the player may cast from allows the alternative cost (CR 118.9a, 601.2b).
        // A graveyard cast with no permission is refused in CastOptionsInAGameTests.
        var solitude = MakeCreatureInHand(_alice, "Solitude", "{3}{W}{W}", 3, 2);
        // Move spell out of hand to simulate Solitude in graveyard.
        _game.Services.Zones.MoveCard(solitude, ZoneType.Hand, ZoneType.Graveyard);

        var pitch = MakeCreatureInHand(_alice, "Savannah Lions", "{W}", 2, 1);
        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, pitch);

        cost.CanCastFor(solitude, _alice).Should().BeTrue();
    }

    [Fact]
    public void Pitch_PaidAtCast_ResolvedSets_ExilesPitchedCard_AndSetsEvokeWasPaid()
    {
        var solitude = MakeCreatureInHand(_alice, "Solitude", "{3}{W}{W}", 3, 2);
        var pitch = MakeCreatureInHand(_alice, "Savannah Lions", "{W}", 2, 1);

        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, pitch);
        cost.PayAtCast(solitude, _alice);
        cost.OnResolved(solitude, _alice);

        solitude.EvokeWasPaid.Should().BeTrue();
        pitch.Zone.Should().Be(ZoneType.Exile);
        _alice.Zones.Exile.GetCards().Should().Contain(pitch);
        _alice.Zones.Hand.GetCards().Should().NotContain(pitch);
    }

    [Fact]
    public void Pitch_PayAtCast_PitchAlreadyMoved_DoesNotThrow()
    {
        var solitude = MakeCreatureInHand(_alice, "Solitude", "{3}{W}{W}", 3, 2);
        var pitch = MakeCreatureInHand(_alice, "Savannah Lions", "{W}", 2, 1);
        // Pre-move the pitched card out of hand (rare interaction).
        _game.Services.Zones.MoveCard(pitch, ZoneType.Hand, ZoneType.Graveyard);

        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, pitch);
        var act = () => cost.PayAtCast(solitude, _alice);

        act.Should().NotThrow();
        cost.OnResolved(solitude, _alice);
        solitude.EvokeWasPaid.Should().BeTrue(); // flag still flips on resolution
    }

    // ── Description ──────────────────────────────────────────────────────────

    [Fact]
    public void Description_PureMana_MentionsMana()
    {
        var cost = new EvokeAlternativeCost(ManaCost.Parse("3U"));
        cost.Description.Should().Contain("Evoke");
        cost.Description.Should().Contain("3U");
    }

    [Fact]
    public void Description_PitchOnly_MentionsExileColor()
    {
        var pitch = MakeCreatureInHand(_alice, "Savannah Lions", "{W}", 2, 1);
        var cost = new EvokeAlternativeCost(ManaCost.Zero, ManaColor.White, pitch);

        cost.Description.Should().Contain("Evoke");
        cost.Description.Should().Contain("White");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private Creature MakeCreatureInHand(Player owner, string name, string cost, int power, int toughness)
    {
        var c = new Creature(name, cost, power, toughness) { Owner = owner };
        _game.Place(owner, c, ZoneType.Hand);
        return c;
    }
}
