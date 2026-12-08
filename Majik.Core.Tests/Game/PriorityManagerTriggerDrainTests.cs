using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;

using Majik.Core.Game;
using Majik.Core.Players;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// PriorityManager must drain pending triggers onto the stack BEFORE granting
/// priority (Rule 603.3 — triggered abilities go on the stack the next time a
/// player would receive priority).
/// </summary>
public class PriorityManagerTriggerDrainTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private TriggerManager _triggers => _game.Services.Triggers;
    private PriorityManager _priority => _game.Services.Priority;

    [Fact]
    public void InitializeForPhase_DrainsPendingTriggers_BeforeGivingPriority()
    {
        EnqueueEtbTrigger(_alice);
        _triggers.PendingCount.Should().Be(1);

        _priority.InitializeForPhase(_alice);

        _triggers.PendingCount.Should().Be(0);
        _stack.Count.Should().Be(1);
    }

    [Fact]
    public void PassPriority_DrainsNewlyPendingTriggers_BeforeNextPlayerGetsPriority()
    {
        _priority.InitializeForPhase(_alice);
        EnqueueEtbTrigger(_alice);

        _priority.PassPriority();

        _triggers.PendingCount.Should().Be(0);
        _stack.Count.Should().Be(1);
    }

    [Fact]
    public void InitializeForPhase_NoPendingTriggers_PushesNothing()
    {
        _priority.InitializeForPhase(_alice);

        _stack.IsEmpty.Should().BeTrue();
    }

    private void EnqueueEtbTrigger(Player controller)
    {
        var source = new Creature($"S-{Guid.NewGuid()}", "1G", 2, 2) { Owner = controller };
        var ability = new TriggeredAbility(source, controller,
            Triggers.OnEnterBattlefieldSelf(source));
        _triggers.RegisterTriggeredAbility(ability);
        _game.Enter(controller, source);
    }
}
