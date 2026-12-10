using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TestSupport;

/// <summary>What proves a <see cref="TestGame"/>'s scope is the current one.</summary>
internal static class GameScopeAssertions
{
    public static void ShouldBeTheCurrentGame(this TestGame game)
    {
        foreach (var player in game.Players)
        {
            ZoneServiceRegistry.Get(player).Should().BeSameAs(game.Services.Zones);
            EventBusRegistry.Get(player).Should().BeSameAs(game.Services.EventBus);
            AgentRegistry.Registered(player).Should().BeSameAs(game.Script(player));
        }
        LogicalClockScope.Current.Should().BeSameAs(game.Game.Clock);
    }
}

/// <summary>#4511 — the game's scope holds in the test body when the harness is
/// made by the test class: sync and async tests.</summary>
public class TestGameScopeFromTheConstructorTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void SyncTest_RunsInTheGamesScope() => _game.ShouldBeTheCurrentGame();

    [Fact]
    public async Task AsyncTest_StaysInTheGamesScope_AcrossAwaits()
    {
        _game.ShouldBeTheCurrentGame();
        await Task.Yield();
        _game.ShouldBeTheCurrentGame();
        await Task.Run(() => _game.ShouldBeTheCurrentGame());
        await Task.Delay(1);
        _game.ShouldBeTheCurrentGame();
    }
}

