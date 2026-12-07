using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// The one entry point that builds a game: its players, its services and its
/// cards. <c>GameFacade.Create</c> builds through it.
///
/// <para>The build ORDER is part of the contract: object ids are minted in
/// construction order under <see cref="DeterministicIdScope"/>, so players,
/// then each seat's deck, then each seat's sideboard. Changing it breaks
/// id-identical replay.</para>
/// </summary>
public static class GameBuilder
{
    public static Game Build(GameSetup setup) => Build(setup, host: null);

    /// <summary><paramref name="host"/> wires up whoever runs the game (agents,
    /// event subscriptions) before any observer and before any card exists.</summary>
    internal static Game Build(GameSetup setup, Action<Game>? host)
    {
        ArgumentNullException.ThrowIfNull(setup);

        var players = setup.Seats.Select(seat => new Player(seat.Name, seat.Life)).ToArray();
        var spectator = new Player("spectator", 0);

        var services = ComposeServices(() => players.ToArray(), () => players.ToArray(), setup.Cards);
        services.SeatPriority(new PriorityManager(players.ToList(), services.Stack, services.EventBus, services.Triggers));
        var game = new Game(players, services, setup.Options) { Spectator = spectator };

        // Whatever the host, the observers and the card builds register is this
        // game's.
        using var scope = game.EnterScope();
        host?.Invoke(game);
        foreach (var observer in setup.Options.Observers) observer.Attach(game);

        for (var i = 0; i < players.Length; i++) AddToLibrary(game, players[i], setup.Seats[i].Deck);
        for (var i = 0; i < players.Length; i++)
        {
            if (setup.Seats[i].Sideboard is { } sideboard) AddToSideboard(game, players[i], sideboard);
        }

        foreach (var observer in setup.Options.Observers) observer.Built(game);
        return game;
    }

    /// <summary>
    /// One set of services, wired to each other. Priority is not part of it
    /// (<see cref="GameServices.SeatPriority"/>).
    /// </summary>
    /// <param name="layerPlayers">CR 110.2 / 611.2c — the roster continuous
    /// effects enumerate, so a controller-scoped grant sees every battlefield.</param>
    /// <param name="players">The roster the card-build path reads.</param>
    internal static GameServices ComposeServices(
        Func<IReadOnlyList<Player>> layerPlayers,
        Func<IReadOnlyList<Player>> players,
        ICardRepository? cards)
    {
        var bus = new EventBus();
        var replacements = new ReplacementBus();
        // CR 613 — on the live bus: every event invalidates the CDA cache, and
        // effects added and removed are published.
        var effects = new ContinuousEffectsService(bus) { PlayersProvider = layerPlayers };
        var stack = new Majik.Core.Stack.Stack(bus);
        var triggers = new TriggerManager(stack, bus);
        var zones = new ZoneService(bus, replacements);
        stack.ZoneService = zones;
        var sba = new StateBasedActions(bus, zones, triggers, replacements);
        var resolver = new StackResolver(bus, zones, sba);
        // #3728 — one attack-restriction registry per game: the cards built for
        // it register their attack taxes on it, combat reads it, and the run
        // installs it as the ambient registry.
        var attackRestrictions = new AttackRestrictionRegistry();
        var combat = new CombatFlow(bus, sba, replacements, attackRestrictions: attackRestrictions, effects: effects);

        return new GameServices(effects, replacements, triggers, bus, zones, stack, players,
            attackRestrictions, sba, resolver, combat, new LandDropTracker(),
            new ControlPlayerRegistry(), new ExtraTurnQueue(), cards);
    }

    /// <summary>Build each shell for <paramref name="owner"/> into their library.</summary>
    private static void AddToLibrary(Game game, Player owner, IReadOnlyList<ICard> shells)
    {
        foreach (var shell in shells)
        {
            var card = DeckCardBuilder.BuildForGame(shell, owner, game);
            owner.Zones.GetZone(ZoneType.Library).AddCard(card);
        }
    }

    /// <summary>CR 100.4 / 408 — build each shell for <paramref name="owner"/>
    /// into their sideboard, by the same route as the main deck.</summary>
    internal static void AddToSideboard(Game game, Player owner, IReadOnlyList<ICard> shells)
    {
        foreach (var shell in shells)
        {
            var card = DeckCardBuilder.BuildForGame(shell, owner, game);
            card.SetZone(ZoneType.Sideboard);
            owner.Zones.Sideboard.AddCard(card);
        }
    }
}
