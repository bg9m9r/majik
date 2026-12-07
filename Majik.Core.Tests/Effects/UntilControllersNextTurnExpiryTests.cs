using FluentAssertions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

/// <summary>
/// CR 514.2 — "until your next turn" controller-keyed duration. Proves the
/// effect survives the cleanup of the turn it was created on AND the whole
/// intervening opponent turn, then ends precisely at its controller's next
/// untap step — the behaviour that distinguishes it from "until end of turn".
/// </summary>
public class UntilControllersNextTurnExpiryTests
{
    private readonly TestGame _game = new();

    private (ContinuousEffectsService continuous, Player alice, Player bob) BuildGame()
    {
        var alice = _game.Alice;
        var bob = _game.Bob;
        foreach (var p in new[] { alice, bob })
        {
            for (var i = 0; i < 10; i++)
            {
                _game.Place(p, "Mountain", ZoneType.Library);
            }

            _game.SetAgent(p, new DeterministicBotAgent());
        }

        return (_game.Services.Effects, alice, bob);
    }

    [Fact]
    public async Task Pump_PersistsThroughOpponentTurn_EndsAtControllersNextUntap()
    {
        var (continuous, alice, bob) = BuildGame();

        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2));

        // Alice's turn (T2): Liliana-style "-2/-1 until your next turn".
        // RunTurnAsync fires TurnStartedEvent → continuous.CurrentTurnNumber = 2,
        // so the effect is stamped CreatedOnTurn = 2 inside this turn.
        // Register the effect as if inside Alice's turn 2 (after the untap step
        // that already elapsed). Stamp the turn number so the gate matches the
        // live run's TurnStartedEvent.
        continuous.CurrentTurnNumber = 2;
        continuous.Register(new PumpUntilControllersNextTurnEffect(bear, -2, -1, alice));
        bear.Power.Should().Be(0, "the -2/-1 is live during Alice's turn");
        bear.Toughness.Should().Be(1);

        // Run Alice's turn 2 to completion — the end-of-turn cleanup must NOT
        // drop this effect (it is NOT until-end-of-turn).
        await _game.RunTurnAsync(alice, turn: 2);
        bear.Power.Should().Be(0, "until-your-next-turn survives its creation turn's cleanup");
        bear.Toughness.Should().Be(1);

        // Bob's turn (T3) — the opponent turn between. Still must persist.
        await _game.RunTurnAsync(bob, turn: 3);
        bear.Power.Should().Be(0, "until-your-next-turn survives the intervening opponent turn");
        bear.Toughness.Should().Be(1);

        // Alice's NEXT turn (T4) — the untap step ends the effect.
        await _game.RunTurnAsync(alice, turn: 4);
        bear.Power.Should().Be(2, "the effect ends at the controller's next untap step");
        bear.Toughness.Should().Be(2);
    }

    [Fact]
    public async Task EndOfTurnSweep_DoesNotDrop_ControllerKeyedEffect()
    {
        // Direct contrast against the EOT sweep: the controller-keyed flavour
        // must be untouched by ExpireEndOfTurn (would otherwise wear off a full
        // turn early).
        var (continuous, alice, _) = BuildGame();

        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2));

        continuous.CurrentTurnNumber = 2;
        continuous.Register(new PumpUntilControllersNextTurnEffect(bear, -2, -1, alice));
        bear.Power.Should().Be(0);

        continuous.ExpireEndOfTurn();
        bear.Power.Should().Be(0, "EOT sweep ignores ExpiresAtControllersNextTurn effects");
    }

    [Fact]
    public void SameTurnUntap_DoesNotDropEffect()
    {
        // The controller's untap on the SAME turn the effect was created must
        // be a no-op (the untap already elapsed before the effect resolved).
        var (continuous, alice, _) = BuildGame();

        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2));

        continuous.CurrentTurnNumber = 5;
        continuous.Register(new PumpUntilControllersNextTurnEffect(bear, -2, -1, alice));

        // Same turn number → skip.
        continuous.ExpireAtControllersNextUntap(alice, turnNumber: 5);
        bear.Power.Should().Be(0, "the creation turn's untap does not end the effect");

        // Controller's NEXT turn → drop.
        continuous.ExpireAtControllersNextUntap(alice, turnNumber: 7);
        bear.Power.Should().Be(2, "the controller's next untap ends it");
    }

    [Fact]
    public void OpponentUntap_DoesNotDropEffect()
    {
        var (continuous, alice, bob) = BuildGame();

        var bear = _game.Place(alice, new Creature("Bear", "1G", 2, 2));

        continuous.CurrentTurnNumber = 2;
        continuous.Register(new PumpUntilControllersNextTurnEffect(bear, -2, -1, alice));

        // Bob's untap (different controller) must not end an Alice-keyed effect.
        continuous.ExpireAtControllersNextUntap(bob, turnNumber: 3);
        bear.Power.Should().Be(0, "only the EXPIRY controller's untap ends the effect");
    }

    [Fact]
    public void UntilNextTurnOf_ReplacesTheEndOfTurnDuration_OfAnyEffect_AndRunsItsTeardownOnce()
    {
        // CR 611.2b, 514.2 — an effect that would end in the cleanup step (Karn's animation) given
        // "until <player>'s next turn" survives the cleanup and ends when that player's next turn begins.
        var continuous = _game.Services.Effects;
        var alice = _game.Alice;
        var bob = _game.Bob;
        var torn = 0;
        var eot = new EndOfTurnTeardown(() => torn++);
        var untilNext = new EndOfTurnTeardown(() => torn++).UntilNextTurnOf(alice);
        continuous.CurrentTurnNumber = 1;
        continuous.Register(eot);
        continuous.Register(untilNext);

        continuous.ExpireEndOfTurn();
        continuous.RegisteredEffects.Should().NotContain(eot, "the control: an end-of-turn effect ends in the cleanup step");
        continuous.RegisteredEffects.Should().Contain(untilNext, "the cleanup step does not end an until-next-turn effect");

        continuous.ExpireAtControllersNextUntap(bob, turnNumber: 2);
        continuous.RegisteredEffects.Should().Contain(untilNext, "Bob's untap is not Alice's next turn");

        continuous.ExpireAtControllersNextUntap(alice, turnNumber: 1);
        continuous.RegisteredEffects.Should().Contain(untilNext, "the turn it was created on is not her next turn");

        continuous.ExpireAtControllersNextUntap(alice, turnNumber: 3);
        continuous.RegisteredEffects.Should().NotContain(untilNext);
        torn.Should().Be(2, "each teardown ran once, as its duration ended");
    }

    /// <summary>An effect that ends at end of turn, the shape the until-your-next-turn duration replaces.</summary>
    private sealed class EndOfTurnTeardown(Action onExpired) : ContinuousEffect
    {
        public override Layer Layer => Layer.Abilities;
        public override bool ExpiresAtEndOfTurn => true;
        public override bool ChangesCharacteristics => false;
        public override bool AppliesTo(Creature creature) => false;
        public override void Apply(CreatureCharacteristics chars) { }
        public override void OnExpired() => onExpired();
    }
}
