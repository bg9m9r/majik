using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Services;

/// <summary>One card of a simultaneous move (<see cref="ZoneService.MoveCardsTo"/>):
/// the card, where it goes, and for a move onto the battlefield who controls it
/// and whether it enters tapped (CR 110.5b).</summary>
public readonly record struct ZoneMove(ICard Card, ZoneType To, Player? Controller = null, bool EntersTapped = false)
{
    public (CounterType Type, int Amount)? EntersWith { get; init; }
    public AuraEntry? AuraEntry { get; init; }
    public bool EntersFlipped { get; init; }
}

/// <summary>
/// #5293 — cards that the rules move at the same time move as one event (CR
/// 704.3 state-based actions, "destroy all", "exile all", "each player
/// sacrifices", players leaving the game, CR 800.4a).
///
/// <para>The one mechanism, in this order:</para>
/// <list type="number">
/// <item>each card's move is offered to the replacement effects first (CR 614,
/// 616.1), as the caller asks for it, before anything has moved;</item>
/// <item>its last known information is read then (CR 603.10a: its controller,
/// types and subtypes, and its power, toughness and granted triggers as it
/// leaves), so no card's information depends on another card of the event
/// having moved already;</item>
/// <item>when the scope ends all the moves are made, the entries inside
/// <see cref="Majik.Core.Game.TimestampAuthority.Together"/> (CR 613.7m);</item>
/// <item>then each move is announced (<see cref="CardMovedEvent"/>, marked with
/// the one <see cref="SimultaneousMoves"/> they share) and after them
/// <see cref="CardsMovedTogetherEvent"/>: the trigger manager evaluates every
/// leaves-the-battlefield ability against the game as it was before the event
/// (CR 603.6, 603.10a) and the effects that end with one of them ("for as long
/// as", CR 611.2b) end only after that.</item>
/// </list>
/// A move made outside a scope is a batch of one: the same stages, announced at
/// once, with no batch marker.
/// </summary>
public partial class ZoneService
{
    private SimultaneousScope? _simultaneous;

    /// <summary>CR 603.10a — what the game knew of a moving object immediately
    /// before the move.</summary>
    private readonly record struct MoveLki(
        Player? Controller,
        List<CardType>? Types,
        List<CardSubtype>? Subtypes,
        bool LeftFaceDownExile,
        FaceDownDeparture? LeftFaceDown,
        bool WasToken, ICardObservation? Departure);

    /// <summary>A move made and not yet announced.</summary>
    private readonly record struct Announcement(
        CardMovedEvent Moved,
        IReadOnlyList<(CounterType Type, int Amount)> EntryCounters,
        PermanentSacrificedEvent? Sacrifice = null, int? UnlockedDoor = null);

    private readonly record struct PendingMove(
        ICard Card,
        ZoneType From,
        ZoneMoveIntent Intent,
        MoveLki Lki,
        IReadOnlyCollection<Player>? FaceDownLookers,
        (Zone Zone, int? Index)? Direct,
        Action<Permanent>? OnEntered,
        Decisions.IDecisions? Decisions,
        ObjectRef? Expected = null)
    {
        public bool IsCurrent => Card.Zone == From && Card is not Card { HasLeftTheGame: true }
            && (Expected == null || Card is Card card && card.Ref == Expected);
    }

    /// <summary>Whether a simultaneous move is open (its moves are waiting).</summary>
    internal bool IsMovingSimultaneously => _simultaneous is not null;

    /// <summary>
    /// CR 704.3, 603.10a — until the returned scope is disposed, every move made
    /// through this service (<see cref="MoveCard"/>, <see cref="MoveCardTo"/>,
    /// <see cref="MoveCardAsync"/>, <see cref="ExileFaceDown"/>) is part of one
    /// event: it is offered to the replacement effects and its last known
    /// information is read at once, and it is made and announced with the others
    /// when the scope ends. A card already moving in the scope is not moved again
    /// (the first move stands). A scope opened inside another joins it. Battlefield entries by direct
    /// add or token creation participate in the same event.
    /// </summary>
    public IDisposable Simultaneously()
    {
        if (_simultaneous is not null) return Joined.Instance;
        _simultaneous = new SimultaneousScope(this);
        return _simultaneous;
    }

    /// <summary><see cref="Simultaneously()"/> on the zone service of the game
    /// <paramref name="player"/> is seated in; nothing outside a game.</summary>
    public static IDisposable SimultaneouslyIn(Player? player) =>
        (player is null ? null : ZoneServiceRegistry.Get(player))?.Simultaneously() ?? Joined.Instance;

