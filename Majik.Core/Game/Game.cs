using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>
/// One game: its players, its services and its options. Live games are built by
/// <see cref="GameBuilder"/>; the bot's <see cref="Simulation.SandboxGame"/>
/// still makes its copy by hand (#4508). Every seated player reaches it through
/// <see cref="Player.Game"/>.
/// </summary>
public sealed class Game
{
    /// <summary>Seats <paramref name="players"/> in the game.</summary>
    internal Game(IReadOnlyList<Player> players, GameServices services, GameOptions options)
    {
        Players = players;
        Services = services;
        Options = options;
        // #3887 — every player's life gain and counters consult the game's
        // replacement bus (CR 614.1); #4001 — and every effect resolving in
        // this game finds its services through its players (ResolvingGame).
        foreach (var player in players) player.AttachGame(this);
    }

    /// <summary>The seated players, in seat order (not turn order).</summary>
    public IReadOnlyList<Player> Players { get; }

    /// <summary>The game's services, composed once and never replaced.</summary>
    public GameServices Services { get; }

    /// <summary>What was chosen for this game when it was built.</summary>
    public GameOptions Options { get; }

    private ILogicalClock? _clock;
    private IDeterministicIdSource? _idSource;

    /// <summary>
    /// Make this game the current async flow's game until disposed: the static
    /// registries resolve this game's stores
    /// (<see cref="GameServices.Registries"/>), and once the game has been
    /// started its logical clock and id source are the ambient ones. Whatever
    /// builds, changes or runs the game does it inside this scope. Scopes nest:
    /// a simulated copy entered on a live game's flow restores the live game's
    /// on dispose.
    /// </summary>
    public IDisposable EnterScope() => new CompositeScope(
        Services.Registries.Install(),
        _clock is { } clock ? LogicalClockScope.Push(clock) : null,
        _idSource is { } ids ? DeterministicIdScope.Push(ids) : null);

    /// <summary>The clock and id source the game is started with. Before that
    /// (the deck build) the caller's ambient ones apply, which is what fixes a
    /// replay's ids.</summary>
    internal void StartWith(ILogicalClock clock, IDeterministicIdSource idSource)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(idSource);
        _clock = clock;
        _idSource = idSource;
    }

    /// <summary>A player of no seat: the viewer for the spectator view, who may
    /// look at no hidden card (CR 706, 708.2). Never in the game. Null in a
    /// game nobody is shown (a simulated copy).</summary>
    internal Player? Spectator { get; init; }
}
