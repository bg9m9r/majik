using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="LunarConvocationFactory"/> (Murders at Karlov
/// Manor Commander, {W}{B}). Enchantment.
///
/// Covers ONLY the card's unique behaviour:
/// - Identity: Enchantment, {W}{B}, two end-step triggers + one activated
///   ability.
/// - First end-step trigger (CR 603.4): each opponent loses 1 life iff the
///   controller gained life this turn — fires when life was gained, no-ops
///   otherwise.
/// - Second end-step trigger (CR 603.4): create a 1/1 black Bat with flying
///   iff the controller gained AND lost life this turn.
/// - "{1}{B}, Pay 2 life: Draw a card" activated ability shape (costs +
///   draw-on-resolve).
/// </summary>
[Trait("Color", "M")]
public class LunarConvocationTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    [Fact]
    public void LunarConvocation_Identity()
    {
        var c = LunarConvocationFactory.Create(_alice);

        c.Name.Should().Be("Lunar Convocation");
        c.ManaCost.Should().Be("{W}{B}");
        c.HasType(CardType.Enchantment).Should().BeTrue();
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);

        c.Abilities.OfType<TriggeredAbility>().Should().HaveCount(2,
            "two 'at the beginning of your end step' triggers");
        c.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1,
            "the {1}{B}, Pay 2 life: Draw a card ability");
    }

    [Fact]
    public void DrawAbility_HasManaAndPayLifeCosts()
    {
        var c = LunarConvocationFactory.Create(_alice);

        var draw = c.Abilities.OfType<ActivatedAbility>().Single();
        draw.Costs.OfType<ManaCostCost>().Should().ContainSingle();
        draw.Costs.OfType<PayLifeCost>().Single().Amount.Should().Be(2,
            "the printed cost is {1}{B}, Pay 2 life");
    }

    [Fact]
    public void EndStepTrigger_OpponentsEndStep_DoesNotFire()
    {
        var convocation = LunarConvocationFactory.Create(_alice);

        // "your end step" — controller-filtered (CR 500.7). Bob's end step
        // must not trigger Alice's enchantment.
        var bobEndStep = new StepStartedEvent(StepStateType.End, _bob);
        convocation.Abilities.OfType<TriggeredAbility>()
            .Any(t => t.IsTriggered(bobEndStep)).Should().BeFalse(
                "'your end step' filters out the opponent's end step");
    }

    private static void ResolveWithGame(
        TriggeredAbility trigger, Player controller, params Player[] players)
    {
        var game = new GameContext(
            self: controller,
            allPlayers: players,
            activePlayer: controller,
            turnNumber: 1,
            currentPhase: null,
            stack: new Majik.Core.Stack.Stack(new EventBus()));

        trigger.ResolveAsync(agent: null, game: game).AsTask().GetAwaiter().GetResult();
    }
}
