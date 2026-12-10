using System.Reflection;
using System.Runtime.ExceptionServices;
using Majik.Core.Abilities;
using Majik.Core.Api;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// Runs the invariants over one game, from outside the engine: it listens to the
/// game's events and wraps each seat's agent (<see cref="Watch"/>), so nothing
/// of it exists in the engine or the shipped bot and a release build pays
/// nothing for it. Check points: every priority window (so after every action,
/// resolution and the state-based action pass that follows), every step end and
/// the end of the game. Read-only: an invariant that throws becomes a
/// <c>checker</c> violation and never reaches the game.
/// </summary>
public sealed class InvariantMonitor : IGameObserver
{
    /// <summary>One game keeps at most this many instances of one key.</summary>
    private const int PerKeyLimit = 25;

    private readonly IReadOnlyList<IInvariant> _invariants;
    private readonly Dictionary<Guid, (string, Player)> _startingCards = new();
    private InvariantContext _game = null!;
    private bool _sideboardsNoted;
    private readonly Dictionary<(string Key, string Subject), InvariantViolation> _violations = new();
    private readonly Dictionary<string, int> _perKey = new(StringComparer.Ordinal);
    private TakenAction? _pending;
    private int _turn;

    /// <summary>Give it to the game in <see cref="GameOptions.Observers"/>;
    /// one monitor watches one game.</summary>
    public InvariantMonitor(IReadOnlyList<IInvariant>? invariants = null) =>
        _invariants = invariants ?? InvariantCatalog.ForOneGame();

