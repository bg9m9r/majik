using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Effects;

/// <summary>
/// CR 305.6 / 305.7 — derives the effective mana abilities for a permanent
/// after the CR 613 layer system has run.
///
/// Two shapes of land subtype change must be distinguished here:
///
///   * REPLACEMENT (CR 305.7) — a Layer 4 effect sets the basic land types
///     (Blood Moon, Spreading Seas, Conversion). The land has the mana
///     abilities of its new types and keeps abilities granted by effects.
///
///   * ADDITIVE (CR 305.7) — a Layer 4 effect grants a basic land
///     subtype IN ADDITION to existing subtypes (Urborg, Yavimaya). The
///     printed abilities stay; the land additionally gains the mana
///     ability for each newly acquired basic land subtype.
///
/// The continuous effects service identifies effects that set basic land types,
/// including ones that set a land to a subtype it already has.
///
/// Non-land permanents and missing-layer-service callers fall through to
/// the printed-abilities path: the layer system here only reshapes the
/// land-mana set. Broader rewiring (Pithing Needle, Cursed Totem,
/// type-changing-to-creature land mana, etc.) is intentionally out of
/// scope.
/// </summary>
public static class EffectiveManaAbilities
{
    /// <summary>
    /// Effective mana abilities for <paramref name="permanent"/>. When
    /// <paramref name="layers"/> is null, returns the printed mana
    /// abilities (the override only fires when the layer system can
    /// actually compute new subtypes). When <paramref name="controller"/>
    /// is null, falls back to the permanent's current controller
    /// (CR 110.2) for synthesizing new basic mana abilities.
    /// </summary>
    public static IReadOnlyList<IManaAbility> For(
        Permanent permanent,
        ContinuousEffectsService? layers,
        Player? controller = null) =>
        For(permanent, layers, controller, allPlayers: null);

    /// <summary>
    /// Layer-aware mana-ability list with optional Damping Sphere awareness.
    /// When <paramref name="allPlayers"/> is supplied and any of those
    /// players controls a Damping Sphere on the battlefield, each returned
    /// ability sourced from a <see cref="Land"/> is wrapped in a
    /// <see cref="DampingSphereCappedManaAbility"/> so any activation
    /// producing two or more mana resolves into a single {C} instead.
    /// Pass null (default) to skip the scan — preserves pre-Damping-Sphere
    /// behaviour for callers that don't have a game-graph handle.
    /// </summary>
    public static IReadOnlyList<IManaAbility> For(
        Permanent permanent,
        ContinuousEffectsService? layers,
        Player? controller,
        IEnumerable<Player>? allPlayers)
    {
        if (permanent == null) throw new ArgumentNullException(nameof(permanent));

        var baseAbilities = ComputeLayered(permanent, layers, controller);
        return DampingSphereCappedManaAbility.WrapIfPresent(baseAbilities, allPlayers);
    }

    private static IReadOnlyList<IManaAbility> ComputeLayered(
        Permanent permanent,
        ContinuousEffectsService? layers,
        Player? controller)
    {
        // No layer service available (e.g. agent has no path to it yet) —
        // null-fallback per the PR's scope. Behaviour matches the
        // pre-Blood-Moon enumeration: just the printed mana abilities.
        if (layers == null)
            return permanent.Abilities.OfType<IManaAbility>().ToList();

        // CR 613.1f — what the permanent has lost, asked of the service its types are read from.
        var loss = layers.LossOf(permanent);

        // Only lands are subject to the CR 305.6 retyping override. And a permanent that has
        // lost all abilities has no mana ability a land type gives either (CR 613.1f, 613.1d).
        if (!CurrentTypes.HasType(permanent, CardType.Land) || loss?.RemovesAll == true)
            return Listed(permanent, loss);

        // The printed side of the comparison: CR 305.6 gives a mana ability
        // for a basic land type the land has now and does not print.
        var printedSubtypes = permanent.Subtypes.ToHashSet();
        var effective = layers.Compute(permanent).Subtypes;

        // CR 305.7 — an effect that sets the land's subtype (Blood Moon,
        // Spreading Seas) removes every ability from its rules text and old
        // types. It keeps granted abilities and has the intrinsic mana ability
        // of each current basic type, including one it already printed.
        if (layers.LosesRulesTextAbilities(permanent))
        {
            var holder = controller ?? permanent.Controller
                ?? throw new InvalidOperationException(
                    $"Cannot synthesize basic mana ability for {permanent.Name}: no controller set.");
            return effective
                .Where(BasicLandManaColors.IsBasicLandSubtype)
                .Select(st => (IManaAbility)BuildBasicMana(permanent, holder, st))
                .Concat(Listed(permanent, loss)) // only granted ones are left
                .ToList();
        }

        // Effective basic-land subtypes the printed card didn't have →
        // they came from a Layer 4 retyping effect (Blood Moon, Spreading
        // Seas, etc.). CR 305.6 says the printed abilities are lost and
        // basic mana abilities are gained instead.
        var newlyAcquiredBasics = effective
            .Where(BasicLandManaColors.IsBasicLandSubtype)
            .Where(st => !printedSubtypes.Contains(st))
            .ToList();

        if (newlyAcquiredBasics.Count == 0)
            return Listed(permanent, loss);

        // CR 305.6 vs 305.7 — additive (Urborg/Yavimaya) keeps printed
        // abilities and adds new basic mana; replacement (Blood Moon /
        // Spreading Seas) drops printed and returns only new basic mana.
        // Detection: if every printed subtype is still in the effective
        // subtype set, the Layer 4 effect was additive. Otherwise a
        // printed subtype was dropped → replacement.
        var isAdditive = printedSubtypes.All(effective.Contains);

        // Synthesized on demand (not stored on the card); the ability's
        // controller is the land's current controller, or an explicitly
        // supplied override.
        var owner = controller ?? permanent.Controller
            ?? throw new InvalidOperationException(
                $"Cannot synthesize basic mana ability for {permanent.Name}: no controller set.");

        var synthesized = newlyAcquiredBasics
            .Select(st => (IManaAbility)BuildBasicMana(permanent, owner, st));

        if (isAdditive)
        {
            // CR 305.7 — printed abilities preserved, basic mana for the
            // newly granted subtype added on top.
            return Listed(permanent, loss)
                .Concat(synthesized)
                .ToList();
        }

        // CR 305.6 — printed abilities lost, basic mana gained per new
        // basic land subtype.
        return synthesized.ToList();
    }

    /// <summary>The mana abilities on <paramref name="permanent"/> that <paramref name="loss"/> leaves.</summary>
    private static List<IManaAbility> Listed(Permanent permanent, AbilityLoss? loss)
    {
        var listed = permanent.Abilities.OfType<IManaAbility>().ToList();
        if (loss is not null)
            listed.RemoveAll(loss.Takes);
        return listed;
    }

    private static ManaAbility BuildBasicMana(Permanent source, Player controller, CardSubtype basic)
    {
        var color = BasicLandManaColors.Map[basic];
        return new ManaAbility(source, controller, ManaCost.Parse(color));
    }
}
