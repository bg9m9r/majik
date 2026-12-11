using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Rules;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport.Blocking;

namespace Majik.TestSupport;

/// <summary>One seat of a <see cref="TestGame"/>.</summary>
/// <param name="Life">The starting life total; null is the format's (20, or 40 in Commander).</param>
/// <param name="Deck">Card names, built into the library in this order (first = top).</param>
/// <param name="Sideboard">Card names, built into the sideboard.</param>
/// <param name="Commanders">Card names, in addition to <paramref name="Deck"/>:
/// the seat's commanders (CR 903.3), which start in the command zone. A
/// Commander game needs one or two per seat.</param>
public sealed record TestSeat(
    int? Life = null, string[]? Deck = null, string[]? Sideboard = null, string[]? Commanders = null);

/// <summary>
/// A real game for a test: built by <see cref="GameBuilder"/> with the embedded
/// card data and driven by its own <see cref="GameDriver"/>. This class
/// constructs no player and no service. It starts on Alice's turn 1, precombat
/// main, with empty zones (except for a given deck), nothing shuffled and no
/// opening hand. See the project's README for how to rewrite an arrange step.
///
/// <para>Create it in a synchronous method (a field initializer, the test class
/// constructor or the test itself): the game's scope is put on that async flow,
/// and an <c>async</c> helper would not hand it back to its caller. One game per
/// test.</para>
/// </summary>
public sealed class TestGame : IDisposable
{
    private readonly Dictionary<Player, IPlayerAgent> _agents = new();
    private readonly Dictionary<Player, ScriptedAgent> _scripts = new();
    private readonly Dictionary<Player, IReadOnlyList<Card>> _commanders = new();
    private readonly GameDriver _driver;
    private readonly IDisposable _scope;

    /// <param name="alice">The first seat; null is 20 life and no deck.</param>
    /// <param name="bob">The second seat.</param>
    /// <param name="carol">A third seat, only when given.</param>
    /// <param name="seed">Seeds the game's random source.</param>
    /// <param name="format">The format the game is played in.</param>
    /// <param name="dave">A fourth seat, only after a third.</param>
    /// <param name="erin">A fifth seat, only after a fourth.</param>
    /// <param name="seatingSeed">Seats the players at random for this seed
    /// (CR 806.3); null seats them in the order above.</param>
    /// <param name="playersGame">True for a game as a player gets it: a card
    /// that is not proved in a real game is refused (#4884). False, the
    /// harness's own: such a card is cast, so that it can be developed and proved.</param>
    public TestGame(TestSeat? alice = null, TestSeat? bob = null, TestSeat? carol = null, int seed = 1,
        GameFormat format = GameFormat.Modern, TestSeat? dave = null, TestSeat? erin = null, int? seatingSeed = null,
        bool playersGame = false)
    {
        if ((dave is not null && carol is null) || (erin is not null && dave is null))
            throw new ArgumentException("Seats are filled in order: carol, then dave, then erin.");
        var seats = new List<SeatSetup> { Seat("Alice", alice), Seat("Bob", bob) };
        if (carol is not null) seats.Add(Seat("Carol", carol));
        if (dave is not null) seats.Add(Seat("Dave", dave));
        if (erin is not null) seats.Add(Seat("Erin", erin));
        Game = GameBuilder.Build(new GameSetup(seats, EmbeddedCardRepository.Shared, new GameOptions
        {
            Format = format,
            // #4884 — the harness is where cards are developed and proved:
            // a card may be cast before its record is complete.
            UnprovedCardsArePlayable = !playersGame,
        })
        {
            SeatingSeed = seatingSeed,
        });
        ModalProofReplay.Observe(Game);
        ReturnsBeforeActions.Observe(Game, finding => throw new InvalidOperationException(finding));
        foreach (var player in Game.Players)
        {
            _agents[player] = _scripts[player] = new ScriptedAgent { PlainAnswers = true };
            // CR 903.6 — a seat's commanders are what starts in its command zone.
            _commanders[player] = player.Zones.Command.GetCards().Cast<Card>().ToList();
        }

        _driver = Game.Drive(_agents, new GameRandom(seed));
        _scope = _driver.Open();
    }