    /// <summary>The decks are in the game, which has not started.</summary>
    public void Built(Majik.Core.Game.Game game)
    {
        foreach (var p in game.Players)
            foreach (var zone in InvariantContext.Zones)
                Note(p, zone);
        _game = new InvariantContext
        {
            Services = game.Services, Players = game.Players, StartingCards = _startingCards,
            Commanders = game.Commanders,
        };
        game.Services.EventBus.SubscribeAll(OnEvent);
        // #4610 — the decisions the game's channel could not take an answer for.
        game.Services.Decisions.Refused += refused =>
        {
            Interlocked.Increment(ref _refused);
            _unansweredOrRefused.TryAdd(
                $"IllegalAnswer|{refused.Seat}|{refused.Decision.GetType().Name}|{refused.Decision.Context.Reason}",
                refused.Describe());
        };
        game.Services.Decisions.Decided += entry =>
        {
            if (entry.Origin == Majik.Core.Decisions.AnswerOrigin.Decider) return;
            _unansweredOrRefused.TryAdd(
                $"Fallback|{entry.Origin}|{entry.Decision.GetType().Name}|{entry.Decision.Context.Reason}",
                entry.Decision.ToString());
        };
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _unansweredOrRefused = new();
    private int _refused;

    /// <summary>#4610 — how many answers the game's channel refused.</summary>
    public int AnswersRefused => Volatile.Read(ref _refused);

    /// <summary>#4610 — each kind of decision that was refused an answer or
    /// took its fallback, once, with the first instance. A game of bots has
    /// none.</summary>
    public IReadOnlyDictionary<string, string> UnansweredOrRefused => _unansweredOrRefused;

    private void Note(Player player, Majik.Core.Zones.ZoneType zone)
    {
        foreach (var card in player.Zones.GetZone(zone).GetCards())
            _startingCards[card.InstanceId] = (card.Name, player);
    }

    /// <summary>Check points run, for tests that must know the checker ran.</summary>
    public int ChecksRun { get; private set; }

    /// <summary>Each distinct (key, subject) once, in the order first seen.</summary>
    public IReadOnlyList<InvariantViolation> Violations => _violations.Values.ToList();

    /// <summary><paramref name="agent"/> for <paramref name="seat"/>, answering
    /// exactly as before, with the monitor looking on.</summary>
    public IPlayerAgent Watch(IPlayerAgent agent, Player seat)
    {
        var proxy = DispatchProxy.Create<IPlayerAgent, SeatProxy>();
        var seatProxy = (SeatProxy)(object)proxy;
        seatProxy.Monitor = this;
        seatProxy.Inner = agent;
        seatProxy.Seat = seat;
        return proxy;
    }

    /// <summary>The game task is over (won, drawn, faulted or timed out).</summary>
    public void GameEnded() => Run(CheckPoint.GameEnd);

    private bool GameIsOver => _game.Players.Count(p => !p.HasLost) <= 1;

    private void OnEvent(GameEvent e)
    {
        switch (e)
        {
            case DeclarationReversedEvent reversed when _beforeDeclaration is { } before:
                _game.ReversedDeclarations.Add((reversed.By, before, Fingerprint()));
                break;
            case TurnStartedEvent turn:
                _turn = turn.TurnNumber;
                // CR 800.4k — no turn begins for a player who has left a game that goes on.
                if (turn.Player.HasLost && !GameIsOver)
                    _game.TurnsBegunForAPlayerWhoHadLeft.Add((turn.Player, turn.TurnNumber));
                break;
            case StepStartedEvent step:
                // CR 500.2 — the step before this one has ended.
                if (_game.Step is not null && !GameIsOver) Run(CheckPoint.StepEnd);
                _game.Step = step.StepType;
                _game.Turn = _turn;
                break;
            case SpellCastEvent cast when _pending is { Action: PriorityAction.CastSpell } p:
                if (Is(cast.Spell.Card, p.Card)) (p.Announced, p.SpellWasCast) = (true, true);
                break;
            case CastReversedEvent reversed when _pending is { Action: PriorityAction.CastSpell } p:
                p.Kept.AddRange(reversed.Kept);
                break;
            case ActivationReversedEvent reversed when _pending is
                { Action: PriorityAction.ActivateAbility or PriorityAction.ActivateLoyaltyAbility } p:
                p.Kept.AddRange(reversed.Kept);
                break;
            case AbilityActivatedEvent activated when _pending is
                { Action: PriorityAction.ActivateAbility or PriorityAction.ActivateLoyaltyAbility } p:
                if (ReferenceEquals(activated.Ability.Source, p.Card)) p.Announced = true;
                break;
            case ManaAbilityActivatedEvent mana when _pending is { Action: PriorityAction.ActivateManaAbility } p:
                if (ReferenceEquals(mana.Source, p.Card)) p.Announced = true;
                break;
            case CardMovedEvent { ToZone: Majik.Core.Zones.ZoneType.Battlefield } moved when _pending is { } p:
                if (Is(moved.Card, p.Card)) p.EnteredBattlefield = true;
                break;
        }
    }

    /// <summary>The same card, or a face standing for it (CR 712.8a).</summary>
    private static bool Is(ICard? moved, ICard? chosen) =>
        moved is not null && chosen is not null
        && (ReferenceEquals(moved, chosen) || (moved is Card face && ReferenceEquals(face.BackFaceOf, chosen)));

    private string? _beforeDeclaration;
    private Majik.Core.Stack.Stack? _declaringStack;

    private void Declaring(GameContext ctx)
    {
        _declaringStack = ctx.Stack;
        _beforeDeclaration = Fingerprint();
    }

    private string Fingerprint() =>
        Majik.TestSupport.StateFingerprint.Of(_game.Players, _declaringStack, 0);

    private void AtPriority(GameContext ctx)
    {
        _game.Stack = ctx.Stack;
        _game.Turn = ctx.TurnNumber;
        _game.Step = ctx.CurrentPhase;
        _game.AskedForPriority = ctx.Self;
        Run(CheckPoint.Priority);
        _game.AskedForPriority = null;
    }

    private void Chose(Player seat, GameContext ctx, PriorityAction action, bool byChaos)
    {
        var card = action switch
        {
            PriorityAction.PlayLand land => land.Land,
            PriorityAction.CastSpell cast => cast.Card,
            PriorityAction.ActivateAbility a => a.Ability.Source as ICard,
            PriorityAction.ActivateLoyaltyAbility l => l.Ability.Source,
            PriorityAction.ActivateManaAbility m => m.Source,
            _ => null,
        };
        if (action is PriorityAction.PassAction) return;
        var lands = _game.Services.LandDrops;
        _pending = new TakenAction
        {
            Actor = ctx.Self,
            Action = action,
            ByChaos = byChaos,
            Card = card,
            ZoneBefore = card?.Zone,
            StateBefore = action is PriorityAction.CastSpell or PriorityAction.ActivateAbility
                or PriorityAction.ActivateLoyaltyAbility ? _game.Fingerprint(ctx.Stack) : null,
            Turn = ctx.TurnNumber,
            Step = ctx.CurrentPhase,
            OwnTurn = ReferenceEquals(ctx.ActivePlayer, ctx.Self),
            StackWasEmpty = ctx.Stack.IsEmpty,
            LandPlaysAllowed = lands.EffectiveMaxLandDropsThisTurn(seat),
            LandPlaysCounted = lands.DropsUsedThisTurn(seat),
        };
    }

    private void Reversed(string reason) => _pending?.Reversals.Add(reason);

    private void Run(CheckPoint point)
    {
        ChecksRun++;
        // A sideboard filled after the build (GameFacade.PopulateSideboard):
        // no card can leave it before the first check point.
        if (!_sideboardsNoted)
        {
            _sideboardsNoted = true;
            foreach (var player in _game.Players) Note(player, Majik.Core.Zones.ZoneType.Sideboard);
        }
        _game.Point = point;
        // A game ended by the action itself has nothing left to judge it by.
        _game.CompletedAction = GameIsOver ? null : _pending;
        _pending = null;
        foreach (var invariant in _invariants)
        {
            if ((invariant.When & point) == 0) continue;
            try
            {
                foreach (var finding in invariant.Check(_game)) Record(invariant.Rule, finding);
            }
            catch (Exception ex)
            {
                Record("checker", new Finding($"{invariant.GetType().Name}|{ex.GetType().Name}", ex.GetType().Name, ex.Message));
            }
        }
        _game.CompletedAction = null;
    }

    private void Record(string rule, Finding finding)
    {
        var key = $"{rule}|{finding.Kind}";
        if (_violations.ContainsKey((key, finding.Subject))) return;
        var count = _perKey.GetValueOrDefault(key);
        if (count >= PerKeyLimit) return;
        _perKey[key] = count + 1;
        _violations[(key, finding.Subject)] = new InvariantViolation(
            rule, finding.Kind, _game.Turn, _game.Step?.ToString() ?? "pre-game", finding.Detail);
    }

    /// <summary>Forwards every <see cref="IPlayerAgent"/> member, default
    /// implementations included, to the seat's real agent.</summary>
    public class SeatProxy : DispatchProxy
    {
        internal InvariantMonitor Monitor = null!;
        internal IPlayerAgent Inner = null!;
        internal Player Seat = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IPlayerAgent.ChoosePriorityActionAsync))
                return PriorityAsync((GameContext)args![0]!, (CancellationToken)args[1]!);
            if (method.Name is nameof(IPlayerAgent.DeclareAttackersAsync) or nameof(IPlayerAgent.DeclareBlockersAsync))
                Monitor.Declaring((GameContext)args![0]!);
            if (method.Name == nameof(IPlayerAgent.NotifyActionReversed))
                Monitor.Reversed((string)args![0]!);
            try
            {
                return method.Invoke(Inner, args);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        private async Task<PriorityAction> PriorityAsync(GameContext ctx, CancellationToken ct)
        {
            Monitor.AtPriority(ctx);
            var action = await Inner.ChoosePriorityActionAsync(ctx, ct).ConfigureAwait(false);
            Monitor.Chose(Seat, ctx, action, Inner is ChaosAgent);
            return action;
        }
    }
}
