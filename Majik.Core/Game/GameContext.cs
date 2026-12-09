using Majik.Core.Players;
using Majik.Core.StateMachine;

namespace Majik.Core.Game;

/// <summary>
/// Read-only view passed to a player agent at every choice point.
/// Lets the agent inspect game state (who's active, what phase, life totals,
/// the stack) without holding a reference to mutable engine internals.
/// </summary>
public sealed class GameContext
{
    public Player Self { get; }
    public IReadOnlyList<Player> AllPlayers { get; }
    public Player ActivePlayer { get; }
    public int TurnNumber { get; }
    public StepStateType? CurrentPhase { get; }
    public Majik.Core.Stack.Stack Stack { get; }

    /// <summary>
    /// CR 305.2 — whether <see cref="Self"/> may play a land right now (own
    /// turn, a main phase, empty stack, and the per-turn land-drop cap not yet
    /// reached). The priority loop computes this from the live
    /// <c>LandDropTracker</c> so consumers (<c>PriorityKinds</c>, the auto-pass
    /// gate, bot agents) don't propose a land the engine will only reject —
    /// which previously flooded logs and spun the priority round. Defaults to
    /// <c>true</c> for contexts built outside the priority loop (which don't
    /// gate land plays on this field).
    /// </summary>
    public bool LandPlayAvailable { get; }

    /// <summary>
    /// The live per-turn event tally (<see cref="Game.TurnState"/>) — creatures
    /// died this turn, attackers declared this turn, lands entered, etc. Exposed
    /// so resolution-time effects can read dynamic counts off the context (CR
    /// 700.6 per-turn tallies) — e.g. dynamic-X connive (X = creatures died /
    /// attackers declared) — instead of capturing a <c>TurnState</c> by reference
    /// at factory-build time. Null on contexts built outside a live turn (some
    /// test harnesses, the mulligan / opening-hand windows); consumers must
    /// null-guard. The live <see cref="TurnDriver"/> threads its owned TurnState
    /// in via the priority loop so <c>rc.Game.TurnState</c> is non-null at
    /// resolution in real games.
    /// </summary>
    public TurnState? TurnState { get; }

    /// <summary>
    /// CR 601.2c — the cast-time spell-definition lookup the live engine uses
    /// (the same resolver <see cref="TurnDriver"/> dispatches casts with),
    /// memoized per card name and caster. Priority contexts carry it so a
    /// legal-action list can check that a spell's required targets exist
    /// (<see cref="Majik.Core.Targeting.TargetFeasibility"/>). Null outside the
    /// priority loop; consumers then skip the target check.
    /// </summary>
    public Func<Majik.Core.Cards.ICard, Player, SpellDefinition?>? SpellDefinitions { get; init; }

    /// <summary>
    /// The game's cast path for an effect that lets a player cast a card
    /// without paying its mana cost while it resolves (cascade, CR 702.85a).
    /// Casts the card through the same flow as a cast from priority (CR 601.2):
    /// the card is cast from exile, the player makes the spell's choices, no
    /// mana is paid for its mana cost, and any {X} is 0 (CR 107.3b). Returns
    /// true when the spell is put on the stack; false when it can't be cast
    /// or the player backs out, in which case the card stays in exile. Null
    /// outside the priority loop.
    /// </summary>
    public Func<Player, Majik.Core.Cards.ICard, CancellationToken, Task<bool>>? CastWithoutPayingManaCost { get; init; }

    /// <summary>
    /// Why <see cref="CastWithoutPayingManaCost"/> could not cast the card now,
    /// or null: the dry run of the stages that cast would run (CR 601.2). An
    /// effect asks it before offering the cast, so a player is never asked about
    /// a cast the game would reverse. Null outside the priority loop.
    /// </summary>
    public Func<Player, Majik.Core.Cards.ICard, string?>? WhyNotCastWithoutPayingManaCost { get; init; }

    /// <summary>
    /// #4156 — true in a real game (set by the priority loop): a card that
    /// <see cref="Majik.Core.CardData.CardImplementation.IsPlayable(Majik.Core.Cards.ICard, out string?)"/>
    /// refuses is not cast, by a player or by an effect. False in a bare
    /// context (unit tests that drive one subsystem).
    /// </summary>
    public bool RefusesUnimplementedCards { get; init; }

