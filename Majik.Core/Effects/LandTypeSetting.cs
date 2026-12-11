using Majik.Core.Targeting;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Effects;

/// <summary>
/// CR 305.7 — "an effect sets a land's subtype to one or more of the basic
/// land types": the land loses all abilities generated from its rules text
/// and its old land types, and has the intrinsic mana ability of each new
/// basic land type (CR 305.6). Blood Moon, Magus of the Moon and Harbinger of
/// the Seas share this one implementation.
///
/// <see cref="Apply"/> registers the layer-4 <see cref="TypeEffects.SetLandTypes"/>
/// effect and returns its undo. The land's ability list leaves out what it lost
/// (<see cref="Cards.Card.Abilities"/>), so nothing else has to be told, and
/// <see cref="EffectiveManaAbilities"/> adds the new basic mana abilities.
/// Undoing it gives every ability back.
/// </summary>
public static class LandTypeSetting
{
    public static Action Apply(
        Permanent source,
        ContinuousEffectsService effects,
        ObjectFilter scope,
        IReadOnlySet<CardSubtype> newSubtypes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(newSubtypes);

        var retype = TypeEffects.SetLandTypes(source, Selector.Permanents(scope), newSubtypes);
        effects.Register(retype);
        return () => effects.Unregister(retype);
    }
}
