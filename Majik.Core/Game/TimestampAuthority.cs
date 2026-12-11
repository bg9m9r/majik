using Majik.Core.Cards;
using Majik.Core.Layers;
using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>
/// CR 613.7 — the game's one timestamp authority (structural step 6.3, #4585).
/// Every <see cref="Timestamp"/> the layer system orders by is made here, by
/// the rule that gives it, on the game's one clock: nothing else constructs a
/// stamp (<c>TimestampAuthorityGuardTests</c>), so what is stamped later is
/// later, whatever kind of thing it is.
///
/// <list type="table">
///   <item><term>613.7a</term><description>a static ability's effect has no stamp
///   of its own: <see cref="OfAStaticAbility"/> is the later of its object's stamp
///   and the stamp of the effect that gave the object the ability. An object that
///   is stamped again takes its abilities' effects with it, in the order they
///   had.</description></item>
///   <item><term>613.7b</term><description><see cref="ForAnEffect"/>: the effect
///   of a resolving spell or ability, when it is created.</description></item>
///   <item><term>613.7c</term><description><see cref="ForACounter"/>: a counter as
///   it is put on; every counter of that kind on the object takes the same
///   stamp.</description></item>
///   <item><term>613.7d</term><description><see cref="ForAnObjectEntering"/>: an
///   object as it enters a zone, any zone. A card that changes zones is a new
///   object (CR 400.7) with a new stamp.</description></item>
///   <item><term>613.7e</term><description><see cref="ForAnAttachment"/>: an Aura,
///   Equipment or Fortification each time it becomes attached.</description></item>
///   <item><term>613.7f</term><description><see cref="ForATurnedPermanent"/>: a
///   permanent each time it is turned face up or face down.</description></item>
///   <item><term>613.7g</term><description><see cref="ForATransformedPermanent"/>:
///   a double-faced permanent each time it transforms or converts.</description></item>
///   <item><term>613.7h-k</term><description>planes, phenomena, schemes,
///   vanguards, conspiracies and stickers: no game here has one.</description></item>
///   <item><term>613.7m</term><description><see cref="Together"/>: objects that
///   enter at once are ordered by APNAP, the active player's first.</description></item>
///   <item><term>613.7n</term><description>holds by the order of the calls: an
///   object is stamped as it enters, before a resolving spell or ability can
///   create an effect on it, so its own static abilities' effects are the
///   earlier ones.</description></item>
/// </list>
///
/// <para>A game has one (<see cref="Game.Timestamps"/>), on the game's clock; a
/// simulated copy has its own, which goes on from the same moment. Stamps and
/// the order of events share that clock, so "after" means the same for
/// both.</para>
/// </summary>
public sealed class TimestampAuthority
{
    private readonly Func<ILogicalClock> _clock;
    private readonly Func<IReadOnlyList<Player>>? _apnap;
    private List<(Card Card, Timestamp Stamp)>? _together;

    /// <param name="clock">The game's clock.</param>
    /// <param name="apnap">The game's players in APNAP order now (CR 101.4);
    /// null where there is no game.</param>
    internal TimestampAuthority(Func<ILogicalClock> clock, Func<IReadOnlyList<Player>>? apnap = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _apnap = apnap;
    }

    /// <summary>
    /// The authority of the game the current flow is in: the one on the clock
    /// that game installed (<see cref="Game.EnterScope"/>). For what is built
    /// with no game to ask (an effect object under construction, a card nobody
    /// owns yet); a card of a game is stamped by <see cref="For"/>.
    /// </summary>
    internal static TimestampAuthority Current { get; } = new(static () => LogicalClockScope.Current);

    /// <summary>The authority of <paramref name="card"/>'s game; for a card in
    /// no game, <see cref="Current"/>.</summary>
    internal static TimestampAuthority For(ICard? card) => Of(card?.Owner ?? card?.Controller);

    /// <summary>The authority of <paramref name="player"/>'s game; for a
    /// player in no game, <see cref="Current"/>.</summary>
    internal static TimestampAuthority Of(Player? player) => player?.Game?.Timestamps ?? Current;