    /// <summary>
    /// CR 602.2b / 732.1 — the player announcing a (non-mana) activated or loyalty
    /// ability right now, from its targets through its X value, while nothing has
    /// been paid yet. A player's prompts in this window can be cancelled
    /// (<c>CancelCastCommand</c>): the activation is rewound and the same
    /// priority prompt returns. Null at every other time, so resolution-time
    /// and triggered-ability prompts never offer the cancel. Set by the
    /// dispatchers through <see cref="BeginActivation"/>.
    /// </summary>
    public Player? ActivatingPlayer { get; private set; }

    /// <summary>Marks <paramref name="activator"/> as announcing an activation
    /// until the returned scope is disposed (see <see cref="ActivatingPlayer"/>).</summary>
    /// <summary>CR 508.1 — the attack declaration <see cref="Self"/> is being
    /// asked for, when that is the question; null at every other time.</summary>
    public Majik.Core.Combat.AttackRequest? AttackDeclaration { get; private init; }

    /// <summary>CR 509.1 — the block declaration <see cref="Self"/> is being
    /// asked for, when that is the question; null at every other time.</summary>
    public Majik.Core.Combat.BlockRequest? BlockDeclaration { get; private init; }

    /// <summary>
    /// As <see cref="CastWithoutPayingManaCost"/>, for an effect that lets a
    /// player cast a card and pay for it ("you may cast the copy", CR 707.12):
    /// the player is asked how the total is paid, and may back out.
    /// </summary>
    public Func<Player, Majik.Core.Cards.ICard, CancellationToken, Task<bool>>? CastPayingItsCosts { get; init; }

    /// <summary>The dry run of <see cref="CastPayingItsCosts"/>, as
    /// <see cref="WhyNotCastWithoutPayingManaCost"/> is of its cast.</summary>
    public Func<Player, Majik.Core.Cards.ICard, string?>? WhyNotCastPayingItsCosts { get; init; }

    /// <summary>This view, asking for <paramref name="declaration"/>.</summary>
    public GameContext Declaring(Majik.Core.Combat.AttackRequest declaration) =>
        Copy(Self, CurrentPhase, declaration, null);

    /// <inheritdoc cref="Declaring(Majik.Core.Combat.AttackRequest)"/>
    public GameContext Declaring(Majik.Core.Combat.BlockRequest declaration) =>
        Copy(Self, CurrentPhase, null, declaration);

    private GameContext Copy(Player self, StepStateType? step,
        Majik.Core.Combat.AttackRequest? attack, Majik.Core.Combat.BlockRequest? block) =>
        new(self, AllPlayers, ActivePlayer, TurnNumber, step, Stack, LandPlayAvailable, TurnState)
        {
            SpellDefinitions = SpellDefinitions,
            CastWithoutPayingManaCost = CastWithoutPayingManaCost,
            CastPayingItsCosts = CastPayingItsCosts,
            WhyNotCastPayingItsCosts = WhyNotCastPayingItsCosts,
            RefusesUnimplementedCards = RefusesUnimplementedCards,
            AttackDeclaration = attack,
            BlockDeclaration = block,
        };

    /// <summary>CR 506 — the combat being fought in <see cref="Self"/>'s game
    /// (<see cref="Game.Combat"/>); null when no creature is attacking.</summary>
    public Majik.Core.Combat.CombatState? Combat => Self.Game?.Combat;

    public IDisposable BeginActivation(Player activator)
    {
        ActivatingPlayer = activator;
        return new ActivationScope(this);
    }

    private sealed class ActivationScope(GameContext owner) : IDisposable
    {
        public void Dispose() => owner.ActivatingPlayer = null;
    }

    /// <summary>
    /// CR 601.2 / 602.2b / 732.1 — <paramref name="player"/> is announcing a
    /// spell (it is on the stack as being cast) or an activated ability, so the
    /// proposal can still be reversed: its modes, targets and X come before any
    /// cost is paid, and backing out rewinds nothing. Resolution-time and
    /// triggered-ability choices are outside this window.
    /// </summary>
    internal bool IsAnnouncing(Player player) =>
        Stack.BeingCast.Any(c => ReferenceEquals(c.Caster, player))
        || ReferenceEquals(ActivatingPlayer, player);

