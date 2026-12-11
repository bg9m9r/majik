using Majik.Core.Abilities;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1f, 305.7, 708.2 — what a permanent has lost: every ability it has but the ones kept (the ones
/// given by later effects, and a face-down permanent's own).
/// </summary>
internal sealed class AbilityLoss(bool removesAll, HashSet<IAbility>? kept)
{
    /// <summary>A "loses all abilities" applies. It takes the mana ability a basic land type gives too: a
    /// land has that from layer 4 (CR 305.6), and abilities are removed in layer 6.</summary>
    internal bool RemovesAll => removesAll;

    internal bool Takes(IAbility ability) => kept?.Contains(ability) != true;
}
