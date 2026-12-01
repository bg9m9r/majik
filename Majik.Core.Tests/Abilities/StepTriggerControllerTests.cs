using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// #4225 — "your &lt;step&gt;" follows the source permanent's current
/// controller (CR 108.4, 110.2), and the ability's controller is the player
/// who controlled the source when it triggered (CR 603.3a). A delayed trigger
/// keeps the player it was created for (CR 603.7d).
/// </summary>
public sealed class StepTriggerControllerTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private Creature OnAlicesBattlefield()
    {
        var c = new Creature("Rotting Regisaur", "{2}{B}", 7, 6) { Owner = _alice, Controller = _alice };
        c.SetZone(ZoneType.Battlefield);
        return c;
    }

    private static TriggeredAbility Upkeep(object source, Player builtFor) =>
        new(source, builtFor, Triggers.OnStepBegin(builtFor, StepStateType.Upkeep),
            activeZones: new[] { ZoneType.Battlefield });

    [Fact]
    public void AStolenPermanentsYourUpkeep_IsTheThiefsUpkeep()
    {
        var card = OnAlicesBattlefield();
        var trigger = Upkeep(card, _alice);
        card.ChangeController(_bob);

        trigger.IsTriggered(new StepStartedEvent(StepStateType.Upkeep, _bob)).Should().BeTrue();
        trigger.IsTriggered(new StepStartedEvent(StepStateType.Upkeep, _alice)).Should().BeFalse();
    }

    [Fact]
    public void TheAbilitysController_IsTheSourcesControllerWhenItTriggered()
    {
        var card = OnAlicesBattlefield();
        var trigger = Upkeep(card, _alice);
        card.ChangeController(_bob);
        trigger.NoteSourceWhenTriggered(waitsForTheStack: true);

        trigger.Controller.Should().BeSameAs(_bob);
        // CR 603.3a — it stays Bob's even if control changes back before it resolves.
        card.ChangeController(_alice);
        trigger.Controller.Should().BeSameAs(_bob);
        trigger.ControllerWhenTriggered.Should().BeSameAs(_bob);
    }

    [Fact]
    public void AnUnstolenPermanent_KeepsItsOwnersUpkeep()
    {
        var card = OnAlicesBattlefield();
        var trigger = Upkeep(card, _alice);
        trigger.IsTriggered(new StepStartedEvent(StepStateType.Upkeep, _alice)).Should().BeTrue();
        trigger.IsTriggered(new StepStartedEvent(StepStateType.Upkeep, _bob)).Should().BeFalse();
    }

    [Fact]
    public void ADelayedTrigger_KeepsThePlayerItWasCreatedFor()
    {
        var card = OnAlicesBattlefield();
        var delayed = new DelayedTriggeredAbility(card, _alice, Triggers.OnStepBegin(_alice, StepStateType.Upkeep));
        card.ChangeController(_bob);

        delayed.IsTriggered(new StepStartedEvent(StepStateType.Upkeep, _alice)).Should().BeTrue();
        delayed.IsTriggered(new StepStartedEvent(StepStateType.Upkeep, _bob)).Should().BeFalse();
        delayed.NoteSourceWhenTriggered(waitsForTheStack: true);
        delayed.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void ACardOffTheBattlefield_UsesThePlayerItWasBuiltFor()
    {
        var card = new Creature("Squee, Goblin Nabob", "{2}{R}", 1, 1) { Owner = _alice, Controller = _alice };
        card.SetZone(ZoneType.Graveyard);
        var trigger = new TriggeredAbility(card, _alice, Triggers.OnStepBegin(_alice, StepStateType.Upkeep),
            activeZones: new[] { ZoneType.Graveyard });
        trigger.IsTriggered(new StepStartedEvent(StepStateType.Upkeep, _alice)).Should().BeTrue();
        trigger.Controller.Should().BeSameAs(_alice);
    }
}
