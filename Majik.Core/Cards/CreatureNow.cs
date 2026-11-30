using System.Collections.Generic;
using System.Linq;

namespace Majik.Core.Cards;

/// <summary>
/// #4182 / #4056 — "is this a creature" by the object's CURRENT types, through
/// the layers (CR 205.1b, 613.1d), never by its C# class. A <see cref="Land"/>
/// animated until end of turn (Mutavault, Celestial Colonnade) is a creature;
/// a Vehicle built on a <see cref="Creature"/> shell is not one until it is
/// crewed (CR 301.7b). Every engine path that asks "is it a creature" (targets,
/// combat, state-based actions, "each creature" selectors, damage) asks here
/// or <see cref="Permanent.IsEffectivelyCreature"/>; a C# <c>is Creature</c>
/// test only means "has the Creature object's fields".
/// </summary>
public static class CreatureNow
{
    /// <summary>True when <paramref name="o"/> is a permanent that is a
    /// creature right now.</summary>
    public static bool Is(object? o) => o is Permanent p && p.IsEffectivelyCreature();

    /// <summary>The permanents among <paramref name="cards"/> that are
    /// creatures right now ("each creature", "creatures you control").</summary>
    public static IEnumerable<Permanent> In(IEnumerable<ICard> cards) =>
        cards.OfType<Permanent>().Where(p => p.IsEffectivelyCreature());
}