    /// <summary>The one place a stamp is made.</summary>
    private Timestamp Next() => new(_clock().NextOrder());

    // CR 614.12 and 613.7d. The entrant would have a later timestamp than
    // anything already on the battlefield. This stamp never enters the game.
    internal static Timestamp ProspectiveEntry => new(long.MaxValue);

    /// <summary>CR 613.7a — the stamp of the effect of a static ability: the
    /// later of the stamp of the object it is on and the stamp of the effect
    /// that gave the object the ability (none for an ability of its own).</summary>
    public static Timestamp OfAStaticAbility(Timestamp ofItsObject, Timestamp gainedAt = default) =>
        Timestamp.Later(ofItsObject, gainedAt);

    /// <summary>CR 613.7b — a continuous effect a resolving spell or ability
    /// creates, as it is created.</summary>
    internal Timestamp ForAnEffect() => Next();

    /// <summary>CR 613.7c — a counter as it is put on an object or player.
    /// The caller gives the same stamp to every counter of that kind there.</summary>
    internal Timestamp ForACounter() => Next();

    /// <summary>CR 613.7d — <paramref name="entering"/> as it enters a zone.
    /// Inside <see cref="Together"/> it is one of the objects entering at
    /// once (CR 613.7m).</summary>
    internal Timestamp ForAnObjectEntering(Card entering)
    {
        var stamp = Next();
        _together?.Add((entering, stamp));
        return stamp;
    }

    /// <summary>CR 613.7e — an Aura, Equipment or Fortification as it becomes
    /// attached to an object or player.</summary>
    internal Timestamp ForAnAttachment() => Next();

    /// <summary>CR 613.7f — a permanent as it is turned face up or face down.</summary>
    internal Timestamp ForATurnedPermanent() => Next();

    /// <summary>CR 613.7g — a double-faced permanent as it transforms or converts.</summary>
    internal Timestamp ForATransformedPermanent() => Next();

    /// <summary>
    /// CR 613.7m — until the scope ends, the objects that enter a zone do so at
    /// once: one effect puts them there together (Living End, a mass return, a
    /// spell that makes each player put a card onto the battlefield). When it
    /// ends their relative stamps are the APNAP order (CR 101.4): the objects
    /// the active player controls (or owns, with no controller) are the
    /// earlier ones, then each other player's in turn order. Within one
    /// player's objects the order the effect put them in stands; that player's
    /// own choice of it is <c>Majik-Gaming/majik#4991</c>.
    ///
    /// <para>The objects keep the stamps the entry gave out, in the new order,
    /// so nothing else stamped meanwhile changes place against the group. A
    /// scope opened inside another joins it. Outside a game (no players to
    /// order by) the scope does nothing.</para>
    /// </summary>
    internal IDisposable Together()
    {
        if (_together is not null || _apnap is null) return Joined.Instance;
        _together = new List<(Card, Timestamp)>();
        return new EnteringTogether(this);
    }

    private void Order()
    {
        var entered = _together!;
        _together = null;
        var apnap = _apnap!();
        // An object stamped again since (it moved on, became attached) takes part
        // with its last entry in the scope if that is its stamp now, else not at all.
        entered.RemoveAll(e => e.Card.Timestamp != e.Stamp);
        if (entered.Count < 2) return;

        var stamps = entered.Select(e => e.Stamp).Order().ToList();
        var ordered = entered
            .Select((e, put) => (e.Card, Put: put, Seat: SeatOf(e.Card, apnap)))
            .OrderBy(e => e.Seat).ThenBy(e => e.Put)
            .ToList();
        for (var i = 0; i < ordered.Count; i++) ordered[i].Card.TakeStamp(stamps[i]);
    }

    private static int SeatOf(Card card, IReadOnlyList<Player> apnap)
    {
        var player = card.Controller ?? card.Owner;
        for (var i = 0; i < apnap.Count; i++)
            if (ReferenceEquals(apnap[i], player)) return i;
        return apnap.Count;
    }

    private sealed class EnteringTogether(TimestampAuthority authority) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            authority.Order();
        }
    }

    private sealed class Joined : IDisposable
    {
        public static readonly Joined Instance = new();
        public void Dispose() { }
    }
}