    /// <summary><see cref="Simultaneously()"/> on the zone service of the game
    /// <paramref name="players"/> are seated in; nothing outside a game.</summary>
    public static IDisposable SimultaneouslyIn(IEnumerable<Player> players)
    {
        ArgumentNullException.ThrowIfNull(players);
        foreach (var player in players)
            if (ZoneServiceRegistry.Get(player) is { } zones) return zones.Simultaneously();
        return Joined.Instance;
    }

    /// <summary>
    /// #5293 — move <paramref name="moves"/> at the same time (CR 704.3, 603.10a,
    /// 613.7m): the one way several cards move as one event. Each card is
    /// offered to the replacement effects in the order given (give them in APNAP
    /// order of the players affected, CR 616.1), then all move, then each move
    /// is announced with its last known information.
    /// </summary>
    public void MoveCardsTo(IReadOnlyList<ZoneMove> moves)
    {
        ArgumentNullException.ThrowIfNull(moves);
        using (Simultaneously())
        {
            for (var i = 0; i < moves.Count; i++)
            {
                var (card, to, controller, tapped) = moves[i];
                MoveCard(card, card.Zone, to, controller, tapped);
            }
        }
    }

    /// <summary>Awaited twin of <see cref="MoveCardsTo"/>: a replacement that
    /// asks a player (CR 614.12, 616.1) is asked through <paramref name="ctx"/>.</summary>
    public ValueTask MoveCardsToAsync(IReadOnlyList<ZoneMove> moves, ResolutionContext ctx) =>
        MoveCardsToAsync(moves, ctx, drain: true);

    internal ValueTask CommitReturnsAsync(IReadOnlyList<ZoneMove> moves, ResolutionContext ctx) =>
        MoveCardsToAsync(moves, ctx, drain: false);

