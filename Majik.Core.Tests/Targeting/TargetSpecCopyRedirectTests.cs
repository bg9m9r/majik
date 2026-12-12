using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Spells;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #4601 (structural step 7.4) — copies (CR 707.10) and changed targets
/// (CR 115.7) are judged by the same <c>TargetEvaluator</c> as a cast, in real
/// games.
/// </summary>
public class TargetSpecCopyRedirectTests
{
    private readonly TestGame _game = new();

    private Majik.Core.Spells.Spell TopSpell() => (Majik.Core.Spells.Spell)_game.Services.Stack.Top!;

    [Fact]
    public async Task CopyOfACounterspell_MayTargetTheSpellItCopies()
    {
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        var counterspell = _game.Place(_game.Bob, "Counterspell", ZoneType.Hand);
        var twincast = _game.Place(_game.Alice, "Twincast", ZoneType.Hand);
        _game.AddMana(_game.Alice, "RUU");
        _game.AddMana(_game.Bob, "UU");

        (await _game.CastAsync(_game.Alice, bolt, _game.Bob)).Should().BeTrue();
        var boltSpell = TopSpell();
        (await _game.CastAsync(_game.Bob, counterspell, boltSpell)).Should().BeTrue();
        var original = TopSpell();
        // Twincast copies Counterspell; Alice chooses the original Counterspell
        // as the copy's new target.
        (await _game.CastAsync(_game.Alice, twincast, original, original)).Should().BeTrue();
        await _game.ResolveAsync();

        // CR 707.10 / 115.5 — the copy is a different object from the spell it
        // copies, even though it shares its card: it may target that spell, and
        // its target is still legal as it resolves (the copy is not judged as
        // targeting itself). The original Counterspell is countered, so the
        // Bolt resolves.
        counterspell.Zone.Should().Be(ZoneType.Graveyard);
        _game.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task Redirect_IsJudgedByTheSlotsSpec_AndTheNewTargetIsRechecked()
    {
        var bears = _game.Place(_game.Bob, "Grizzly Bears");
        var bogle = _game.Place(_game.Bob, "Slippery Bogle");
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");
        var countered = _game.Record<SpellCounteredEvent>();

        (await _game.CastAsync(_game.Alice, bolt, _game.Bob)).Should().BeTrue();
        var spell = TopSpell();
        var ctx = _game.Context(_game.Alice);

        // CR 115.7 / 702.11b — the new target must be legal for the spell: an
        // opponent's hexproof creature is not, the opponent's other creature is.
        spell.TryRedirectTarget(0, bogle, ctx).Should().BeFalse();
        spell.ChosenTargets[0].Should().BeSameAs(_game.Bob);
        spell.TryRedirectTarget(0, bears, ctx).Should().BeTrue();

        // CR 608.2b — the new target is held to the same recheck: it gains
        // hexproof, so the spell's only target is illegal and it is countered.
        ((Creature)bears).ActiveEffects!.Register(AbilityEffects.GrantUntilEndOfTurn((Permanent)bears, "Hexproof"));
        await _game.ResolveAsync();

        countered.Should().ContainSingle(e => e.Reason == SpellCounterReason.AllTargetsIllegal);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        ((Creature)bears).Damage.Should().Be(0);
        _game.Bob.LifeTotal.Should().Be(20);
    }
    [Fact]
    public async Task Redirect_CanChooseTheReturnedCardBesideItsFormerObject()
    {
        using var game = new TestGame();
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        var first = game.Place(game.Bob, "Grizzly Bears");
        var second = game.Place(game.Bob, "Grizzly Bears");
        game.AddMana(game.Alice, "R");
        (await game.CastAsync(game.Alice, bolt, first)).Should().BeTrue();
        var spell = (Majik.Core.Spells.Spell)game.Services.Stack.Top!;
        spell.AnnouncedTargets = [[first, second]];
        spell.RetargetRequests = [Majik.Core.Players.Agents.TargetRequest.For(
            Majik.Core.Targeting.TargetSpec.Creature() with { Min = 2, Max = 2 })];
        game.Leave(second, ZoneType.Exile);
        game.Services.Zones.MoveCard(second, ZoneType.Exile, ZoneType.Battlefield, game.Bob);

        spell.TryRedirectTarget(0, second, game.Context()).Should().BeTrue();
        spell.IsTargetLegal(0, game.Context()).Should().BeTrue();
        spell.IsTargetLegal(1, game.Context()).Should().BeFalse();
    }
}
