using Majik.Core.Game;

namespace Majik.Core.Players.Agents;

/// <summary>
/// Thread-safe map from <see cref="Player"/> to <see cref="IPlayerAgent"/>.
/// Effect closures that can't receive an agent as a parameter (the v1 sync
/// effect model has no async/agent parameter) look up the owning agent here.
///
/// Populated at game-start by whatever orchestrates the match (MatchService,
/// integration tests, etc.). Cleared when the game tears down.
///
/// <para>
/// The backing map is <b>not</b> a single process-global static. It lives in
/// an <see cref="AmbientRegistryStore{TStore}"/> scoped per-game via
/// <see cref="Majik.Core.Game.Game.EnterScope"/> (installed at game start in
/// <c>GameDriver.RunGameAsync</c> / <c>GameFacade</c>, mirroring
/// <see cref="LogicalClockScope"/>). Concurrent matches in one process see
/// independent maps, and a finished match's entries are reclaimed with its
/// game. Outside any game scope (direct-construction unit tests) the
/// static API resolves a process-wide fallback store, so the existing
/// <c>Set</c>/<c>Get</c> call sites keep working unchanged.
/// </para>
/// </summary>
public static class AgentRegistry
{
    /// <summary>Per-game store: the player→agent map guarded by its own lock.</summary>
    public sealed class Store
    {
        internal readonly Dictionary<Guid, IPlayerAgent> Agents = new();
        internal readonly object Lock = new();

        /// <summary>The decisions channel of the game that owns the store;
        /// null for a store with no game (code run by hand).</summary>
        internal Majik.Core.Decisions.DecisionChannel? Channel;
    }

    private static readonly AmbientRegistryStore<Store> _ambient = new();

    private static Store Current => _ambient.Current;

    /// <summary>
    /// Install a fresh per-game store as the ambient store for the current
    /// async flow until the returned scope is disposed. Used at game start so
    /// concurrent matches are isolated. See <see cref="Majik.Core.Game.GameRegistries"/>.
    /// </summary>
    public static IDisposable PushScope() => _ambient.Push(new Store());

    /// <summary>Install a game's own store (<see cref="Majik.Core.Game.GameRegistries"/>).</summary>
    internal static IDisposable PushScope(Store store) => _ambient.Push(store);

    /// <summary>Associate <paramref name="agent"/> with <paramref name="player"/>.</summary>
    public static void Set(Player player, IPlayerAgent agent)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(agent);
        var store = Current;
        // The store holds the seat's own agent: it is where the channel finds
        // who answers.
        if (agent is Majik.Core.Decisions.ChannelAgent through && ReferenceEquals(through.Channel, store.Channel))
            agent = through.Agent;
        lock (store.Lock) { store.Agents[player.Id] = agent; }
    }

    /// <summary>
    /// The agent that asks <paramref name="player"/>'s questions, or
    /// <see langword="null"/> if none has been registered. In a game it is the
    /// registered agent seen through the game's decisions channel
    /// (<see cref="Majik.Core.Decisions.DecisionChannel.Through(Player, IPlayerAgent)"/>),
    /// so no answer reaches the code that asked without being judged (#4610).
    /// </summary>
    public static IPlayerAgent? Get(Player player)
    {
        if (player is null) return null;
        var store = Current;
        if (Find(store, player) is not { } agent) return null;
        return store.Channel is { } channel ? channel.Through(player, agent) : agent;
    }

    /// <summary>The agent registered for <paramref name="player"/> as it was
    /// registered, to read which agent a seat has. Never to ask it anything:
    /// <see cref="Get"/> is for that.</summary>
    internal static IPlayerAgent? Registered(Player player) =>
        player is null ? null : Find(Current, player);

    private static IPlayerAgent? Find(Store store, Player player)
    {
        lock (store.Lock) { return store.Agents.TryGetValue(player.Id, out var a) ? a : null; }
    }

    /// <summary>Remove the registration for <paramref name="player"/>. No-op
    /// when nothing was registered. Per-player removal is safer than
    /// <see cref="Clear"/> when multiple games share the same fallback store
    /// (each <see cref="Player"/> has a unique Guid Id, so the store can hold
    /// entries for several matches at once — clearing would rip out everyone
    /// else's seats).</summary>
    public static void Remove(Player player)
    {
        if (player is null) return;
        var store = Current;
        lock (store.Lock) { store.Agents.Remove(player.Id); }
    }

    /// <summary>Remove all registrations from the active store (call at game
    /// teardown / test cleanup).</summary>
    public static void Clear()
    {
        var store = Current;
        lock (store.Lock) { store.Agents.Clear(); }
    }
}
