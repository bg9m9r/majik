using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.StateMachine;

namespace Majik.Core.Simulation;

/// <summary>
/// A detached, runnable copy of a game for bot search: the game
/// <see cref="GameBuilder.BuildCopy"/> makes (players and cards copied by
/// <see cref="GameStateCloner"/>, services wired as a live game's are) and a
/// driver over it. Nothing a client is wired to exists in it (BridgeEvent /
/// RemoteAgent): mutations inside the sandbox fire triggers and SBAs (game
/// logic) but never reach any client, and NEVER touch the original live objects.
/// </summary>
/// <remarks>
/// <para><b>Phase-0 fidelity limitations — things the sandbox does NOT mirror perfectly:</b></para>
/// <list type="bullet">
///   <item>
///     <description>
///       <b>Continuous effects do NOT apply.</b> Cloned permanents have
///       <c>ActiveEffects == null</c>, so layer/anthem/lord/CDA effects are
///       invisible — a 2/2 under a +1/+1 anthem evaluates as 2/2 in-sim.
///       Base characteristics only; no computed P/T or granted abilities.
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Library order is re-shuffled on run.</b>
///       <see cref="GameDriver.RunGameAsync"/> shuffles libraries at start,
///       so a sandbox run does NOT preserve known top-of-library order from
///       the cloned position; bots must not rely on known draws across the
///       clone boundary.
///     </description>
///   </item>
///   <item>
///     <description>
///       Siege defeat and speed triggers keep their pending or stacked firing in the copy.
///       Firings from conditional self-grants also carry over while waiting for the stack.
///       The fork omits other pending card triggers. An explicit copy with a spell
///       shell or an omitted stack entry is available for inspection only (#5533).
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Several state groups are not cloned</b> (see
///       <c>MutableFieldTripwireTests</c> SKIPPED-DEFER allow-list):
///       MDFC back-face state, face-down intrinsic abilities, battle/saga/class
///       state, player Ring state, and player Replacements.
///     </description>
///   </item>
/// </list>
/// </remarks>
public sealed class SandboxGame
{
    /// <summary>The sandbox-local event bus. No BridgeEvent / IO subscribers.</summary>
    public EventBus Bus { get; }

    private readonly GameDriver _driver;

    /// <summary>The game driver, available when all explicitly supplied stack entries can run.</summary>
    public GameDriver Driver => State.StackCopyIssues.IsEmpty
        ? _driver
        : throw new IncompleteStackCopyException(State.StackCopyIssues);

    /// <summary>The cloned game state produced by <see cref="GameStateCloner.Clone"/>.</summary>
    public ClonedGame State { get; }

    /// <summary>
    /// The sandbox's <see cref="LandDropTracker"/> (CR 305.2). Exposed so the
    /// bot search can read per-seat drops-used at a snapshot point (tree-state
    /// reuse) — the tally lives on the driver, not on the players, so a
    /// players-only snapshot cannot carry it otherwise.
    /// </summary>
    public LandDropTracker LandDrops { get; }

    /// <summary>Always false — by construction this sandbox has no IO bridge.</summary>
    public bool HasIoBridge => false;

    /// <summary>The copy: a game of its own.</summary>
    internal Majik.Core.Game.Game Game { get; }

    private SandboxGame(Majik.Core.Game.Game game, GameDriver driver, ClonedGame state)
    {
        Game = game;
        Bus = (EventBus)game.Services.EventBus;
        _driver = driver;
        State = state;
        LandDrops = game.Services.LandDrops;
    }

    /// <summary>
    /// Build a <see cref="SandboxGame"/> from live player state: a copy of
    /// their game (<see cref="GameBuilder.BuildCopy"/>), seated agents and a
    /// driver, ready to run.
    ///
    /// <para>
    /// <paramref name="agentFactory"/> is called once per cloned player to supply
    /// the agent that will drive that seat. The factory receives the CLONED player
    /// so agents that need to inspect hand / library work against the sandbox copy.
    /// </para>
    ///
    /// <para>
    /// <paramref name="liveStack"/> and <paramref name="liveTurnState"/> are
    /// optional: pass them to snapshot a mid-game position. For a fresh-start
    /// simulation (the typical bot-search case) leave both null.
    /// </para>
    ///
    /// <para>
    /// <paramref name="landDropsUsed"/> is optional (tree-state-reuse seam,
    /// CR 305.2): per-seat (by <see cref="Player.Id"/>) land drops already used
    /// in the resumed turn. When supplied, the sandbox's fresh
    /// <see cref="LandDropTracker"/> is seeded for the matching CLONED players
    /// so a restored mid-turn position does not re-offer a land drop the
    /// snapshot's turn already consumed. Null/empty (default) = today's
    /// behaviour: a fresh tally.
    /// </para>
    ///
    /// <para>
    /// <paramref name="cardRepo"/> is optional: when non-null the sandbox's
    /// <see cref="GameDriver"/>/<c>TurnDriver</c> receives the same cast-time
    /// spell-definition resolver shape <c>GameFacade</c> wires (via the shared
    /// <see cref="Majik.Core.CardData.SpellDefinitionResolverFactory"/>), so
    /// in-sim instants/sorceries actually CAST and RESOLVE. When null
    /// (default), the historical behaviour is preserved: TurnDriver's
    /// "no SpellDef for instant/sorcery" branch rotates every non-permanent
    /// spell back into hand.
    /// </para>
    /// </summary>
    public static SandboxGame From(
        IReadOnlyList<Player> livePlayers,
        GameRandom rng,
        Func<Player, IPlayerAgent> agentFactory,
        Majik.Core.Stack.Stack? liveStack = null,
        TurnState? liveTurnState = null,
        Majik.Core.CardData.ICardRepository? cardRepo = null,
        IReadOnlyDictionary<Guid, int>? landDropsUsed = null)
    {
        var (game, cloned) = GameBuilder.BuildCopy(livePlayers, liveStack, liveTurnState, cardRepo);

        // Build agent map keyed on the CLONED players.
        var agents = new Dictionary<Player, IPlayerAgent>(cloned.Players.Count);
        foreach (var clonePlayer in cloned.Players)
        {
            agents[clonePlayer] = agentFactory(clonePlayer);
        }

        // CR 305.2 — tree-state-reuse seam: seed the fresh tracker with the
        // per-seat drops already used in the resumed (snapshot) turn, keyed by
        // stable Player.Id onto the CLONED players. Default (null) = fresh
        // tally, byte-identical to before.
        if (landDropsUsed != null)
        {
            foreach (var clonePlayer in cloned.Players)
            {
                if (landDropsUsed.TryGetValue(clonePlayer.Id, out var used) && used > 0)
                {
                    game.Services.LandDrops.SeedDropsUsed(clonePlayer, used);
                }
            }
        }

        // --- GameDriver, on the copy's own services --------------------------
        var driver = new GameDriver(game, turnOrder: cloned.Players, agents: agents, rng: rng);

        return new SandboxGame(game, driver, cloned);
    }

    /// <summary>The copy's own services (#4148): every service its cards' behaviour reaches is one of these.</summary>
    internal SimServices Services => new(Game.Services);

    /// <summary>
    /// Resume this sandbox from a cloned mid-game position at
    /// <paramref name="resumePhase"/> without reshuffling libraries or running
    /// mulligans. Delegates to
    /// <see cref="GameDriver.ResumeGameAsync"/>.
    ///
    /// <para><paramref name="activePlayer"/> must be one of the CLONED players
    /// (e.g. obtained via <c>State.PlayerFor(original)</c>).</para>
    ///
    /// <para><paramref name="attackersDeclared"/> (root block search): the
    /// copy was made in the declare blockers step and has the source game's
    /// combat, so the resumed turn enters combat PAST the declaration (CR 509,
    /// the blocker ask). False runs the combat phase from its beginning.</para>
    /// </summary>
    public Task<GameDriver.GameResult> ResumeAsync(
        PhaseStateType resumePhase,
        Player activePlayer,
        int turnNumber,
        int maxTurns,
        CancellationToken ct = default,
        bool attackersDeclared = false)
        => Driver.ResumeGameAsync(resumePhase, activePlayer, turnNumber, maxTurns, ct, attackersDeclared);
}
