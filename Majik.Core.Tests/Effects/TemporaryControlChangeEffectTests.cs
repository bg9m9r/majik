using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// Engine-level coverage for the Threaten / Act of Treason primitive
/// (<see cref="TemporaryControlChangeEffect"/>, CR 613.2 + CR 514.2). A
/// temporary control swap must (a) actually change
/// <see cref="Majik.Core.Cards.Permanent.Controller"/> so combat / priority
/// honour it, and (b) revert to the prior controller at the cleanup step.
/// </summary>
public class TemporaryControlChangeEffectTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void Register_SwapsRealController_Immediately()
    {
        var continuous = _game.Services.Effects;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var bear = _game.Place(bob, new Creature("Bear", "1G", 2, 2));

        continuous.Register(new TemporaryControlChangeEffect(bear, alice));

        bear.Controller.Should().BeSameAs(alice,
            "CR 613.2 — temporary control change swaps the real controller so combat honours it");
    }

    [Fact]
    public void ExpireEndOfTurn_RestoresPriorController()
    {
        var continuous = _game.Services.Effects;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var bear = _game.Place(bob, new Creature("Bear", "1G", 2, 2));

        continuous.Register(new TemporaryControlChangeEffect(bear, alice));
        bear.Controller.Should().BeSameAs(alice);

        continuous.ExpireEndOfTurn();

        bear.Controller.Should().BeSameAs(bob,
            "CR 514.2 — control reverts to the owner/prior controller at the cleanup step");
    }

    [Fact]
    public async Task StolenCreature_CanAttackWithHaste_ThenRevertsAtCleanup()
    {
        var continuous = _game.Services.Effects;

        var alice = _game.Alice;
        var bob = _game.Bob;
        for (var i = 0; i < 5; i++)
        {
            _game.Place(alice, "Mountain", ZoneType.Library);
        }

        // Bob's tapped, summoning-sick bear — Alice will Threaten it.
        var bear = _game.Place(bob, new Creature("Bear", "1G", 2, 2));
        bear.Tap();
        bear.HasSummoningSickness = true; // control gained this turn ⇒ sick (CR 302.6)

        // Threaten template: gain control until EOT + untap + haste until EOT.
        continuous.Register(new TemporaryControlChangeEffect(bear, alice));
        bear.Untap();
        continuous.Register(new GrantKeywordUntilEndOfTurnEffect(bear, "Haste"));

        // Mid-turn the stolen bear is Alice's and combat-ready.
        bear.Controller.Should().BeSameAs(alice);
        bear.IsTapped.Should().BeFalse("Threaten untaps the stolen creature");
        CombatAbilities.HasHaste(bear).Should().BeTrue("Threaten grants haste until end of turn");

        // CR 508.1a — attacker validation reads the real controller + haste.
        var validator = new CombatValidator();
        validator.CanAttack(bear, alice).Should().BeTrue(
            "the stolen creature attacks for its new controller this turn (untapped + haste)");

        _game.SetAgent(alice, new DeterministicBotAgent());
        _game.SetAgent(bob, new DeterministicBotAgent());

        await _game.RunTurnAsync(alice, turn: 2);

        // CR 514.2 — after cleanup, control reverts and the haste grant ends.
        bear.Controller.Should().BeSameAs(bob, "control reverts to the owner at cleanup (CR 514.2)");
        CombatAbilities.HasHaste(bear).Should().BeFalse("the until-EOT haste grant ends at cleanup");
    }

    [Fact]
    public void TargetLeavesPlay_PruneFiresRevert_NoThrow()
    {
        var continuous = _game.Services.Effects;
        var alice = _game.Alice;
        var bob = _game.Bob;

        var bear = _game.Place(bob, new Creature("Bear", "1G", 2, 2));

        continuous.Register(new TemporaryControlChangeEffect(bear, alice));
        bear.Controller.Should().BeSameAs(alice);

        // Creature dies before cleanup → effect goes inactive → Prune drops it.
        _game.Services.Zones.MoveCard(bear, ZoneType.Battlefield, ZoneType.Graveyard);
        continuous.Prune();

        // Reverting control on a permanent that has left the battlefield is a
        // harmless no-op; the test asserts the prune path does not throw.
        continuous.ExpireEndOfTurn();
    }
}