    private async ValueTask MoveCardsToAsync(IReadOnlyList<ZoneMove> moves, ResolutionContext ctx, bool drain)
    {
        ArgumentNullException.ThrowIfNull(moves);
        ArgumentNullException.ThrowIfNull(ctx);
        if (moves.Count == 0) return;
        if (moves.Count == 1)
        {
            var move = moves[0] with { Card = Revealed(moves[0].Card) };
            if (IntentFor(move, move.Card.Zone) is { } intent)
                await ReplaceAndCommitAsync(intent, ctx, drain: drain).ConfigureAwait(false);
            return;
        }
        var pending = new (ZoneMove Move, ZoneType From, ObjectRef? Stamp, int Index)[moves.Count];
        for (var i = 0; i < pending.Length; i++)
        {
            var card = Revealed(moves[i].Card);
            pending[i] = (moves[i] with { Card = card }, card.Zone, (card as Card)?.Ref, i);
        }
        var game = ctx.Game;
        var order = ApnapOrdering.By(pending, p => p.Move.Controller ?? p.Move.Card.Owner,
            game?.AllPlayers ?? ctx.Controller?.Game?.Players ?? [],
            game?.ActivePlayer ?? ctx.Controller?.Game?.Services.Effects.ActivePlayer);
        var prepared = new PreparedMove?[pending.Length];
        var seen = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        var batch = pending.Length > 1 ? new EntryBatch() : null;
        var batchContext = batch is null ? ctx : ctx with { EntryBatch = batch };
        try
        {
            foreach (var entry in order)
            {
                var card = entry.Move.Card;
                if (card.Zone != entry.From || (card as Card)?.Ref != entry.Stamp || !seen.Add(card)) continue;
                if (IntentFor(entry.Move, entry.From) is { } intent)
                    prepared[entry.Index] = await PrepareMoveAsync(intent, batchContext).ConfigureAwait(false);
            }
            ctx.Ct.ThrowIfCancellationRequested();
            if (batch is not null) await batch.ApplyPaymentsAsync(ctx.Ct).ConfigureAwait(false);
        }
        catch
        {
            foreach (var entry in prepared)
                if (entry is { Move.Intent.ToZone: ZoneType.Battlefield, Move.Card: Permanent permanent })
                    CopyGifts.AbandonEntry(permanent);
            throw;
        }

        using (Simultaneously())
        {
            foreach (var entry in prepared)
                if (entry is { } ready) _simultaneous!.Add(ready);
        }
        if (drain && _simultaneous is null) await ctx.AwaitReturnsAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Run <paramref name="after"/> once the moves of the open simultaneous move
    /// have been made and announced (at once when none is open): what an effect
    /// does or announces "after" its cards moved (a sacrifice's
    /// <c>PermanentSacrificedEvent</c>, a state-based action's report).
    /// </summary>
    internal void AfterTheseMoves(Action after)
    {
        ArgumentNullException.ThrowIfNull(after);
        if (_simultaneous is { } open) open.After(after);
        else after();
    }

    /// <summary>
    /// CR 400.7, 704.3 — <paramref name="card"/> is already moving in the open
    /// simultaneous move: a second move of it (a creature that is both a
    /// legend-rule loser and destroyed) is not made, and its replacements are
    /// not offered again, so a replacement with a side effect ("exile it
    /// instead and create a token") or a choice is applied once.
    /// </summary>
    private bool AlreadyMovingTogether(ICard card) => _simultaneous?.Holds(card) == true;

    /// <summary>CR 603.10a — read before any part of the move.</summary>
    private static MoveLki CaptureLki(ICard card, ZoneType fromZone)
    {
        var (types, subtypes) = fromZone == ZoneType.Battlefield ? LkiCharacteristics(card) : (null, null);
        return new MoveLki(
            card.Controller,
            types,
            subtypes,
            card is Card { IsExiledFaceDown: true },
            FaceDownBeforeTheMove(card),
            card is Permanent { IsToken: true },
            card.Owner?.Game?.ObserveCard?.Invoke(card, fromZone));
    }

    /// <summary>CR 701.21a, 111.7 — the sacrifice a move is, read from what the
    /// game knew before it: the sacrificing player is the permanent's controller
    /// (CR 701.21a) and a token is one though it is gone from the graveyard
    /// as soon as it lands. Null for a move that is no sacrifice.</summary>
    private static PermanentSacrificedEvent? SacrificeOf(ZoneMoveIntent intent, ZoneType from, ICard moved, MoveLki lki) =>
        intent.Sacrificed && from == ZoneType.Battlefield && (lki.Controller ?? moved.Owner) is { } sacrificing
            ? new PermanentSacrificedEvent(moved, sacrificing, lki.WasToken)
            : null;

    /// <summary>CR 603.6, 603.10a — announce moves made at the same time: each
    /// move, all marked as one event, then the batch itself. One move is
    /// announced as a move of its own.</summary>
    private void AnnounceTogether(IReadOnlyList<Announcement> announcements)
    {
        if (announcements.Count == 0) return;

        // CR 603.6a, 707.5 — every entrant is on the battlefield with its
        // current abilities before the first move of this event is announced.
        // A copy grant made during replacement could not attach in the old zone.
        foreach (var announcement in announcements)
        {
            if (announcement.Moved is { ToZone: ZoneType.Battlefield, Card: Permanent { ActiveEffects: { } effects } })
            {
                effects.SyncAbilityGrants();
                if (announcement.Moved.Card.Controller?.Game is { } game)
                    Keywords.DayboundNightbound.Reconcile(game);
                break; // all moves in this batch belong to the same game
            }
        }

        // A sacrifice is announced inside the event of its move, so what it
        // looks back at is that event's game before the move (CR 603.10a):
        // alone it is an event of one.
        if (announcements.Count == 1 && announcements[0].Sacrifice is null)
        {
            Announce(announcements[0]);
            return;
        }

        var moved = new CardMovedEvent[announcements.Count];
        for (var i = 0; i < moved.Length; i++) moved[i] = announcements[i].Moved;
        var batch = new SimultaneousMoves(moved);
        foreach (var e in moved) e.Simultaneous = batch;
        foreach (var announcement in announcements) Announce(announcement);
        // CR 701.21a — each sacrifice, after every move of the event has been
        // announced and before the event is closed, so the abilities of the
        // permanents that left (a Mayhem Devil sacrificed with the rest) still
        // look back at it.
        foreach (var announcement in announcements)
        {
            if (announcement.Sacrifice is not { } sacrifice) continue;
            sacrifice.Move = announcement.Moved;
            _eventBus?.Publish(sacrifice);
        }
        _eventBus?.Publish(new CardsMovedTogetherEvent(batch));
    }

    /// <summary>The moves of one simultaneous event, made when it is disposed.</summary>
    private sealed class SimultaneousScope(ZoneService zones) : IDisposable
    {
        private readonly List<PendingMove> _moves = new();
        private readonly HashSet<ICard> _moving = new(ReferenceEqualityComparer.Instance);
        private Dictionary<ICard, PreparedMove>? _awaited;
        private List<Action>? _after;
        private List<(Permanent Outgoing, Permanent Incoming)>? _exchanges;

        public void RequireExchange(Permanent outgoing, Permanent incoming) =>
            (_exchanges ??= []).Add((outgoing, incoming));
        private bool _closed;

        public void Add(PendingMove move)
        {
            // The first move of a card stands (CR 704.3: a creature that is
            // both a legend-rule loser and destroyed goes once).
            if (!_moving.Add(move.Card)) return;
            // CR 603.10a — its body and granted triggers as it leaves, before
            // anything of this event has moved (a lord dying with it).
            if (move.From == ZoneType.Battlefield && move.Intent.ToZone != ZoneType.Battlefield)
                (move.Card as Permanent)?.HoldAsItLeaves();
            _moves.Add(move);
        }

        public bool Holds(ICard card) => _moving.Contains(card);

        public void Add(PreparedMove move)
        {
            if (Holds(move.Move.Card)) return;
            (_awaited ??= new(ReferenceEqualityComparer.Instance)).Add(move.Move.Card, move);
            Add(move.Move);
        }

        public void After(Action after) => (_after ??= new()).Add(after);

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            // Moves the announcements cause are events of their own.
            zones._simultaneous = null;

            var made = new List<Announcement>(_moves.Count);
            var entering = false;
            foreach (var m in _moves) entering |= m.Intent.ToZone == ZoneType.Battlefield;
            // CR 613.7m — objects that enter together are stamped in APNAP order.
            using (entering && _moves.Count > 1
                       ? Majik.Core.Game.TimestampAuthority.For(_moves[0].Card).Together()
                       : null)
            {
                // Rule 101.4, 303.4f. Decide every attachment in APNAP order against the
                // same board. Preserve the caller's order of move notifications.
                var order = _moves.FirstOrDefault().Card?.Owner?.Game;
                var choices = order is null ? _moves : ApnapOrdering.By(_moves,
                    m => m.Intent.Controller ?? m.Card.Owner, order.Players, order.Services.Effects.ActivePlayer);
                var prepared = new Dictionary<ICard, PreparedMove>(ReferenceEqualityComparer.Instance);
                foreach (var move in choices)
                {
                    if (move.IsCurrent && !RefusedForALeaver(move.Card, move.Intent.ToZone, move.Intent.Controller)
                        && (_awaited?.GetValueOrDefault(move.Card) ?? zones.Prepare(move)) is { } ready)
                        prepared.Add(move.Card, ready);
                    else if (move.Card is Permanent permanent)
                    {
                        permanent.ReleaseAsItLeaves();
                        if (_awaited?.ContainsKey(move.Card) == true) CopyGifts.AbandonEntry(permanent);
                    }
                }
                foreach (var (outgoing, incoming) in _exchanges ?? [])
                {
                    if (prepared.TryGetValue(outgoing, out var leave) && leave.Move.Intent.ToZone == ZoneType.Hand
                        && prepared.TryGetValue(incoming, out var enter) && enter.Move.Intent.ToZone == ZoneType.Battlefield) continue;
                    prepared.Remove(outgoing);
                    prepared.Remove(incoming);
                    outgoing.ReleaseAsItLeaves();
                    CopyGifts.AbandonEntry(incoming);
                }
                // Rule 303.4f. Battlefield registrations may inspect a different entrant.
                // Finish every placement and attachment before releasing entry observers.
                List<PendingMove>? entries = null;
                foreach (var move in _moves)
                {
                    if (!prepared.TryGetValue(move.Card, out var ready)) continue;
                    var enters = ready.Move.Intent.ToZone == ZoneType.Battlefield
                        && move.From != ZoneType.Battlefield && move.Card is Card;
                    made.Add(zones.Commit(ready, deferEntryNotification: enters));
                    if (enters) (entries ??= []).Add(ready.Move);
                }
                if (entries is not null)
                    foreach (var entry in entries)
                    {
                        ((Card)entry.Card).NotifyZoneChange(entry.From, ZoneType.Battlefield);
                        if (entry.Card is Permanent entrant) entry.OnEntered?.Invoke(entrant);
                    }
            }

            zones.AnnounceTogether(made);
            if (_after is null) return;
            foreach (var after in _after) after();
        }
    }

    private sealed class Joined : IDisposable
    {
        public static readonly Joined Instance = new();
        public void Dispose() { }
    }
}
