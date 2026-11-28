using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// CR 732.1 — a card cast from the graveyard (or exile) is moved to the stack
/// late, once its costs are paid. If the cast then fails before the spell is
/// pushed, the card goes back to the zone it came from instead of being left
/// in the Stack zone with no stack object (issue 3609).
/// </summary>
public class NonHandCastRewindTests
{
    private readonly EventBus _bus = new();
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly SpellCastFlow _flow;
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    public NonHandCastRewindTests()
    {
        _stack = new Majik.Core.Stack.Stack(_bus);
        _flow = new SpellCastFlow(_stack, new Majik.Core.Services.ZoneService(_bus), _bus);
    }

    [Fact]
    public async Task AFlashbackCastThatFailsAfterTheLateMove_ReturnsTheCardToTheGraveyard()
    {
        var spell = new Sorcery("Sift Through Time", "{1}{U}");
        spell.SetOwner(_alice);
        spell.SetController(_alice);
        spell.SetZone(ZoneType.Graveyard);
        _alice.Zones.Graveyard.AddCard(spell);
        var agent = new ScriptedAgent();
        agent.QueueMana(ManaPayment.Empty);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);
        var definition = SpellDefinition.Vanilla(_ => Array.Empty<IEffect>());
        var cost = new FailsAfterTheLateMove(new FlashbackAlternativeCost(ManaCost.Zero), () => spell.Zone == ZoneType.Stack);

        var cast = () => _flow.CastAsync(_alice, spell, definition, agent, ctx, alternativeCost: cost);

        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*after the late move*");
        cost.ReachedWhileOnStack.Should().BeTrue("the failure is in the window after the late move to the stack");
        spell.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(spell);
        _stack.GetAll().Should().BeEmpty();
        _stack.BeingCast.Should().BeEmpty();
    }

    /// <summary>A real flashback cost whose <see cref="IAlternativeCost.PostResolutionZone"/>
    /// (read only when the spell object is stamped, after the late move)
    /// throws.</summary>
    private sealed class FailsAfterTheLateMove(IAlternativeCost inner, Func<bool> onStack) : IAlternativeCost
    {
        public bool ReachedWhileOnStack { get; private set; }
        public string Description => inner.Description;
        public ManaCost AlternativeManaCost => inner.AlternativeManaCost;
        public bool CanCastFor(ICard card, Player caster) => inner.CanCastFor(card, caster);
        public void OnResolved(ICard card, Player caster) => inner.OnResolved(card, caster);

        public ZoneType? PostResolutionZone
        {
            get
            {
                ReachedWhileOnStack = onStack();
                throw new InvalidOperationException("failure after the late move");
            }
        }
    }
}
