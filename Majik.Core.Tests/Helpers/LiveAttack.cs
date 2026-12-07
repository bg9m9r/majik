using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;

namespace Majik.Core.Tests.Helpers;

/// <summary>
/// The game's combat (<see cref="CombatMembershipRegistry"/>) as
/// <c>CombatFlow</c> leaves it after attackers are declared, for factory tests
/// of "put onto the battlefield attacking" (#4431).
/// </summary>
public static class LiveAttack
{
    public static void Declare(Player attacking, Player defending, params Permanent[] attackers)
    {
        var combat = CombatMembershipRegistryProvider.Current;
        combat.BeginCombat(attacking, defending, new[] { attacking, defending });
        foreach (var attacker in attackers) combat.RecordAttacker(attacker);
    }

    /// <summary>What <paramref name="creature"/>, put onto the battlefield
    /// attacking, attacks; null if it is not such an attacker.</summary>
    public static object? DefenderOf(Permanent creature) =>
        CombatMembershipRegistryProvider.Current.PutAttacking()
            .SingleOrDefault(a => ReferenceEquals(a.Attacker, creature))
            ?.DefendingPlayerOrPlaneswalker;
}
