using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Cards.Types;
using Majik.Core.Rules;

namespace Majik.Core.Effects;

/// <summary>
/// CR 305.7 — "an effect sets a land's subtype to one or more of the basic
/// land types": the land loses all abilities generated from its rules text
/// and its old land types, and has the intrinsic mana ability of each new
/// basic land type (CR 305.6). Blood Moon, Magus of the Moon and Harbinger of
/// the Seas share this one implementation.
///
/// <see cref="Apply"/> makes the whole effect and returns its undo:
/// <list type="bullet">
/// <item>the layer-4 <see cref="SetSubtypesEffect"/> over every land subtype;
/// <see cref="ContinuousEffectsService.LosesRulesTextAbilities"/> reads it and
/// <see cref="EffectiveManaAbilities"/> then lists only the basic mana
/// abilities ({T}: Add {R} under Blood Moon, even for Steam Vents, which
/// printed Mountain);</item>
/// <item>a restriction on activating any other activated ability of such a
/// land (Mutavault cannot become a creature), consulted by
/// <see cref="ActionValidator"/> for the offer and the activation;</item>
/// <item>when the game's <see cref="TriggerManager"/> is given, a suppression
/// of such a land's triggered abilities (Bojuka Bog entering under Blood Moon
/// exiles nothing).</item>
/// </list>
/// Undoing it gives every ability back.
/// </summary>
public static class LandTypeSetting
{
    public static Action Apply(
        Permanent source,
        ContinuousEffectsService effects,
        Func<Permanent, bool> scope,
        IReadOnlySet<CardSubtype> newSubtypes,
        TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(newSubtypes);

        var retype = new SetSubtypesEffect(source, scope: p => scope(p), category: LandSubtypes.All, newSubtypes: newSubtypes);
        effects.Register(retype);

        // The restriction registry is per game but ambient; a land of another
        // game (or a fallback store shared by tests) is never this effect's.
        bool InThisGame(Permanent land) =>
            effects.PlayersProvider?.Invoke() is not { } players
            || players.Any(p => ReferenceEquals(p, land.Controller ?? land.Owner));

        bool Loses(object? abilitySource) =>
            abilitySource is Permanent land && CurrentTypes.HasType(land, CardType.Land) && InThisGame(land) && effects.LosesRulesTextAbilities(land);

        var token = new object();
        ActivatedAbilityRestrictions.AddPredicateRestriction(token, a => a is not IManaAbility && Loses(a.Source));
        triggers?.AddSourceSuppression(token, Loses);

        return () =>
        {
            triggers?.RemoveSourceSuppression(token);
            ActivatedAbilityRestrictions.RemovePredicateRestriction(token);
            effects.Unregister(retype);
        };
    }
}
