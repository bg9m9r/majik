using Majik.Core.Cards;
using Majik.Core.Events;

namespace Majik.Core.Effects;

/// <summary>
/// Cursed Totem: "Activated abilities of creatures can't be activated." Both
/// players' creatures, mana abilities included (CR 605.1a, 602.5). A use of
/// <see cref="StaticActivationRestriction"/>.
/// </summary>
public sealed class CursedTotemStaticEffect : StaticActivationRestriction
{
    public CursedTotemStaticEffect(Permanent? source, IEventBus? eventBus)
        : base(source, eventBus, IsCreature, includeManaAbilities: true) { }

    /// <summary>Register while <paramref name="source"/> is on the battlefield; returns the undo.</summary>
    public static Action Register(Permanent source) => Register(source, IsCreature, includeManaAbilities: true);
}
