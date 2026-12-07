using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// State-change triggered abilities (Rule 603.2c) are evaluated alongside SBAs.
/// </summary>
public class StateBasedActionsTriggerTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private TriggerManager _triggers => _game.Services.Triggers;
    private StateBasedActions _sba => _game.Services.StateBasedActions;

    [Fact]
    public void CheckStateBasedActions_FiresStateChangeTrigger_WhenConditionRises()
    {
        var threshold = false;
        var source = _game.Place(_alice, new Creature("Watcher", "1W", 1, 1));
        var stateChange = new StateChangeTriggerCondition(() => threshold);
        var ability = new TriggeredAbility(source, _alice, stateChange);
        _triggers.RegisterTriggeredAbility(ability);

        // Threshold not met yet — no trigger.
        _sba.CheckStateBasedActions(new[] { _alice }, Array.Empty<ICard>());
        _triggers.PendingCount.Should().Be(0);

        // Threshold flips true — trigger fires once.
        threshold = true;
        _sba.CheckStateBasedActions(new[] { _alice }, Array.Empty<ICard>());
        _triggers.PendingCount.Should().Be(1);
    }

    [Fact]
    public void CheckStateBasedActions_DoesNotRefire_WhileConditionStaysTrue()
    {
        var source = _game.Place(_alice, new Creature("Watcher", "1W", 1, 1));
        var ability = new TriggeredAbility(source, _alice,
            new StateChangeTriggerCondition(() => true));
        _triggers.RegisterTriggeredAbility(ability);

        _sba.CheckStateBasedActions(new[] { _alice }, Array.Empty<ICard>());
        _sba.CheckStateBasedActions(new[] { _alice }, Array.Empty<ICard>());

        _triggers.PendingCount.Should().Be(1);
    }
}
