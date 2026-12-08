namespace Majik.Core.Combat;

/// <summary>
/// The stage of a legacy <see cref="Combat"/> instance (the unused
/// <see cref="CombatManager"/> model, #4192). Not the game's combat: that is
/// <see cref="CombatState"/>.
/// </summary>
public enum LegacyCombatStage
{
    /// <summary>
    /// Combat has started, waiting for attacker declaration.
    /// </summary>
    DeclaringAttackers,

    /// <summary>
    /// Attackers declared, waiting for blocker declaration.
    /// </summary>
    DeclaringBlockers,

    /// <summary>
    /// Blockers declared, assigning damage.
    /// </summary>
    AssigningDamage,

    /// <summary>
    /// Damage assigned, resolving damage.
    /// </summary>
    ResolvingDamage,

    /// <summary>
    /// Combat has ended.
    /// </summary>
    Resolved
}
