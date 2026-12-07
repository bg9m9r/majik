using System.Reflection;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4507 — one <see cref="Majik.Core.Game.Game"/> and one
/// <see cref="GameBuilder"/>: <see cref="GameFacade"/> runs the game the
/// builder makes and holds no service of its own.
/// </summary>
public class GameBuilderTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Wastes(int count) =>
        Enumerable.Range(0, count).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!)).ToList();

    private static GameSetup Setup(GameOptions options, IReadOnlyList<ICard>? sideboard = null) => new(
        [new SeatSetup("Alice", Wastes(3), sideboard), new SeatSetup("Bob", Wastes(3))], Repo, options);

    [Fact]
    public void EveryServiceOfABuiltGame_IsThere()
    {
        var game = GameBuilder.Build(Setup(new GameOptions()));

        foreach (var property in typeof(GameServices).GetProperties(BindingFlags.Instance | BindingFlags.Public))
            property.GetValue(game.Services).Should().NotBeNull(property.Name);
        game.Services.Players().Should().Equal(game.Players);
        game.Services.Combat.AttackRestrictions.Should().BeSameAs(game.Services.AttackRestrictions);
        game.Players.Should().OnlyContain(p => ReferenceEquals(p.Game, game));
    }

    [Fact]
    public void TheFacadeAndItsDriver_UseTheGamesServices()
    {
        var facade = GameFacade.Create("Alice", "Bob", Wastes(3), Wastes(3), cardRepo: Repo);
        var game = facade.Game;

        facade.Alice.Should().BeSameAs(game.Players[0]);
        facade.Bob.Game.Should().BeSameAs(game);
        facade.Services.Should().BeSameAs(game.Services);
        facade.Replacements.Should().BeSameAs(game.Services.Replacements);
        facade.ContinuousEffects.Should().BeSameAs(game.Services.Effects);
        facade.Triggers.Should().BeSameAs(game.Services.Triggers);
        facade.LandDrops.Should().BeSameAs(game.Services.LandDrops);
        facade.EventBus.Should().BeSameAs(game.Services.EventBus);

        var driver = new GameDriver(game, game.Players,
            game.Players.ToDictionary(p => p, p => (IPlayerAgent)new ScriptedAgent()));
        driver.ControlPlayers.Should().BeSameAs(game.Services.ControlPlayers);
        driver.ExtraTurns.Should().BeSameAs(game.Services.ExtraTurns);
    }

    private sealed class Watcher : IGameObserver
    {
        public List<(string Hook, int Library, int Sideboard, bool Seated)> Seen { get; } = [];

        public void Attach(Majik.Core.Game.Game game) => Note("attach", game);
        public void Built(Majik.Core.Game.Game game) => Note("built", game);

        private void Note(string hook, Majik.Core.Game.Game game) => Seen.Add((hook,
            game.Players[0].Zones.Library.GetCards().Count(),
            game.Players[0].Zones.Sideboard.GetCards().Count(),
            game.Players.All(p => ReferenceEquals(p.Game, game))));
    }

    [Fact]
    public void AnObserver_IsAttachedBeforeAnyCard_AndToldWhenEveryCardIsIn()
    {
        var watcher = new Watcher();

        GameFacade.Create(Setup(new GameOptions { Observers = [watcher] }, sideboard: Wastes(2)));

        watcher.Seen.Should().Equal(("attach", 0, 0, true), ("built", 3, 2, true));
    }

    [Fact]
    public void ProcessWideSwitches_AreReadOnceWhenTheGameIsBuilt()
    {
        GameFacade facade;
        using (LandsBuiltByDefinition.BuildFromTextFor("Urza's Tower"))
        {
            facade = GameFacade.Create("Alice", "Bob", Wastes(1), Wastes(1), cardRepo: Repo,
                routeThroughNamedFactories: false);
        }

        facade.Game.Options.LandsBuiltFromText.Should().BeEquivalentTo("Urza's Tower");
        facade.Game.Options.RouteThroughNamedFactories.Should().BeFalse();
    }

    [Fact]
    public void AFacade_SeatsExactlyTwo()
    {
        var setup = new GameSetup([new SeatSetup("Alice", [])], Cards: null, new GameOptions());

        FluentActions.Invoking(() => GameFacade.Create(setup)).Should().Throw<ArgumentException>();
    }
}
