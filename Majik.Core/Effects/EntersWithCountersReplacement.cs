using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 122.6, 614.1c — "this permanent enters with N counters of a given kind on
/// it" replacement. Watches the card's own entry <see cref="ZoneMoveIntent"/>
/// and queues the counters onto the intent, so
/// <see cref="Services.ZoneService"/> places them as the permanent lands: it
/// enters WITH the counters, and no player gets priority while it has none
/// (#4050 — never an enters trigger; <c>EntersWithCountersBinder</c> registers
/// one for every card whose oracle text prints the clause).
///
/// <para>
/// +1/+1 counters route through the dedicated
/// <see cref="ZoneMoveIntent.PlusOneCountersOnEnter"/> channel so they keep
/// participating in P/T layering and Hardened Scales' "+1 more" bump. Every
/// other counter type (charge, mining, time, stun, wish, …) flows through the
/// generic <see cref="ZoneMoveIntent.CountersOnEnter"/> bag.
/// </para>
///
/// <para>
/// Counts: fixed (Triskelion, Gemstone Mine, Vivid lands), dynamic via a
/// <see cref="Func{TResult}"/> (Everflowing Chalice's kicks, Avatar of the
/// Resolute's count of other creatures), or read off the entry itself
/// (X of the cast and Sunburst only when it enters from the stack,
/// CR 107.3m, 702.44a).
/// </para>
/// </summary>
public sealed class EntersWithCountersReplacement : IReplacementEffect<ZoneMoveIntent>, IReplacementSource
{
    Majik.Core.Cards.ICard? IReplacementSource.Source => _card;

    private readonly ICard _card;
    private readonly Func<ZoneMoveIntent, CounterType> _type;
    private readonly Func<ZoneMoveIntent, int> _amount;

    /// <summary>
    /// Fixed +1/+1 count — the original shape, preserved so existing callers
    /// (Spike Feeder, Servant of the Scale, Modular) compile unchanged.
    /// </summary>
    public EntersWithCountersReplacement(ICard card, int amount)
        : this(card, CounterType.PlusOnePlusOne, amount)
    {
    }

    /// <summary>Fixed count of an arbitrary counter type.</summary>
    public EntersWithCountersReplacement(ICard card, CounterType type, int amount)
        : this(card, type, () => amount)
    {
    }

    /// <summary>
    /// Dynamic count of an arbitrary counter type — the count is evaluated
    /// once, lazily, when the ETB intent is being replaced (CR 614.1d /
    /// CR 702.32c). Everflowing Chalice keys this on
    /// <see cref="Card.TimesKicked"/>.
    /// </summary>
    public EntersWithCountersReplacement(ICard card, CounterType type, Func<int> amount)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(amount);
        _type = _ => type;
        _amount = _ => amount();
    }

    /// <summary>
    /// #4050 — the kind and the count read off the entry itself (CR 614.1c,
    /// 614.12): a variable count of the cast ("X", Sunburst) applies only to the
    /// spell entering as it resolves (<see cref="ZoneMoveIntent.FromZone"/> is
    /// the stack; CR 107.3m, 702.44a), and Sunburst's kind depends on whether
    /// the permanent enters as a creature.
    /// </summary>
    public EntersWithCountersReplacement(ICard card, Func<ZoneMoveIntent, CounterType> type, Func<ZoneMoveIntent, int> amount)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _type = type ?? throw new ArgumentNullException(nameof(type));
        _amount = amount ?? throw new ArgumentNullException(nameof(amount));
    }

    /// <summary>
    /// CR 702.138c — "escapes with N counters": <paramref name="card"/> enters
    /// with them when the spell it was had escaped (cast from a graveyard for
    /// its escape cost, CR 702.138b), and with none on any other entry.
    /// </summary>
    public static EntersWithCountersReplacement WhenEscaped(ICard card, CounterType type, int amount) =>
        new(card, _ => type,
            intent => intent.FromZone == ZoneType.Stack && intent.Card is Card { WasCastForEscape: true } ? amount : 0);

    public ICard EntryAbilitySource => _card;
    public bool OneShot => false;
    public object? Tag => this;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _card)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        var n = _amount(intent);
        if (n <= 0) return intent;
        var type = _type(intent);

        // +1/+1 keeps its dedicated channel (P/T layering + Hardened Scales
        // observation); every other type queues onto the generic bag.
        // Additive — a card stacking two ETB-counter sources of the same type
        // accumulates instead of clobbering.
        return type == CounterType.PlusOnePlusOne
            ? intent with { PlusOneCountersOnEnter = intent.PlusOneCountersOnEnter + n }
            : intent.WithExtraCounter(type, n);
    }
}
