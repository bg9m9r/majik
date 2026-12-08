using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Abilities;

public class DelayedTriggeredAbilityTests
{
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private TriggerManager _manager => _game.Services.Triggers;
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void DelayedTrigger_FiresOnce_ThenUnregisters()
    {
        var card = new Instant("Source", "1") { Owner = _alice };
        var fires = 0;
        var ability = new DelayedTriggeredAbility(
            card, _alice,
            Triggers.OnCardDrawnByPlayer(_alice), About.NoObject,
            effects: new IEffect[] { new Effect("count", () => fires++) });
        _manager.RegisterDelayed(ability);

        // First draw — fires
        _bus.Publish(new CardDrawnEvent(card, _alice));
        _manager.PendingCount.Should().Be(1);
        _manager.PutPendingTriggersOnStack(_alice);
        _stack.Pop()!.Resolve();
        fires.Should().Be(1);
        _manager.IsRegistered(ability).Should().BeFalse();

        // Second draw — must NOT fire (ability auto-unregistered)
        _bus.Publish(new CardDrawnEvent(card, _alice));
        _manager.PendingCount.Should().Be(0);
        fires.Should().Be(1);
    }

    [Fact]
    public void DelayedTrigger_HasNoZoneRestriction_ByDefault()
    {
        var card = _game.Place(_alice, new Instant("Source", "1"), ZoneType.Graveyard);
        var ability = new DelayedTriggeredAbility(
            card, _alice,
            Triggers.OnCardDrawnByPlayer(_alice), About.NoObject);

        ability.ActiveZones.Should().Contain(ZoneType.Graveyard,
            because: "delayed triggers fire regardless of source zone (Rule 603.7d)");
    }

    [Fact]
    public void RegisterDelayed_Null_Throws()
    {
        _manager.Invoking(m => m.RegisterDelayed(null!))
            .Should().Throw<ArgumentNullException>();
    }
}