public class TestGameTests
{
    [Fact]
    public void MadeInTheTest_TheGamesScopeIsCurrent()
    {
        var game = new TestGame();

        game.ShouldBeTheCurrentGame();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ConcurrentGames_DoNotSeeEachOther(int _)
    {
        var flows = Enumerable.Range(0, 16).Select(__ => Task.Run(async () =>
        {
            var game = new TestGame();
            await Task.Yield();
            game.ShouldBeTheCurrentGame();
        }));

        await Task.WhenAll(flows);
    }

    [Fact]
    public void Seats_HaveLifeTotals_AndDecksBuiltTopFirst()
    {
        var game = new TestGame(
            alice: new(Deck: ["Mountain", "Lightning Bolt"], Sideboard: ["Duress"]),
            bob: new(Life: 3),
            carol: new());

        game.Players.Select(p => p.Name).Should().Equal("Alice", "Bob", "Carol");
        game.Bob.LifeTotal.Should().Be(3);
        game.Alice.Zones.Library.GetCards().Select(c => c.Name).Should().Equal("Mountain", "Lightning Bolt");
        game.Alice.Zones.Sideboard.GetCards().Select(c => c.Name).Should().Equal("Duress");
    }

    [Fact]
    public void Place_ARealCard_IsBuiltAsADeckCardAndJoinsTheGame()
    {
        var game = new TestGame();

        var cub = game.Place(game.Alice, "Grizzly Bears");

        cub.Zone.Should().Be(ZoneType.Battlefield);
        cub.Controller.Should().BeSameAs(game.Alice);
        game.Alice.Zones.Battlefield.GetCards().Should().Equal(cub);
        ((Permanent)cub).ActiveEffects.Should().BeSameAs(game.Services.Effects);
        ((Permanent)cub).HasSummoningSickness.Should().BeFalse();
    }

    [Fact]
    public void Place_ATestsOwnCard_IsOwnedByThePlayerUnlessItHasAnOwner()
    {
        var game = new TestGame();

        var mine = game.Place(game.Alice, new Creature("Bear", "1G", 2, 2));
        var theirs = new Creature("Wolf", "2G", 3, 3);
        theirs.ChangeOwner(game.Bob);
        game.Place(game.Alice, theirs);

        mine.Owner.Should().BeSameAs(game.Alice);
        theirs.Owner.Should().BeSameAs(game.Bob);
        theirs.Controller.Should().BeSameAs(game.Alice);
    }

    [Fact]
    public async Task Enter_IsARealEntry_WithItsTriggerAndSummoningSickness()
    {
        var game = new TestGame();
        var moves = game.Record<CardMovedEvent>();
        game.Place(game.Alice, "Forest", ZoneType.Library);

        var visionary = (Creature)game.Enter(game.Alice, "Elvish Visionary");
        await game.ResolveAsync();

        visionary.HasSummoningSickness.Should().BeTrue();
        moves.Should().ContainSingle(m => m.Card == visionary);
        game.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal("Forest");
    }

    [Fact]
    public async Task Cast_PaysThroughTheGame_AndResolvesOnResolve()
    {
        var game = new TestGame();
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");

        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();

        game.Services.Stack.Count.Should().Be(1, "a cast leaves the spell on the stack");
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
        game.Bob.LifeTotal.Should().Be(20);

        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(17);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        game.Services.Stack.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task Cast_TheGameRefuses_AtTheWrongTime()
    {
        var game = new TestGame();
        var divination = game.Place(game.Alice, "Divination", ZoneType.Hand);
        game.AddMana(game.Alice, "2U");
        game.SetTurn(game.Bob, StepStateType.Upkeep);

        (await game.CastAsync(game.Alice, divination)).Should().BeFalse("CR 307.1: a sorcery on an opponent's turn");

        divination.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task Resolve_PutsWaitingTriggersOnTheStack_AndAsksTheirController()
    {
        var game = new TestGame();
        var moves = game.Record<CardMovedEvent>();
        var ravenous = game.Place(game.Alice, "Elvish Visionary", ZoneType.Hand);
        game.Place(game.Alice, "Forest", ZoneType.Library);
        game.AddMana(game.Alice, "1G");

        await game.CastAsync(game.Alice, ravenous);
        await game.ResolveAsync();

        moves.Should().Contain(m => m.Card == ravenous && m.ToZone == ZoneType.Battlefield);
        game.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal("Forest");
    }

    [Fact]
    public void CheckStateBasedActions_RunsTheGamesOwn()
    {
        var game = new TestGame();
        var dead = game.Place(game.Alice, new Creature("Husk", "G", 0, 0));

        game.CheckStateBasedActions().Should().BeTrue();

        dead.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task BeginStep_AnnouncesTheStep_AndEmptiesPools()
    {
        var game = new TestGame();
        var steps = game.Record<StepStartedEvent>();
        game.AddMana(game.Alice, "R");

        await game.BeginStepAsync(StepStateType.End);

        steps.Select(s => s.StepType).Should().Equal(StepStateType.End);
        game.Alice.ManaPool.IsEmpty.Should().BeTrue();
        game.Context().CurrentPhase.Should().Be(StepStateType.End);
    }

    [Fact]
    public async Task RunTurn_TakesAWholeTurn()
    {
        var game = new TestGame(bob: new(Deck: ["Mountain", "Mountain"]));

        await game.RunTurnAsync(game.Bob);

        game.Bob.Zones.Hand.GetCards().Select(c => c.Name).Should().Equal("Mountain");
    }

    [Fact]
    public async Task SetAgent_AnswersInsteadOfTheScript()
    {
        var game = new TestGame();
        var bot = new ScriptedAgent { PlainAnswers = true };
        game.SetAgent(game.Alice, bot);
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");
        bot.QueueTargets([game.Bob]);

        await game.CastAsync(game.Alice, bolt);
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(17);
        AgentRegistry.Registered(game.Alice).Should().BeSameAs(bot);
    }

    [Fact]
    public void Context_IsTheOneTheGameGivesAPlayer()
    {
        var game = new TestGame();
        game.SetTurn(game.Bob, StepStateType.Draw, turn: 4);

        var ctx = game.Context(game.Alice);

        ctx.Self.Should().BeSameAs(game.Alice);
        ctx.ActivePlayer.Should().BeSameAs(game.Bob);
        ctx.TurnNumber.Should().Be(4);
        ctx.CurrentPhase.Should().Be(StepStateType.Draw);
        ctx.Stack.Should().BeSameAs(game.Services.Stack);
        ctx.TurnState.Should().NotBeNull();
    }

    [Fact]
    public async Task Activate_GoesOnTheStack_AndReportsTrue()
    {
        var game = new TestGame();
        var land = game.Place(game.Alice, new Land("L"));
        var ability = new Majik.Core.Abilities.ActivatedAbility(land, game.Alice);
        land.AddAbility(ability);

        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();

        game.Services.Stack.Count.Should().Be(1);
    }

    [Fact]
    public async Task Activate_TheGameRefuses_ReportsFalse()
    {
        // The activation dispatcher reverses a refused activation and tells
        // the player (CR 732.1) without reporting it to the loop: the
        // harness must still say it was refused, or a test asserting a
        // refusal passes on a successful activation and the reverse.
        var game = new TestGame();
        var land = game.Place(game.Alice, new Land("L"));
        var ability = new Majik.Core.Abilities.ActivatedAbility(land, game.Alice, canActivateCheck: () => false);
        land.AddAbility(ability);

        (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse();

        game.Services.Stack.IsEmpty.Should().BeTrue();
    }
}
