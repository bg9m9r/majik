using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Spell = Majik.Core.Spells.Spell;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.StackObjects;

/// <summary>
/// #4579 (structural step 5.6) — CR 608.2b, 400.7: a spell or ability on the
/// stack holds each target as the object it was when it became the target. A
/// target that left its zone and came back is a new object and is illegal, for
/// every spell and every activated and triggered ability; a spell on the stack
/// is named as that stack object, not by its card (CR 707.10); a face-down
/// permanent turned face up is the same object (CR 708.8). Real games.
/// </summary>
public sealed class StackObjectsHoldObjectsInAGameTests
{
    private readonly TestGame _game = new();
    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    /// <summary>The next <paramref name="prompts"/> times <paramref name="player"/>
    /// gets priority in the main phase, <paramref name="act"/> decides (null
    /// passes).</summary>
    private void WithPriority(Player player, Func<GameContext, PriorityAction?> act, int prompts = 8)
    {
        for (var i = 0; i < prompts; i++)
            _game.Script(player).QueuePriorityAt(StepStateType.PreCombatMain, ctx => act(ctx) ?? PriorityAction.Pass);
    }

    /// <summary><paramref name="player"/> casts <paramref name="spell"/> at
    /// <paramref name="target"/> the first time they get priority with
    /// <paramref name="when"/> true.</summary>
    private void RespondWith(Player player, ICard spell, object target, Func<GameContext, bool>? when = null)
    {
        var done = false;
        WithPriority(player, ctx =>
        {
            if (done || ctx.Stack.IsEmpty || when?.Invoke(ctx) == false) return null;
            done = true;
            _game.Script(player).QueueTargets([target]);
            return new PriorityAction.CastSpell(spell, []);
        });
    }

    private Spell SpellOf(ICard card, bool copy = false) =>
        _game.Services.Stack.GetAll().OfType<Spell>().Single(s => ReferenceEquals(s.Card, card) && s.IsCopy == copy);

    // ── A target that left and came back (CR 608.2b, 400.7) ─────────────────

