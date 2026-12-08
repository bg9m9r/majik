using Majik.Core.Cards;
using Majik.Core.Events;

namespace Majik.Core.Effects;

/// <summary>
/// "Activated abilities of artifacts can't be activated." (Stony Silence, Null
/// Rod, Collector Ouphe) — mana abilities included (CR 605.1a). A use of
/// <see cref="StaticActivationRestriction"/>.
/// </summary>
public sealed class StonySilenceStaticEffect : StaticActivationRestriction
{
    public StonySilenceStaticEffect(Permanent? source, IEventBus? eventBus)
        : base(source, eventBus, IsArtifact, includeManaAbilities: true) { }

    /// <summary>Register while <paramref name="source"/> is on the battlefield; returns the undo.</summary>
    public static Action Register(Permanent source) => Register(source, IsArtifact, includeManaAbilities: true);
}
