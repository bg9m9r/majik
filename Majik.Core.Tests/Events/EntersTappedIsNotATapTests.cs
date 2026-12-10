using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Events;

/// <summary>
/// CR 614.1c / 110.5 — a permanent that enters tapped has that status as it
/// enters; it never "becomes tapped" (no tap happened). No tap event is
/// published, and "whenever ~ becomes tapped" does not trigger.
/// </summary>
[Collection(nameof(StaticRegistryCollection))]
public class EntersTappedIsNotATapTests : IDisposable
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private ReplacementBus _replacements => _game.Services.Replacements;
    private ZoneService _zones => _game.Services.Zones;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private TriggerManager _triggers => _game.Services.Triggers;

    public EntersTappedIsNotATapTests()
    {
        EventBusRegistry.Clear();
        EventBusRegistry.SetDefault(_bus);
    }

    public void Dispose()
    {
        EventBusRegistry.Clear();
        EventBusRegistry.SetDefault(null);
    }

    private Land PainfulLand()
    {
        // "Whenever this land becomes tapped, it deals 1 damage to you."
        var land = new Land("Painful Land");
        land.SetOwner(_alice); land.SetController(_alice);
        land.AddAbility(new TriggeredAbility(land, _alice, Triggers.OnThisBecomesTapped(land),
            effects: new IEffect[] { new Effect("1 damage to you", () => _alice.LoseLife(1)) },
            activeZones: new[] { ZoneType.Battlefield }));
        _replacements.Register(new EntersTappedReplacement(land));
        _game.Place(_alice, land, ZoneType.Hand);
        _triggers.BindCard(land);
        return land;
    }

    [Fact]
    public void EnteringTapped_PublishesNoTapEvent()
    {
        var land = PainfulLand();
        var taps = new List<PermanentTappedEvent>();
        _bus.Subscribe<PermanentTappedEvent>(taps.Add);

        _zones.MoveCardTo(land, ZoneType.Battlefield, controller: _alice);

        land.IsTapped.Should().BeTrue("CR 614.1c — it enters tapped");
        taps.Should().BeEmpty("entering tapped is not becoming tapped");
    }

    [Fact]
    public void EnteringTapped_DoesNotTriggerBecomesTapped_ButALaterTapDoes()
    {
        var land = PainfulLand();

        _zones.MoveCardTo(land, ZoneType.Battlefield, controller: _alice);
        _triggers.PutPendingTriggersOnStack(_alice);

        _stack.IsEmpty.Should().BeTrue("no tap happened");
        _alice.LifeTotal.Should().Be(20);

        land.Untap();
        land.Tap(_alice);
        _triggers.PutPendingTriggersOnStack(_alice);
        _stack.IsEmpty.Should().BeFalse("a real tap still triggers it");
    }
}