    [Fact]
    public async Task ASpell_DoesNotResolve_WhenItsOnlyTargetLeftAndCameBack()
    {
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var doomBlade = _game.Place(Alice, "Doom Blade", ZoneType.Hand);
        var cloudshift = _game.Place(Bob, "Cloudshift", ZoneType.Hand);
        _game.AddMana(Alice, "1B");
        _game.AddMana(Bob, "W");
        var countered = _game.Record<SpellCounteredEvent>();
        var targeted = bears.Ref;

        (await _game.CastAsync(Alice, doomBlade, bears)).Should().BeTrue();
        RespondWith(Bob, cloudshift, bears);
        await _game.ResolveAsync();

        bears.Ref.Should().NotBe(targeted, "Cloudshift exiled it and returned it: a new object (CR 400.7)");
        bears.Zone.Should().Be(ZoneType.Battlefield,
            "CR 608.2b: Doom Blade's target is the creature that was exiled, not the one that came back");
        countered.Should().ContainSingle(e => ReferenceEquals(e.CounteredSpell.Card, doomBlade))
            .Which.Reason.Should().Be(SpellCounterReason.AllTargetsIllegal);
        doomBlade.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ASpellWithTwoTargets_ActsOnlyOnTheOneThatIsStillThatObject()
    {
        var left = (Creature)_game.Place(Alice, "Grizzly Bears");
        var stayed = (Creature)_game.Place(Alice, "Grizzly Bears");
        var flicker = _game.Place(Alice, "Ghostly Flicker", ZoneType.Hand);
        var cloudshift = _game.Place(Alice, "Cloudshift", ZoneType.Hand);
        _game.AddMana(Alice, "2UW");

        _game.Script(Alice).QueueTargets([left, stayed]);
        (await _game.CastAsync(Alice, flicker)).Should().BeTrue();
        (await _game.CastAsync(Alice, cloudshift, left)).Should().BeTrue();
        var leftAs = left.Ref;
        var stayedAs = stayed.Ref;
        await _game.ResolveAsync();

        left.Ref.Incarnation.Should().Be(leftAs.Incarnation + 2,
            "CR 608.2b: Cloudshift exiled and returned it; the creature that came back is not Ghostly Flicker's "
            + "target, so it is not exiled again");
        stayed.Ref.Incarnation.Should().Be(stayedAs.Incarnation + 2,
            "the other target is still that object: Ghostly Flicker exiles and returns it");
        stayed.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task ATriggeredAbility_DoesNotResolve_WhenItsTargetLeftAndCameBack()
    {
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var chupacabra = _game.Place(Alice, "Ravenous Chupacabra", ZoneType.Hand);
        var cloudshift = _game.Place(Bob, "Cloudshift", ZoneType.Hand);
        _game.AddMana(Bob, "W");

        _game.Script(Alice).QueueTargets([bears]);
        _game.Enter(Alice, chupacabra);
        RespondWith(Bob, cloudshift, bears);
        await _game.ResolveAsync();

        cloudshift.Zone.Should().Be(ZoneType.Graveyard, "Bob answered the trigger with Cloudshift");
        bears.Zone.Should().Be(ZoneType.Battlefield,
            "CR 608.2b: \"destroy target creature\" names the creature that was exiled, not the one that came back");
    }

    [Fact]
    public async Task AnActivatedAbility_DoesNotResolve_WhenItsTargetLeftAndCameBack()
    {
        var mother = (Permanent)_game.Place(Alice, "Mother of Runes");
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears");
        var cloudshift = _game.Place(Alice, "Cloudshift", ZoneType.Hand);
        _game.AddMana(Alice, "W");

        (await _game.ActivateAsync(Alice, mother.Abilities.OfType<ActivatedAbility>().Single(), bears)).Should().BeTrue();
        (await _game.CastAsync(Alice, cloudshift, bears)).Should().BeTrue();
        await _game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.Abilities.OfType<ProtectionAbility>().Should().BeEmpty(
            "CR 608.2b: the creature that came back is not the ability's target");
    }

    // ── A copy and its own targets (CR 707.10c) ─────────────────────────────

    [Fact]
    public async Task ACopy_ActsOnTheNewObject_WhenItsControllerChoosesItAsTheNewTarget()
    {
        // Shock targets the Bears; Cloudshift returns them as a new object, so
        // Shock's target is gone. Twincast copies Shock and the copy's
        // controller chooses the Bears on the battlefield now as its target.
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var shock = _game.Place(Alice, "Shock", ZoneType.Hand);
        var twincast = _game.Place(Alice, "Twincast", ZoneType.Hand);
        var cloudshift = _game.Place(Bob, "Cloudshift", ZoneType.Hand);
        _game.AddMana(Alice, "RUU");
        _game.AddMana(Bob, "W");
        var targeted = bears.Ref;

        (await _game.CastAsync(Alice, shock, bears)).Should().BeTrue();
        RespondWith(Bob, cloudshift, bears);
        var copied = false;
        WithPriority(Alice, ctx =>
        {
            if (copied || bears.Ref == targeted || bears.Zone != ZoneType.Battlefield) return null;
            copied = true;
            _game.Script(Alice).QueueTargets([SpellOf(shock)]);   // Twincast's target
            _game.Script(Alice).QueueTargets([bears]);            // the copy's new target
            return new PriorityAction.CastSpell(twincast, []);
        });
        await _game.ResolveAsync();

        copied.Should().BeTrue();
        bears.Zone.Should().Be(ZoneType.Graveyard,
            "CR 707.10c / 400.7: the copy's new target is the creature chosen for it, as the object it is now");
    }

    /// <summary>The copy here is Twincast's. A storm copy is made by the same
    /// <c>SpellCopier.PushCopyAsync</c>, but storm makes no copies in a real
    /// game yet (#3593).</summary>
    [Fact]
    public async Task ACounterspellTargetingACopy_CountersTheCopy_NotTheOriginal()
    {
        var bears = (Creature)_game.Place(Bob, "Grizzly Bears");
        var shock = _game.Place(Alice, "Shock", ZoneType.Hand);
        var twincast = _game.Place(Alice, "Twincast", ZoneType.Hand);
        var counterspell = _game.Place(Bob, "Counterspell", ZoneType.Hand);
        _game.AddMana(Alice, "RUU");
        _game.AddMana(Bob, "UU");
        var countered = _game.Record<SpellCounteredEvent>();

        (await _game.CastAsync(Alice, shock, Bob)).Should().BeTrue();
        (await _game.CastAsync(Alice, twincast, SpellOf(shock))).Should().BeTrue();
        _game.Script(Alice).QueueTargets([bears]);   // the copy's new target
        var answered = false;
        WithPriority(Bob, ctx =>
        {
            var copy = ctx.Stack.GetAll().OfType<Spell>().SingleOrDefault(s => s.IsCopy);
            if (answered || copy is null) return null;
            answered = true;
            copy.Card.Should().BeSameAs(shock, "CR 707.10: a copy has no card of its own; it shares the original's");
            _game.Script(Bob).QueueTargets([copy]);
            return new PriorityAction.CastSpell(counterspell, []);
        });
        await _game.ResolveAsync();

        answered.Should().BeTrue("Twincast put a copy of Shock on the stack");
        countered.Should().ContainSingle("only the copy was countered")
            .Which.CounteredSpell.Should().Match<Spell>(s => s.IsCopy, "CR 707.10: the target is the copy, a stack object of its own");
        bears.Zone.Should().Be(ZoneType.Battlefield, "the copy, aimed at the Bears, was countered");
        Bob.LifeTotal.Should().Be(18, "the original Shock was not the target: it still resolves and deals 2 to Bob");
        shock.Zone.Should().Be(ZoneType.Graveyard, "the original resolved; countering the copy moved no card");
    }

    // ── A face-down permanent turned face up is the same object (CR 708.8) ──

    [Fact]
    public async Task ASpellTargetingAFaceDownCreature_StillResolves_AfterItIsTurnedFaceUp()
    {
        var bears = (Creature)_game.Place(Alice, "Grizzly Bears", ZoneType.Library);
        var faceDown = Majik.Core.Effects.ManifestEffect.Resolve(Alice, _game.Services.Zones)!;
        var doomBlade = _game.Place(Bob, "Doom Blade", ZoneType.Hand);
        _game.AddMana(Bob, "1B");
        _game.SetTurn(Bob);

        (await _game.CastAsync(Bob, doomBlade, faceDown)).Should().BeTrue();
        faceDown.TryTurnFaceUp(_game.Services.Zones).Should().BeSameAs(bears);
        await _game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Graveyard,
            "CR 708.8: turning it face up made no new object, so it is still Doom Blade's target and is destroyed");
    }
}
