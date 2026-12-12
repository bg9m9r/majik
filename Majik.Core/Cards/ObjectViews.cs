using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// CR 608.2h — one object as an effect that asks about it sees it: the object
/// itself while it still exists, otherwise its last known information
/// (<see cref="ObjectSnapshot"/>). Resolve one from an <see cref="ObjectRef"/>
/// with <see cref="Majik.Core.Game.Game.CurrentOrLastKnown"/>.
/// </summary>
public interface IObjectView
{
    /// <summary>Its status as a permanent: counters, damage, attachments,
    /// imprinted cards, the costs paid for it. Empty for an object that is not
    /// on the battlefield and never was.</summary>
    PermanentState Status { get; }

    /// <summary>Its power; as it last existed on the battlefield once it has
    /// left.</summary>
    int Power { get; }

    /// <summary>Toughness companion to <see cref="Power"/>.</summary>
    int Toughness { get; }

    /// <summary>CR 400.7d — how the spell was cast that the object is, or came
    /// from.</summary>
    internal CastStamps Cast { get; }

    /// <summary>CR 614.12 — what was chosen as it entered.</summary>
    internal ChoiceSlots Choices { get; }
}

/// <summary>
/// CR 603.10a / 608.2h — an object as it last existed on the battlefield or the
/// stack, taken by the move that ended it and kept by the game under its
/// <see cref="ObjectRef"/> (<see cref="Majik.Core.Game.Game.LastKnown"/>). The
/// card's later moves do not change it.
/// </summary>
public sealed class ObjectSnapshot : IObjectView
{
    private readonly Card _card;
    private readonly CastStamps _cast;
    private readonly ChoiceSlots _choices;

    internal ObjectSnapshot(ObjectRef reference, Card card, ZoneType zone, ZoneType to, PermanentState? status, CastStamps? cast, ChoiceSlots? choices, Players.Player? controller, Effects.CopyEffects.Snapshot? copiable, ObjectNames names)
    {
        Ref = reference;
        Controller = controller;
        Copiable = copiable;
        Names = names;
        _card = card;
        Zone = zone;
        MovedTo = to;
        Status = status ?? new PermanentState(owner: null);
        _cast = cast ?? new CastStamps();
        _choices = choices ?? new ChoiceSlots();
    }

    /// <summary>The object this is the information of.</summary>
    public ObjectRef Ref { get; }

    /// <summary>The zone it was in: the battlefield or the stack.</summary>
    public ZoneType Zone { get; }

    internal ZoneType MovedTo { get; }

    public PermanentState Status { get; }

    /// <summary>CR 603.10a — who controlled it as it left the battlefield
    /// (or the stack), before the move gave it back to its owner.</summary>
    internal Players.Player? Controller { get; }

    internal Effects.CopyEffects.Snapshot? Copiable { get; }

    /// <summary>CR 608.2h. The names of this object immediately before it left its zone.</summary>
    internal ObjectNames Names { get; }

    public int Power => Status.Power ?? CurrentObjectView.PowerOf(_card);

    public int Toughness => Status.Toughness ?? CurrentObjectView.ToughnessOf(_card);

    CastStamps IObjectView.Cast => _cast;

    ChoiceSlots IObjectView.Choices => _choices;

    /// <summary>The same record for a simulated copy of the game, its cards
    /// those of the copy. It is of the copy of the object this one is of: for a
    /// face-down permanent that left the battlefield, the face-down object
    /// (CR 708.9: a 2/2 with no name), not the card it represented.</summary>
    internal ObjectSnapshot CopyFor(
        Func<Card, Card> copyOf, IReadOnlyDictionary<Players.Player, Players.Player> players, Simulation.SimRebinder rebinder)
    {
        var card = copyOf(_card);
        var status = Status.CopyFor(card as Permanent);
        status.RelinkFrom(Status, copyOf, players);
        var choices = _choices.Copy();
        if (choices.Player is { } chosen && players.TryGetValue(chosen, out var cloned)) choices.Player = cloned;
        return new ObjectSnapshot(Ref, card, Zone, MovedTo, status, _cast.Copy(), choices,
            Controller is { } was && players.TryGetValue(was, out var copied) ? copied : null,
            (Effects.CopyEffects.Snapshot?)rebinder.Rebind(Copiable), Names);
    }
}

/// <summary>The object a card is now.</summary>
internal sealed class CurrentObjectView(Card card) : IObjectView
{
    public PermanentState Status => card is Permanent p ? p.LiveState : new PermanentState(owner: null);

    public int Power => PowerOf(card);

    public int Toughness => ToughnessOf(card);

    CastStamps IObjectView.Cast => card.CastOfThisObject;

    ChoiceSlots IObjectView.Choices => card.ChoicesMade ?? new ChoiceSlots();

    internal static int PowerOf(Card card) => card is Permanent p ? p.GetEffectivePower() : 0;

    internal static int ToughnessOf(Card card) => card is Permanent p ? p.GetEffectiveToughness() : 0;
}

/// <summary>
/// What a caller that names no object reads (an effect run outside any stack
/// object): the card while it is where such information lives, otherwise the
/// object that left there last.
/// </summary>
internal sealed class UnnamedObjectView(Card card) : IObjectView
{
    private ObjectSnapshot? Permanent =>
        card.Zone == ZoneType.Battlefield ? null : card.Memory?.LatestPermanent(card.Ref.CardId);

    public PermanentState Status => Permanent?.Status ?? new CurrentObjectView(card).Status;

    public int Power => Permanent?.Status.Power ?? CurrentObjectView.PowerOf(card);

    public int Toughness => Permanent?.Status.Toughness ?? CurrentObjectView.ToughnessOf(card);

    CastStamps IObjectView.Cast =>
        (card.Zone is ZoneType.Stack or ZoneType.Battlefield
            ? null
            : (card.Memory?.LatestCast(card.Ref.CardId) as IObjectView)?.Cast)
        ?? card.CastOfThisObject;

    ChoiceSlots IObjectView.Choices =>
        (Permanent as IObjectView)?.Choices ?? card.ChoicesMade ?? new ChoiceSlots();
}

internal static class ObjectViews
{
    /// <summary>
    /// CR 608.2h / 113.7a — <paramref name="card"/> as the object
    /// <paramref name="reference"/> names: the card while it is still that
    /// object, otherwise that object's last known information, however many
    /// times the card has moved since. A null reference, or one to another card,
    /// names no object of this card.
    /// </summary>
    public static IObjectView Of(Card card, ObjectRef? reference)
    {
        if (reference is not { } named || named.CardId != card.Ref.CardId) return new UnnamedObjectView(card);
        if (named == card.Ref) return new CurrentObjectView(card);
        return card.Memory?.Of(named) is { } gone ? gone : new CurrentObjectView(card);
    }

    // Rules 208.3, 608.2h. A missing P/T cannot win a comparison, on a
    // current permanent or in the last known information for a named object.
    internal static (int? Power, int? Toughness) CreatureBodyOf(Card card, ObjectRef? reference)
    {
        if (Of(card, reference) is ObjectSnapshot snapshot)
            return (snapshot.Status.Power, snapshot.Status.Toughness);
        return card is Permanent permanent ? permanent.CurrentCreatureBody() : (null, null);
    }

    /// <summary>"if at least N mana of a colour was spent to cast it".</summary>
    public static bool SpentAtLeast(this IObjectView view, ManaColor color, int count) =>
        view.Cast.PendingCastColorCounts is { } ledger && ledger.TryGetValue(color, out var spent) && spent >= count;
}