    // Memoized opponent set. The accessor sits on the MCTS legality hot path
    // (LegalActionEnumerator enumerates it per candidate action), so the prior
    // .Where(...).ToList() allocated a fresh list on every call. AllPlayers is
    // fixed at construction (immutable IReadOnlyList field); the only mutation
    // that can change the result underneath a live context is a player leaving
    // the game (HasLost flipping true — monotonic, never un-set; see
    // Player.MarkLost / the SBA loss loop). We therefore memoize the filtered
    // list keyed on the count of lost players across AllPlayers: that count is
    // monotonic non-decreasing and changes exactly when the opponent set must be
    // recomputed (CR 102.4 / 800.4 — a player who leaves is no longer an
    // opponent). Cheap O(n) validity check, no per-call allocation on the steady
    // state. Single-threaded engine — a GameContext is read by one agent at a
    // time, so no locking is needed.
    private IReadOnlyList<Player>? _opponentsCache;
    private int _opponentsCacheLostCount = -1;

    /// <summary>
    /// CR 102.1 / 102.4 — every other player still in the game (not
    /// <see cref="Self"/> and not <see cref="Players.Player.HasLost"/>), in
    /// APNAP order (CR 101.4). A player
    /// is never their own opponent, and a player who has left the game is no
    /// longer an opponent. Used by context-aware activation predicates and
    /// effects that need the opponent set at the choice point without a captured
    /// resolver. Memoized (invalidated when a player leaves the game) because it
    /// is enumerated on the MCTS legality hot path.
    /// </summary>
    public IReadOnlyList<Player> Opponents
    {
        get
        {
            int lostCount = 0;
            for (int i = 0; i < AllPlayers.Count; i++)
            {
                if (AllPlayers[i].HasLost)
                {
                    lostCount++;
                }
            }

            if (_opponentsCache is not null && lostCount == _opponentsCacheLostCount)
            {
                return _opponentsCache;
            }

            // CR 101.4 — in APNAP order, the one order the engine puts
            // players in (ApnapOrdering): an "each opponent" read from here
            // asks and acts active player first, then in turn order.
            var opponents = Majik.Core.Services.ApnapOrdering.Opponents(this, Self);

            _opponentsCache = opponents;
            _opponentsCacheLostCount = lostCount;
            return opponents;
        }
    }

    /// <summary>
    /// The same moment of the game as seen by <paramref name="self"/>: used
    /// when a resolving effect asks a player other than its controller
    /// (Mana Leak asks its target's controller to pay, CR 118.3).
    /// </summary>
    public GameContext AsSeenBy(Player self)
    {
        ArgumentNullException.ThrowIfNull(self);
        if (ReferenceEquals(self, Self)) return this;
        return Copy(self, CurrentPhase, null, null);
    }

    /// <summary>The same view of the game once <paramref name="step"/> has begun.</summary>
    public GameContext AtStep(StepStateType step)
    {
        if (CurrentPhase == step) return this;
        return Copy(Self, step, AttackDeclaration, BlockDeclaration);
    }

    public GameContext(
        Player self,
        IReadOnlyList<Player> allPlayers,
        Player activePlayer,
        int turnNumber,
        StepStateType? currentPhase,
        Majik.Core.Stack.Stack stack,
        bool landPlayAvailable = true)
        : this(self, allPlayers, activePlayer, turnNumber, currentPhase, stack, landPlayAvailable, turnState: null)
    {
    }

    /// <summary>
    /// Overload that additionally threads the live <see cref="Game.TurnState"/>
    /// through (so resolution-time effects can read per-turn tallies). The
    /// existing 6/7-arg ctor (used widely) delegates here with a null TurnState
    /// to stay source-compatible — adding TurnState must NOT break any existing
    /// call site.
    /// </summary>
    public GameContext(
        Player self,
        IReadOnlyList<Player> allPlayers,
        Player activePlayer,
        int turnNumber,
        StepStateType? currentPhase,
        Majik.Core.Stack.Stack stack,
        bool landPlayAvailable,
        TurnState? turnState)
    {
        Self = self ?? throw new ArgumentNullException(nameof(self));
        AllPlayers = allPlayers ?? throw new ArgumentNullException(nameof(allPlayers));
        ActivePlayer = activePlayer ?? throw new ArgumentNullException(nameof(activePlayer));
        TurnNumber = turnNumber;
        CurrentPhase = currentPhase;
        Stack = stack ?? throw new ArgumentNullException(nameof(stack));
        LandPlayAvailable = landPlayAvailable;
        TurnState = turnState;
    }
}
