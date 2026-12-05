using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Cards.Types;

namespace Majik.Core.Effects;

/// <summary>
/// Damping Matrix: "Activated abilities of artifacts and creatures can't be
/// activated unless they're mana abilities." The one printed exemption of the
/// class (CR 605.1a): mana abilities are left alone. A use of
/// <see cref="StaticActivationRestriction"/>.
/// </summary>
public sealed class DampingMatrixStaticEffect : StaticActivationRestriction
{
    public DampingMatrixStaticEffect(Permanent? source, IEventBus? eventBus)
        : base(source, eventBus, ArtifactOrCreature, includeManaAbilities: false) { }

    /// <summary>Register while <paramref name="source"/> is on the battlefield; returns the undo.</summary>
    public static Action Register(Permanent source) => Register(source, ArtifactOrCreature, includeManaAbilities: false);

    private static bool ArtifactOrCreature(ICard card, Permanent? restrictor) =>
        IsArtifact(card, restrictor) || IsCreature(card, restrictor);
}
