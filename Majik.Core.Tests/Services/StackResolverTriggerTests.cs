using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Services;

public class StackResolverTriggerTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private StackResolver _resolver => _game.Services.Resolver;
    private Player _alice => _game.Alice;

    [Fact]
    public void ResolveTop_TriggerWithInterveningIfFalse_CountersWithoutEffects()
    {
        var ran = false;
        var source = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        var ability = new TriggeredAbility(source, _alice,
            Triggers.OnEnterBattlefieldSelf(source),
            effects: new IEffect[] { new Effect("eff", () => ran = true) },
            interveningIf: () => false);
        _stack.Push(ability);

        TriggeredAbilityCounteredEvent? countered = null;
        _game.Services.EventBus.Subscribe<TriggeredAbilityCounteredEvent>(e => countered = e);

        _resolver.ResolveTop(_stack);

        ran.Should().BeFalse();
        countered.Should().NotBeNull();
        countered!.Ability.Should().BeSameAs(ability);
        _stack.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void ResolveTop_TriggerWithInterveningIfTrue_ResolvesEffects()
    {
        var ran = false;
        var source = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        var ability = new TriggeredAbility(source, _alice,
            Triggers.OnEnterBattlefieldSelf(source),
            effects: new IEffect[] { new Effect("eff", () => ran = true) },
            interveningIf: () => true);
        _stack.Push(ability);

        _resolver.ResolveTop(_stack);

        ran.Should().BeTrue();
        _stack.IsEmpty.Should().BeTrue();
    }
}
