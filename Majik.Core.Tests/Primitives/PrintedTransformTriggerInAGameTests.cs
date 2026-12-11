using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.StateMachine;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Primitives;

public sealed class PrintedTransformTriggerInAGameTests
{
    [Fact]
    public async Task BystanderChecksTheTriggeredAbilityControllersLifeGainOnResolution()
    {
        using var game = new TestGame();
        var bystander = (Permanent)game.Enter(game.Alice, "Panicked Bystander");
        game.SetTurn(game.Alice);
        game.Alice.GainLife(3);
        game.Services.EventBus.Publish(new StepStartedEvent(StepStateType.End, game.Alice));
        game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);
        Assert.Equal(1, game.Services.Stack.Count);

        // CR 109.5, 603.3a, 603.4. The original controller still controls the trigger.
        game.Services.Effects.Register(ControlEffects.Gain(bystander, game.Bob));
        Assert.Same(game.Bob, bystander.Controller);
        await game.ResolveAsync();

        Assert.Equal("Cackling Culprit", bystander.Name);
        Assert.Same(game.Bob, bystander.Controller);
    }
}
