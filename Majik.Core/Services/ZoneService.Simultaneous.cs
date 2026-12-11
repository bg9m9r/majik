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

    /// <summary>CR 701.21a. The move is a sacrifice, which is announced with it.</summary>
    internal bool Sacrificed { get; init; }

    /// <summary>CR 107.3m. The X announced for the spell that becomes this permanent; null
    /// for every other entry, also a later one of the same card.</summary>
    internal int? CastX { get; init; }

    /// <summary>CR 401.7. Where in its owner's library the card goes: 0 is the top, null the
    /// bottom. Read only for a move to a library.</summary>
    internal int? LibraryIndex { get; init; }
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
    /// event. Each move is offered to replacement effects. When the scope ends,
    /// last known information for every accepted move is read from the same board
    /// before any of them are made and announced. A card already moving in the scope is not moved again
    /// (the first move stands). A scope opened inside another joins it. Battlefield entries by direct
    /// add or token creation participate in the same event.
    /// </summary>
    public IDisposable Simultaneously()
    {
        _simultaneous?.Accept(awaited: false);
        if (_simultaneous is not null) return Joined.Instance;
        _simultaneous = new SimultaneousScope(this, awaited: false);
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

    /// <summary>
    /// Awaited form of <see cref="MoveCardsTo"/>. Moving the objects, announcing the event
    /// and making the immediate returns it causes (CR 610.3) are one operation: when it
    /// completes, the next instruction may begin. A replacement that asks a player
    /// (CR 614.12, 616.1) is asked through <paramref name="ctx"/>.
    /// </summary>
    /// <param name="prepared">What the same event does to the objects that stay, once every
    /// replacement has been applied and before the first move is announced.</param>
    public ValueTask MoveCardsToAsync(IReadOnlyList<ZoneMove> moves, ResolutionContext ctx, Action? prepared = null) =>
        MoveTogetherAsync(Plan(moves), ctx, beforeCommit: prepared);

    /// <summary>The returns of one departure event, made by the boundary that is already running.</summary>
    internal ValueTask CommitReturnsAsync(IReadOnlyList<ZoneMove> moves, ResolutionContext ctx) =>
        MoveTogetherAsync(Plan(moves), ctx, returning: true);

    private List<PlannedMove> Plan(IReadOnlyList<ZoneMove> moves)
    {
        ArgumentNullException.ThrowIfNull(moves);
        var planned = new List<PlannedMove>(moves.Count);
        var seen = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        foreach (var named in moves)
        {
            var move = named with { Card = Revealed(named.Card) };
            if (!seen.Add(move.Card) || IntentFor(move, move.Card.Zone) is not { } intent) continue;
            planned.Add(move is { To: ZoneType.Library, LibraryIndex: not null, Card.Owner.Zones.Library: Zone library }
                ? new(intent, (library, move.LibraryIndex)) : new(intent));
        }
        return planned;
    }

    /// <summary>One object of an awaited event, as the instruction moves it.</summary>
    private readonly record struct PlannedMove(
        ZoneMoveIntent Intent, (Zone Zone, int? Index)? Direct = null, Action<Permanent>? OnEntered = null);

    /// <summary>
    /// The one awaited move. Every entry is prepared against the battlefield as it is
    /// before the event, in APNAP order of the choosers (CR 101.4, 614.12); then all of
    /// them commit, are announced as one event, and the returns that event causes are made.
    /// </summary>
    private async ValueTask MoveTogetherAsync(IReadOnlyList<PlannedMove> moves, ResolutionContext ctx,
        bool returning = false, Action? beforeCommit = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (_simultaneous is not null)
            throw new InvalidOperationException(
                "An awaited move cannot join an open simultaneous move: name every card of the event in MoveCardsToAsync (CR 101.4).");
        // CR 610.3 - a return an earlier event owes comes before this one.
        var triggers = (ctx.Controller ?? (moves.Count == 0 ? null : moves[0].Intent.Card.Owner))?.Game?.Services.Triggers;
        if (!returning && triggers is not null) await triggers.DrainReturnsAsync(ctx).ConfigureAwait(false);
        if (moves.Count == 0)
        {
            beforeCommit?.Invoke();
            return;
        }

        var stamps = new ObjectRef?[moves.Count];
        for (var i = 0; i < stamps.Length; i++) stamps[i] = (moves[i].Intent.Card as Card)?.Ref;
        var answers = new EntryAnswers();
        PreparedMove?[] prepared;
        while (true)
        {
            prepared = new PreparedMove?[moves.Count];
            // Nothing is final before the commit: a player who left during a question changed
            // the board every entry is prepared against, so all of them are prepared again.
            try
            {
                await PrepareTogetherAsync(moves, stamps, prepared, answers, ctx).ConfigureAwait(false);
                break;
            }
            catch (EntryBoardChanged)
            {
                Abandon(prepared);
                answers.PrepareAgain();
            }
            catch
            {
                Abandon(prepared);
                throw;
            }
        }

        if (prepared.Length == 1)
        {
            if (prepared[0] is { } only) CommitAndAnnounce(only, beforeCommit);
            else beforeCommit?.Invoke();
        }
        else
        {
            using var together = new SimultaneousScope(this, awaited: true, beforeCommit);
            _simultaneous = together;
            foreach (var entry in prepared)
                if (entry is { } ready) together.Add(ready);
        }
        if (!returning && triggers is not null) await triggers.DrainReturnsAsync(ctx).ConfigureAwait(false);
    }

    private static void Abandon(PreparedMove?[] prepared)
    {
        foreach (var entry in prepared)
            if (entry is { Move.Intent.ToZone: ZoneType.Battlefield, Move.Card: Permanent permanent })
                CopyGifts.AbandonEntry(permanent);
    }

    // One event's entries in APNAP order. What each entering object's own choices decide
    // (a name, a type, a Siege's protector) is settled here, before its counters are.
    private async ValueTask PrepareTogetherAsync(IReadOnlyList<PlannedMove> moves, ObjectRef?[] stamps,
        PreparedMove?[] prepared, EntryAnswers answers, ResolutionContext ctx)
    {
        var batch = new EntryBatch(answers);
        ctx = ctx with { EntryBatch = batch };
        IEnumerable<int> order = Enumerable.Range(0, moves.Count);
        if (moves.Count > 1)
        {
            var game = ctx.Game;
            order = ApnapOrdering.By(order.ToArray(), i => moves[i].Intent.Controller ?? moves[i].Intent.Card.Owner,
                game?.AllPlayers ?? ctx.Controller?.Game?.Players ?? [],
                game?.ActivePlayer ?? ctx.Controller?.Game?.Services.Effects.ActivePlayer);
        }
        foreach (var i in order)
        {
            var (intent, direct, onEntered) = moves[i];
            var card = intent.Card;
            if (card.Zone != intent.FromZone || (card as Card)?.Ref != stamps[i]
                || RefusedForALeaver(card, intent.ToZone, intent.Controller)) continue;
            prepared[i] = await PrepareMoveAsync(intent, ctx, direct, onEntered).ConfigureAwait(false);
        }
        ctx.Ct.ThrowIfCancellationRequested();
        await batch.ApplyPaymentsAsync(ctx.Ct).ConfigureAwait(false);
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
        var (types, subtypes) = fromZone is ZoneType.Battlefield or ZoneType.Graveyard
            ? LkiCharacteristics(card) : (null, null);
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

    private static Announcement Occurrence(PendingMove move) =>
        Occurrence(move.Card, move.From, move.Intent.ToZone, move.Intent);

    private static Announcement Occurrence(ICard card, ZoneType from, ZoneType to,
        ZoneMoveIntent? intent = null)
    {
        var lki = CaptureLki(card, from);
        var moved = new CardMovedEvent(card, from, to, lki.Controller, lki.LeftFaceDownExile)
        {
            Departure = lki.Departure,
            DepartingObject = (card as Card)?.Ref,
            RevealedCard = intent is not null && from != to
                && (card is ManifestedCreature { IsFaceDown: true } && from == ZoneType.Battlefield
                    || card is Card { BackFaceOf: not null } && to is not (ZoneType.Battlefield or ZoneType.Stack))
                ? StandsFor(card) : null,
            LkiCardTypes = lki.Types,
            LkiSubtypes = lki.Subtypes,
            LeftFaceDown = lki.LeftFaceDown,
            CastX = to == ZoneType.Battlefield ? intent?.CastX : null,
        };
        var sacrifice = intent is null ? null : SacrificeOf(intent, from, card, lki);
        if (sacrifice is not null) sacrifice.Move = moved;
        moved.Sacrifice = sacrifice;
        return new Announcement(moved, [], sacrifice);
    }

    // CR 603.10a. All replacements, refusals and attachment choices have settled.
    private void MatchDepartures(IReadOnlyList<Announcement> announcements)
    {
        if (announcements.Count == 0) return;
        if (announcements.Count > 1 || announcements[0].Sacrifice is not null)
        {
            var moves = new CardMovedEvent[announcements.Count];
            for (int i = 0; i < moves.Length; i++) moves[i] = announcements[i].Moved;
            var batch = new SimultaneousMoves(moves);
            foreach (var move in moves) move.Simultaneous = batch;
            Triggers?.MatchDepartures(moves);
        }
        else if (Triggers is { } triggers) triggers.MatchDepartures([announcements[0].Moved]);
    }

    private void AnnounceTogether(IReadOnlyList<Announcement> announcements)
    {
        if (announcements.Count == 0) return;

        // CR 603.6a, 707.5 — reconcile grants once on the new board before any
        // arrival is read. This also drops temporary copied abilities from
        // the objects that left, even when the batch has no battlefield entry.
        ContinuousEffectsService? effects = null;
        Game.Game? enteredGame = null;
        foreach (var announcement in announcements)
        {
            var move = announcement.Moved;
            if (move.Card is not Permanent permanent) continue;
            if (move.ToZone == ZoneType.Battlefield)
            {
                effects = permanent.ActiveEffects;
                enteredGame = permanent.Controller?.Game;
                if (effects is not null) break;
            }
            else if (Triggers is not null && move.LeavesBattlefield) effects ??= permanent.ActiveEffects;
        }
        effects?.SyncAbilityGrants();
        if (enteredGame is not null) Keywords.DayboundNightbound.Reconcile(enteredGame);

        // CR 603.6a/c. Every arrival and its grants exist before the first
        // ordinary predicate runs. Publish each retained match with its actual move.
        if (Triggers is { } triggers)
        {
            foreach (var occurrence in announcements) triggers.RegisterArrival(occurrence.Moved);
            foreach (var occurrence in announcements) triggers.MatchArrivals(occurrence.Moved, occurrence.Sacrifice);
            triggers.ChooseDelayedOccurrences(announcements[0].Moved);
        }

        try
        {
            foreach (var announcement in announcements) Announce(announcement);
            // CR 701.21a — each sacrifice, after every move of the event has been
            // announced and before the event is closed, so the abilities of the
            // permanents that left (a Mayhem Devil sacrificed with the rest) still
            // look back at it.
            foreach (var announcement in announcements)
            {
                if (announcement.Sacrifice is not { } sacrifice) continue;
                _eventBus?.Publish(sacrifice);
            }
            if (announcements[0].Moved.Simultaneous is { } batch)
                _eventBus?.Publish(new CardsMovedTogetherEvent(batch));
        }
        finally
        {
            foreach (var announcement in announcements)
            {
                announcement.Moved.Matches = null;
                announcement.Moved.MatchedBy = null;
            }
        }
    }

    /// <summary>The moves of one simultaneous event, made when it is disposed.</summary>
    // Its moves are all awaited (prepared before it opened) or all synchronous, never both:
    // a synchronous move would not be in the choices the awaited ones were prepared with.
    private sealed class SimultaneousScope(ZoneService zones, bool awaited, Action? beforeCommit = null) : IDisposable
    {
        private readonly List<PendingMove> _moves = new();
        private readonly HashSet<ICard> _moving = new(ReferenceEqualityComparer.Instance);
        private Dictionary<ICard, PreparedMove>? _prepared;
        private List<Action>? _after;
        private List<(Permanent Outgoing, Permanent Incoming)>? _exchanges;

        public void RequireExchange(Permanent outgoing, Permanent incoming) =>
            (_exchanges ??= []).Add((outgoing, incoming));
        private bool _closed;

        public void Accept(bool awaited)
        {
            if (awaited != IsAwaited)
                throw new InvalidOperationException(
                    "An awaited and a synchronous move cannot share one simultaneous event (CR 101.4, 704.3).");
        }

        private bool IsAwaited => awaited;

        public void Add(PendingMove move)
        {
            Accept(awaited: false);
            AddMove(move);
        }

        private void AddMove(PendingMove move)
        {
            // The first move of a card stands (CR 704.3: a creature that is
            // both a legend-rule loser and destroyed goes once).
            if (!_moving.Add(move.Card)) return;
            _moves.Add(move);
        }

        public bool Holds(ICard card) => _moving.Contains(card);

        public void Add(PreparedMove move)
        {
            Accept(awaited: true);
            if (Holds(move.Move.Card)) return;
            (_prepared ??= new(ReferenceEqualityComparer.Instance)).Add(move.Move.Card, move);
            AddMove(move.Move);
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
                        && (awaited ? _prepared![move.Card] : zones.Prepare(move)) is { } ready)
                        prepared.Add(move.Card, ready);
                    else if (awaited && move.Card is Permanent permanent)
                        CopyGifts.AbandonEntry(permanent);
                }
                foreach (var (outgoing, incoming) in _exchanges ?? [])
                {
                    if (prepared.TryGetValue(outgoing, out var leave) && leave.Move.Intent.ToZone == ZoneType.Hand
                        && prepared.TryGetValue(incoming, out var enter) && enter.Move.Intent.ToZone == ZoneType.Battlefield) continue;
                    prepared.Remove(outgoing);
                    prepared.Remove(incoming);
                    CopyGifts.AbandonEntry(incoming);
                }
                // CR 603.10a, 608.2h. Freeze the body and copiable values only once
                // every replacement and choice has settled, on the same board as the matches.
                List<PendingMove>? entries = null;
                try
                {
                    foreach (var move in _moves)
                    {
                        if (!prepared.TryGetValue(move.Card, out var ready)) continue;
                        made.Add(Occurrence(ready.Move));
                        if (made[^1].Moved.LeavesBattlefield && move.Card is Permanent permanent)
                            permanent.HoldAsItLeaves();
                    }
                    zones.MatchDepartures(made);
                    beforeCommit?.Invoke();
                    int index = 0;
                    foreach (var move in _moves)
                    {
                        if (!prepared.TryGetValue(move.Card, out var ready)) continue;
                        var enters = ready.Move.Intent.ToZone == ZoneType.Battlefield
                            && move.From != ZoneType.Battlefield && move.Card is Card;
                        made[index] = zones.Commit(ready, made[index], deferEntryNotification: enters);
                        index++;
                        if (enters) (entries ??= []).Add(ready.Move);
                    }
                }
                catch
                {
                    foreach (var occurrence in made)
                        if (occurrence.Moved.LeavesBattlefield && occurrence.Moved.DepartedCard is Permanent permanent)
                            permanent.ReleaseAsItLeaves();
                    throw;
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
