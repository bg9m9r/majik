using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #5204 — granted abilities a real game cannot reach yet (Splinter Twin is
/// refused, #4790): "you" in them is the bearer's controller (CR 109.5, 113.8).
/// The real games are <c>GrantedAbilitiesFollowControlInAGameTests</c>.
/// </summary>
public sealed class GrantedAbilitiesFollowControlTests
{
    /// <summary>Kaldra Compleat's "Whenever this creature deals combat damage
    /// to a creature" is the equipped creature's ability, so its controller's,
    /// not the Equipment's (CR 113.7).</summary>
    [Fact]
    public void KaldrasGrantedTrigger_IsTheEquippedCreatures()
    {
        var game = new TestGame();
        var kaldra = game.Place(game.Alice, KaldraCompleatFactory.Create(
            game.Alice, game.Services.Effects, game.Services.Triggers, game.Services.Zones));
        var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        kaldra.AttachTo(bears);
        game.Services.Effects.SyncAbilityGrants();

        var trigger = bears.Abilities.OfType<TriggeredAbility>().Should().ContainSingle().Subject;
        trigger.Source.Should().BeSameAs(bears);
        trigger.Controller.Should().BeSameAs(game.Bob);
        bears.SetController(game.Alice);
        trigger.Controller.Should().BeSameAs(game.Alice);
    }

    [Fact]
    public void AGrant_WhoseAbilityHasAnotherSource_IsRefused()
    {
        var game = new TestGame();
        var other = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var bears = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var grant = AbilityEffects.Gains(bears, GrantedAbility.Triggered("x",
            _ => new TriggeredAbility(other, game.Alice, Triggers.OnDies(other))));

        var register = () => { game.Services.Effects.Register(grant); grant.Sync(); };

        register.Should().Throw<InvalidOperationException>().WithMessage("*must have it as its source*");
    }

    /// <summary>The granted death trigger's "you create a Treasure token" is the
    /// player the resolving ability belongs to, not Fake Your Own Death's
    /// caster.</summary>
    [Fact]
    public async Task FakeYourOwnDeathsTreasure_IsTheCreaturesControllers()
    {
        var game = new TestGame();
        var bears = (Creature)game.Place(game.Bob, "Grizzly Bears");

        FakeYourOwnDeathFactory.Resolve(game.Alice, bears, o => o, game.Services.Zones);
        var trigger = bears.Abilities.OfType<TriggeredAbility>().Single();
        await trigger.ResolveAsync(null, null);

        game.Bob.Zones.Battlefield.GetCards().Should().Contain(c => c.Name == "Treasure");
        game.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Treasure");
    }

    /// <summary>Splinter Twin's "{T}: Create a token that's a copy of this
    /// creature" makes the activator's token.</summary>
    [Fact]
    public async Task SplinterTwinsToken_IsTheActivators()
    {
        var game = new TestGame();
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var twin = SplinterTwinFactory.Create(game.Alice, game.Services.EventBus, game.Services.Zones, game.Services.Triggers, game.Services.Effects);
        game.Place(game.Alice, twin);
        twin.AttachTo(bears);
        game.Services.Effects.SyncAbilityGrants();
        bears.SetController(game.Bob);
        var ability = bears.Abilities.OfType<ActivatedAbility>().Single();

        // The game's logical clock, which the "next end step" is measured by.
        using (game.Game.EnterScope())
        foreach (var effect in ability.Effects)
            await effect.ExecuteAsync(ResolutionContext.For(game.Bob, null, null, ability.ChosenTargets, default, source: bears));

        game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle(p => p.IsToken);
        game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().NotContain(p => p.IsToken);

        // "Exile that token at the beginning of the next end step", whoever has it then.
        var token = game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken);
        token.SetController(game.Alice);
        await game.BeginStepAsync(StepStateType.End);

        token.Zone.Should().Be(ZoneType.Exile);
        game.Alice.Zones.Battlefield.GetCards().Should().NotContain(token);
    }
}