    private static SeatSetup Seat(string name, TestSeat? seat)
    {
        // CR 903.5a — the commanders are cards of the deck: built first, then the rest.
        var commanders = Shells(seat?.Commanders);
        return new(name, [.. commanders, .. Shells(seat?.Deck)], seat?.Sideboard is { } side ? Shells(side) : null, seat?.Life)
        {
            Commanders = commanders,
        };
    }

    /// <summary>CR 903.3 — <paramref name="player"/>'s commanders, in the
    /// order the seat named them, wherever they are now.</summary>
    public IReadOnlyList<Card> CommandersOf(Player player) => _commanders[player];

    private static ICard[] Shells(string[]? names) => (names ?? []).Select(name => DeckCardShellBuilder.Build(
        EmbeddedCardRepository.Shared.GetByName(name)
            ?? throw new ArgumentException($"unknown card: {name}", nameof(names)))).ToArray();

    // ── The game ────────────────────────────────────────────────────────

    public Game Game { get; }

    /// <summary>The game's services, for a test whose subject is a service.</summary>
    public GameServices Services => Game.Services;

    /// <summary>The players in seat order, which turn order follows.</summary>
    public IReadOnlyList<Player> Players => Game.Players;
    public Player Alice => Game.PlayersAsSetUp[0];
    public Player Bob => Game.PlayersAsSetUp[1];
    public Player Carol => Game.Players.Count > 2
        ? Game.PlayersAsSetUp[2]
        : throw new InvalidOperationException("Carol has no seat: new TestGame(carol: new()).");
    // A fourth and fifth seat are Players[3] and Players[4] (Game.PlayersAsSetUp
    // when the seating is drawn at random).

    // ── Arrange ─────────────────────────────────────────────────────────

