using Majik.Core.Cards;
using Majik.Core.Events;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 603.7c — what a delayed triggered ability was created for: the objects
/// its text calls "it", "that creature", "those cards". Each is that object and
/// no later object of the same card (CR 400.7, <see cref="TrackedObject"/>):
/// "sacrifice it at the beginning of the next end step" does nothing to a
/// creature that left and came back, and "return it" returns nothing once the
/// exiled card has gone elsewhere.
/// <para>Every delayed triggered ability says which it is; none is a default.</para>
/// </summary>
public sealed class About
{
    private readonly IReadOnlyList<TrackedObject> _objects;
    private readonly bool _actsOnThem;

    private About(IEnumerable<ICard?> cards, bool actsOnThem)
    {
        _objects = cards.Select(TrackedObject.Of).OfType<TrackedObject>().ToList();
        _actsOnThem = actsOnThem;
    }

    /// <summary>The ability names no object: "at the beginning of your next
    /// upkeep, pay {2}{U}{U}", "draw a card at the beginning of the next turn's
    /// upkeep".</summary>
    public static About NoObject { get; } = new([], actsOnThem: false);

    /// <summary>
    /// The ability does something to <paramref name="cards"/> as the objects
    /// they are now ("sacrifice it", "exile them", "return it to the
    /// battlefield"): take them after the move that put them where the ability
    /// expects them. Once none of them is that object any more the ability
    /// resolves and does nothing (CR 603.7c); while some are, its effect acts on
    /// <see cref="StillThere"/> only.
    /// </summary>
    public static About Objects(params ICard?[] cards) => new(cards, actsOnThem: true);

    /// <inheritdoc cref="Objects(ICard?[])"/>
    public static About Objects(IEnumerable<ICard> cards) => new(cards, actsOnThem: true);

    /// <summary>
    /// The ability waits for something to happen to <paramref name="cards"/> as
    /// the objects they are now ("when that creature dies this turn, …") and
    /// then does something that does not need them. Its condition asks
    /// <see cref="IsAbout(CardMovedEvent)"/> or <see cref="Names"/>.
    /// </summary>
    public static About Watching(params ICard?[] cards) => new(cards, actsOnThem: false);

    /// <summary>The objects named, each by its <see cref="ObjectRef"/>.</summary>
    public IReadOnlyList<TrackedObject> Named => _objects;

    /// <summary>The cards that are still the objects named.</summary>
    public IEnumerable<Card> StillThere => _objects.Select(o => o.Current).OfType<Card>();

    /// <summary><paramref name="card"/> is one of the objects named, and still is.</summary>
    public bool Names(ICard? card) => _objects.Any(o => o.Is(card));

    /// <summary>CR 603.10a — <paramref name="moved"/> is one of the objects
    /// named leaving the battlefield: the permanent that left, not an earlier
    /// or later object of the same card.</summary>
    public bool IsAbout(CardMovedEvent moved)
    {
        ArgumentNullException.ThrowIfNull(moved);
        var left = moved.ObjectThatLeft;
        return left is not null && _objects.Any(o => o.Ref == left);
    }

    /// <summary>CR 603.7c — the ability acts on objects and none of them is
    /// still that object: it resolves and does nothing.</summary>
    internal bool HasNothingLeftToActOn => _actsOnThem && _objects.Count > 0 && !StillThere.Any();
}
