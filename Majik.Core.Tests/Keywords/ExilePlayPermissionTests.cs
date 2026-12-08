using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Keywords;

/// <summary>
/// Unit tests for <see cref="ExilePlayPermission"/> — the reusable
/// "temporary play-this-exiled-card permission with an expiry moment"
/// primitive (CR 118.9 / 514.2). Centralizes the EOT-expiry bookkeeping the
/// impulse-draw family (Reckless Impulse, Light Up the Stage, March of
/// Reckless Joy) + Harnfel previously duplicated inline.
/// </summary>
[Trait("Color", "R")]
public class ExilePlayPermissionTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Card NewExiled(Player owner, string name = "Top", string cost = "{1}{R}")
    {
        var c = new Card(name, cost);
        c.SetOwner(owner);
        _game.Place(owner, c, ZoneType.Exile);
        return c;
    }

    // ── grant stamps the runtime permission ─────────────────────────────────

    [Fact]
    public void GrantUntil_StampsRuntimeExileCast_ForCaster()
    {
        var card = NewExiled(_alice);

        ExilePlayPermission.GrantUntil(
            card, _alice, card.ManaCostValue, ExilePlayExpiry.EndOfTurn);

        card.RuntimeExileCastAllowedCaster.Should().BeSameAs(_alice);
        card.RuntimeExileCastCost.Should().Be(card.ManaCostValue);

        // The same stamp ExileCastAlternativeCost consults — caster may cast,
        // nobody else.
        var alt = new ExileCastAlternativeCost("impulse", card.RuntimeExileCastCost!);
        alt.CanCastFor(card, _alice).Should().BeTrue();
        alt.CanCastFor(card, _bob).Should().BeFalse();
    }

    // ── EndOfTurn ("this turn") expiry — Harnfel ────────────────────────────

    [Fact]
    public void GrantUntil_EndOfTurn_ClearsAtTheCleanupOfTheCurrentTurn()
    {
        var bus = _game.Services.EventBus;
        var card = NewExiled(_alice);

        ExilePlayPermission.GrantUntil(
            card, _alice, card.ManaCostValue, ExilePlayExpiry.EndOfTurn, bus);

        card.RuntimeExileCastAllowedCaster.Should().BeSameAs(_alice);
        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _alice));
        card.RuntimeExileCastAllowedCaster.Should().BeNull(
            "this turn's cleanup ends \"this turn\" — grant revoked (CR 514.2)");
    }

    [Fact]
    public void GrantUntil_EndOfTurn_GrantedOnAnOpponentsTurn_ClearsAtThatTurnsCleanup()
    {
        var bus = _game.Services.EventBus;
        var card = NewExiled(_alice);

        // Alice's grant is made during Bob's turn (an instant-speed impulse).
        ExilePlayPermission.GrantUntil(
            card, _alice, card.ManaCostValue, ExilePlayExpiry.EndOfTurn, bus);

        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _bob));
        card.RuntimeExileCastAllowedCaster.Should().BeNull(
            "\"until end of turn\" ends at the current turn's cleanup, whoever's turn it is (CR 514.2)");
    }

    // ── EndOfYourNextTurn expiry — Reckless Impulse family ──────────────────

    [Fact]
    public void GrantUntil_EndOfYourNextTurn_OnOwnTurn_SurvivesThisCleanup_ClearsAtNextTurns()
    {
        var bus = _game.Services.EventBus;
        var card = NewExiled(_alice);

        ExilePlayPermission.GrantUntil(
            card, _alice, card.ManaCostValue, ExilePlayExpiry.EndOfYourNextTurn, bus);

        // This turn's cleanup (Alice's) — grant must survive.
        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _alice));
        card.RuntimeExileCastAllowedCaster.Should().BeSameAs(_alice,
            "this turn's cleanup is not the end of Alice's NEXT turn");

        // Bob's turn does not count.
        bus.Publish(new TurnStartedEvent(_bob, 2));
        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _bob));
        card.RuntimeExileCastAllowedCaster.Should().BeSameAs(_alice);

        // Alice's next turn's cleanup — grant clears.
        bus.Publish(new TurnStartedEvent(_alice, 3));
        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _alice));
        card.RuntimeExileCastAllowedCaster.Should().BeNull(
            "the cleanup of Alice's next turn ends the grant (CR 514.2)");
    }

    [Fact]
    public void GrantUntil_EndOfYourNextTurn_GrantedOnAnOpponentsTurn_ClearsAtTheCastersVeryNextTurn()
    {
        var bus = _game.Services.EventBus;
        var card = NewExiled(_alice);

        // Granted during Bob's turn 2 (an instant: March of Reckless Joy).
        ExilePlayPermission.GrantUntil(
            card, _alice, card.ManaCostValue, ExilePlayExpiry.EndOfYourNextTurn, bus);

        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _bob));
        card.RuntimeExileCastAllowedCaster.Should().BeSameAs(_alice);

        bus.Publish(new TurnStartedEvent(_alice, 3));
        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _alice));
        card.RuntimeExileCastAllowedCaster.Should().BeNull(
            "Alice's next turn is turn 3, so the grant ends at its cleanup (CR 514.2)");
    }

    // ── no bus = persists (test path) ───────────────────────────────────────

    [Fact]
    public void GrantUntil_NoBus_PersistsUntilManuallyCleared()
    {
        using var scope = EventBusRegistry.PushScope(); // no game: no live bus
        var card = NewExiled(_alice);

        var revoke = ExilePlayPermission.GrantUntil(
            card, _alice, card.ManaCostValue, ExilePlayExpiry.EndOfTurn, eventBus: null);

        card.RuntimeExileCastAllowedCaster.Should().BeSameAs(_alice,
            "without a bus the grant lingers until the returned revoke runs");

        revoke();
        card.RuntimeExileCastAllowedCaster.Should().BeNull(
            "the returned revoke action clears the per-card stamp");
    }

    // ── shared revocation for many cards under one window (Harnfel) ──────────

    [Fact]
    public void ScheduleRevocation_SharedWindow_ClearsAllCardsAtOnce()
    {
        var bus = _game.Services.EventBus;
        var c1 = NewExiled(_alice, "A");
        var c2 = NewExiled(_alice, "B");

        c1.GrantRuntimeExileCast(_alice, c1.ManaCostValue);
        c2.GrantRuntimeExileCast(_alice, c2.ManaCostValue);

        ExilePlayPermission.ScheduleRevocation(
            _alice, ExilePlayExpiry.EndOfTurn, bus,
            () => { c1.ClearRuntimeExileCast(); c2.ClearRuntimeExileCast(); });

        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _alice));

        c1.RuntimeExileCastAllowedCaster.Should().BeNull();
        c2.RuntimeExileCastAllowedCaster.Should().BeNull(
            "one shared subscription revokes every card stamped under the window");
    }

    [Fact]
    public void ScheduleRevocation_NoBusAndNoGame_ReportsTheMissingExpiry()
    {
        using var scope = EventBusRegistry.PushScope(); // no game: no live bus
        var card = NewExiled(_alice);
        card.GrantRuntimeExileCast(_alice, card.ManaCostValue);
        var reports = new List<string>();
        void OnReport(Exception ex, string context) { lock (reports) reports.Add($"{context}: {ex.Message}"); }
        Majik.Core.Game.EngineDiagnostics.Reported += OnReport;
        try
        {
            var act = () => ExilePlayPermission.ScheduleRevocation(
                _alice, ExilePlayExpiry.EndOfTurn, eventBus: null,
                () => card.ClearRuntimeExileCast());

            act.Should().NotThrow();
        }
        finally { Majik.Core.Game.EngineDiagnostics.Reported -= OnReport; }

        card.RuntimeExileCastAllowedCaster.Should().BeSameAs(_alice,
            "no bus = nothing scheduled; grant untouched");
        reports.Should().Contain(r => r.StartsWith("ExilePlayPermission: EndOfTurn exile-play permission"),
            "a permission that cannot expire is reported, never silent (#3613)");
    }

    [Fact]
    public void ScheduleRevocation_NoCapturedBus_UsesTheLiveGamesBus()
    {
        // #3613 — a card built by the card-name dispatcher has no captured
        // bus; the bus registered for the player at game start is used.
        using var scope = EventBusRegistry.PushScope();
        var bus = _game.Services.EventBus;
        EventBusRegistry.Set(_alice, bus);
        var card = NewExiled(_alice);
        card.GrantRuntimeExileCast(_alice, card.ManaCostValue);

        ExilePlayPermission.ScheduleRevocation(
            _alice, ExilePlayExpiry.EndOfTurn, eventBus: null, card.ClearRuntimeExileCast);

        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _alice));
        card.RuntimeExileCastAllowedCaster.Should().BeNull("the live game's bus carried the expiry");
    }

    // ── land-play half of CR 305.2 (Harnfel) ────────────────────────────────

    private Land NewExiledLand(Player owner, string name = "Forest")
    {
        var land = new Land(name);
        land.SetOwner(owner);
        _game.Place(owner, land, ZoneType.Exile);
        return land;
    }

    [Fact]
    public void GrantUntil_OnExiledLand_StampsLandPlayPermission()
    {
        // CR 305.2 / 601.1 — a LAND in a "you may play those cards this turn"
        // exile pile is PLAYED, not cast: it needs the land-play grant, not the
        // spell-cast grant (a cast grant never makes a land a legal play source).
        var land = NewExiledLand(_alice);

        ExilePlayPermission.GrantUntil(
            land, _alice, land.ManaCostValue, ExilePlayExpiry.EndOfTurn);

        land.RuntimeExileLandPlayAllowedPlayer.Should().BeSameAs(_alice,
            "an exiled land receives the land-play half of the play permission");

        ExilePlayPermission.PlayableLandsFromExile(_alice)
            .Should().ContainSingle().Which.Should().BeSameAs(land);
        ExilePlayPermission.PlayableLandsFromExile(_bob)
            .Should().BeEmpty("the grant nominates Alice only");
    }

    [Fact]
    public void GrantUntil_OnExiledLand_EndOfTurn_RevokesLandPlayPermission()
    {
        var bus = _game.Services.EventBus;
        var land = NewExiledLand(_alice);

        ExilePlayPermission.GrantUntil(
            land, _alice, land.ManaCostValue, ExilePlayExpiry.EndOfTurn, bus);

        land.RuntimeExileLandPlayAllowedPlayer.Should().BeSameAs(_alice);

        // First cleanup the player owns ends "this turn" — both halves clear.
        bus.Publish(new StepStartedEvent(StepStateType.Cleanup, _alice));
        land.RuntimeExileLandPlayAllowedPlayer.Should().BeNull(
            "the land-play grant expires with the rest of the permission (CR 514.2)");
        ExilePlayPermission.PlayableLandsFromExile(_alice).Should().BeEmpty();
    }

    [Fact]
    public void GrantUntil_OnExiledNonland_DoesNotStampLandPlayPermission()
    {
        // A nonland card under the same permission is castable (the cast half),
        // never land-playable — PlayableLandsFromExile must not surface it.
        var card = NewExiled(_alice);

        ExilePlayPermission.GrantUntil(
            card, _alice, card.ManaCostValue, ExilePlayExpiry.EndOfTurn);

        card.RuntimeExileLandPlayAllowedPlayer.Should().BeNull();
        ExilePlayPermission.PlayableLandsFromExile(_alice).Should().BeEmpty();
    }
}