    /// <summary>
    /// A test's own card, adopted into the game: <paramref name="player"/> owns
    /// it unless it has an owner, and it is placed as a starting position
    /// (<see cref="Game.Place"/>: no move event, replacement or entry trigger).
    /// </summary>
    public T Place<T>(Player player, T card, ZoneType zone = ZoneType.Battlefield)
        where T : ICard
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card is Card { Owner: null } unowned) unowned.ChangeOwner(player);
        Game.Place(player, card, zone);
        return card;
    }

    /// <summary>A real card by name, built by the route a deck card takes, then
    /// placed like <see cref="Place{T}"/>. A card that "enters with" counters
    /// (Star Pupil, Servant of the Scale: printed 0/0) is placed without them, so
    /// the next state-based check puts it in the graveyard (CR 704.5f) and its
    /// dies trigger takes the targets queued for the next cast; use
    /// <see cref="Enter(Player, string)"/> for such a card (CR 614.1d). #5255.</summary>
    public Card Place(Player player, string name, ZoneType zone = ZoneType.Battlefield) =>
        (Card)Game.Place(player, Game.CreateCard(player, name), zone);

    /// <summary>
    /// <paramref name="card"/> enters the battlefield now, under
    /// <paramref name="player"/>'s control: a real move from their hand, with
    /// replacements, the move event, entry triggers (they wait for
    /// <see cref="ResolveAsync"/>) and summoning sickness. <see cref="Place{T}"/>
    /// is for a card that was already there.
    /// </summary>
    public T Enter<T>(Player player, T card)
        where T : ICard
    {
        Place(player, card, ZoneType.Hand);
        using var scope = Game.EnterScope();
        Services.Zones.MoveCard(card, ZoneType.Hand, ZoneType.Battlefield, player);
        return card;
    }

    /// <summary><paramref name="permanent"/> leaves the battlefield now, by the awaited move: the
    /// cards it held "until it leaves" are back when this returns (CR 610.3).</summary>
    public void Leave(ICard permanent, ZoneType to)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        using var scope = Game.EnterScope();
        Services.Zones.MoveCardAsync(permanent, ZoneType.Battlefield, to,
            Majik.Core.Abilities.ResolutionContext.For(permanent.Controller ?? permanent.Owner ?? Alice, null, null, chosenTargets: null)).Sync();
    }

    /// <summary><see cref="Enter{T}"/> for a real card by name.</summary>
    public Card Enter(Player player, string name) => Enter(player, (Card)Game.CreateCard(player, name));

    /// <summary>
    /// <see cref="Enter{T}"/> on the awaited move an effect makes
    /// (<see cref="Majik.Core.Services.ZoneService.MoveCardAsync"/>): a
    /// replacement that asks a player (CR 614.12: "as this enters, choose a card
    /// name", "you may pay 2 life or it enters tapped") asks
    /// <paramref name="player"/> through their agent. <see cref="Enter{T}"/>
    /// cannot ask, so such a choice is skipped there (#4142, #4710).
    /// </summary>
    public async Task<T> EnterAsync<T>(Player player, T card)
        where T : ICard
    {
        Place(player, card, ZoneType.Hand);
        using var scope = Game.EnterScope();
        var ctx = new ResolutionContext(player, null, _driver.ContextFor(player), Array.Empty<IReadOnlyList<object>>());
        await Services.Zones.MoveCardAsync(card, ZoneType.Hand, ZoneType.Battlefield, ctx, player);
        return card;
    }

    /// <summary><see cref="EnterAsync{T}"/> for a real card by name.</summary>
    public async Task<Card> EnterAsync(Player player, string name) =>
        await EnterAsync(player, (Card)Game.CreateCard(player, name));

    /// <summary>A spell already on the stack: <paramref name="card"/> in
    /// <paramref name="controller"/>'s stack zone and a spell for it with
    /// <paramref name="effects"/>. Nothing was cast.</summary>
    public Majik.Core.Spells.Spell PushSpell(Player controller, ICard card, params IEffect[] effects)
    {
        Place(controller, card, ZoneType.Stack);
        if (card is Card concrete) concrete.ChangeController(controller);
        var spell = new Majik.Core.Spells.Spell(card, controller, effects: effects);
        using var scope = Game.EnterScope();
        Services.Stack.Push(spell);
        return spell;
    }

    /// <summary>Mana in <paramref name="player"/>'s pool, written as a mana cost ("RR", "2G").</summary>
    public void AddMana(Player player, string mana) => StartingMana.AddManaToPool(player, ManaCost.Parse(mana));

    /// <summary>It is <paramref name="activePlayer"/>'s turn
    /// <paramref name="turn"/>, in <paramref name="step"/>. Announces nothing.</summary>
    public void SetTurn(Player activePlayer, StepStateType step = StepStateType.PreCombatMain, int turn = 1)
    {
        using var scope = Game.EnterScope();
        _driver.SetPosition(activePlayer, turn, step);
    }

    // ── Answers ─────────────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="player"/>'s script: queue targets, X, modes and yes/no
    /// before the act that asks. Priority passes, attacks and blocks are none
    /// and mana is paid automatically unless queued.
    /// </summary>
    public ScriptedAgent Script(Player player) => _scripts[player];

    /// <summary>Answer for <paramref name="player"/> with another agent (a bot,
    /// a recording agent) instead of the script.</summary>
    public void SetAgent(Player player, IPlayerAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        _agents[player] = agent;
        using var scope = Game.EnterScope();
        AgentRegistry.Set(player, agent);
    }

    // ── Act ─────────────────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="player"/> casts <paramref name="card"/>: timing, costs,
    /// targets and prompts are the game's. The spell is left on the stack.
    /// Each of <paramref name="targets"/> is queued as the answer to one target
    /// slot. False when the engine refused the cast.
    /// </summary>
    public Task<bool> CastAsync(Player player, ICard card, params object[] targets)
    {
        QueueTargets(player, targets);
        return ActAsync(player, new PriorityAction.CastSpell(card, []));
    }

    /// <summary><see cref="CastAsync"/> for an activated ability.</summary>
    public Task<bool> ActivateAsync(Player player, IActivatedAbility ability, params object[] targets)
    {
        QueueTargets(player, targets);
        return ActAsync(player, new PriorityAction.ActivateAbility(ability, []));
    }

    /// <summary>Any other action with priority (a land play, a mana or loyalty
    /// ability, a cast with an alternative cost). False when the engine refused
    /// it.</summary>
    public async Task<bool> ActAsync(Player player, PriorityAction action)
    {
        using var scope = Game.EnterScope();
        return await _driver.ActAsync(player, action);
    }

    private void QueueTargets(Player player, object[] targets)
    {
        foreach (var target in targets) Script(player).QueueTargets([target]);
    }

    /// <summary>Everyone passes until the stack is empty: state-based actions,
    /// waiting triggers and resolutions as the game does them.</summary>
    public async Task ResolveAsync()
    {
        using var scope = Game.EnterScope();
        await _driver.PriorityRoundAsync();
    }

    /// <summary>The step in progress ends, <paramref name="step"/> begins and is
    /// played out (<see cref="ResolveAsync"/>). No turn-based action: use
    /// <see cref="RunTurnAsync"/> for those.</summary>
    public async Task BeginStepAsync(StepStateType step)
    {
        using var scope = Game.EnterScope();
        _driver.BeginStep(step);
        await _driver.PriorityRoundAsync();
    }

    /// <summary>One whole turn, untap to cleanup. A player who must draw from
    /// an empty library loses, so give a deck when the turn draws.</summary>
    public async Task RunTurnAsync(Player activePlayer, int turn = 2)
    {
        using var scope = Game.EnterScope();
        await _driver.RunTurnAsync(activePlayer, turn);
    }

    /// <summary>
    /// The game from its start (CR 103): libraries are shuffled, each player
    /// takes their opening hand and mulligans in turn order from
    /// <paramref name="startingPlayer"/> (Alice by default), opening-hand
    /// actions follow, then <paramref name="turns"/> turns are played. Give
    /// every seat a deck, and queue mulligan answers
    /// (<c>Script(p).QueueMulligan</c>) for a seat that should not keep.
    /// </summary>
    public async Task<GameDriver.GameResult> PlayFromStartAsync(Player? startingPlayer = null, int turns = 1)
    {
        var first = startingPlayer ?? Alice;
        var index = Players.ToList().FindIndex(p => ReferenceEquals(p, first));
        if (index < 0) throw new ArgumentException($"{first.Name} is not seated in this game.", nameof(startingPlayer));
        using var scope = Game.EnterScope();
        return await _driver.RunGameAsync(maxTurns: turns, startingPlayerIndex: index);
    }

    /// <summary>
    /// The game goes on in turn order from where it stands: the rest of
    /// <paramref name="activePlayer"/>'s turn <paramref name="turn"/> from its
    /// precombat main phase, then whole turns, until one player is left or turn
    /// <paramref name="lastTurn"/> has been played. Give a deck to every seat
    /// that will draw.
    /// </summary>
    public async Task<GameDriver.GameResult> PlayOnAsync(Player activePlayer, int turn, int lastTurn)
    {
        using var scope = Game.EnterScope();
        return await _driver.ResumeGameAsync(PhaseStateType.PreCombatMain, activePlayer, turn, lastTurn);
    }

    /// <summary>Check state-based actions (CR 704) until none applies. True when any did.</summary>
    public bool CheckStateBasedActions()
    {
        using var scope = Game.EnterScope();
        return Services.StateBasedActions.CheckStateBasedActions(
            Players, Players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList());
    }

    // ── Read ────────────────────────────────────────────────────────────

    /// <summary>The context the game gives <paramref name="self"/> (Alice by
    /// default) at the current turn and step, for a test that calls an engine
    /// API itself.</summary>
    public GameContext Context(Player? self = null)
    {
        using var scope = Game.EnterScope();
        return _driver.ContextFor(self ?? Alice);
    }

    /// <summary>The events of type <typeparamref name="T"/> published from now on.</summary>
    public List<T> Record<T>()
        where T : GameEvent
    {
        var seen = new List<T>();
        Services.EventBus.Subscribe<T>(seen.Add);
        return seen;
    }

    public void Dispose() => _scope.Dispose();
}
