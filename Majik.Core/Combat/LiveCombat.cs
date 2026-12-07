using Majik.Core.Cards;

namespace Majik.Core.Combat;

/// <summary>
/// #4218 — the attacking creatures of the game's current combat (CR 508.1), as
/// recorded by <see cref="CombatFlow"/> in the game's
/// <see cref="CombatMembershipRegistry"/>. An attack trigger (exalted, CR
/// 702.83; battle cry, CR 702.91; mentor, CR 702.134; "whenever … attacks")
/// reads its attackers here as it resolves, never from a source captured when
/// the card was built: the dispatcher builds cards with none.
/// </summary>
public static class LiveCombat
{
    /// <summary>The creatures attacking in the current combat; empty outside combat.</summary>
    public static IReadOnlyList<Permanent> AttackingCreatures() =>
        CombatMembershipRegistryProvider.Current.Attacking().OfType<Permanent>().ToList();
}
