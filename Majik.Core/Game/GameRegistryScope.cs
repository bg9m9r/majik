using Majik.Core.Combat;

namespace Majik.Core.Game;

/// <summary>
/// Installs a fresh store for every per-game registry, for tests that build
/// effects and cards with no <see cref="Game"/>. A game never uses it: its
/// stores are its own (<see cref="GameServices.Registries"/>) and are installed
/// by <see cref="Game.EnterScope"/>. Removed with the fallback stores
/// (Majik-Gaming-LLC/majik#4519).
/// </summary>
public static class GameRegistryScope
{
    /// <summary>
    /// Push a fresh store for every per-game registry. Dispose the returned
    /// handle (typically via <c>using</c>) to restore the previous stores.
    /// </summary>
    public static IDisposable PushForGame() => PushForGame(null);

    /// <summary>As <see cref="PushForGame()"/>, installing
    /// <paramref name="attackRestrictions"/> as the ambient attack-restriction
    /// registry when given.</summary>
    public static IDisposable PushForGame(AttackRestrictionRegistry? attackRestrictions) =>
        new GameRegistries(attackRestrictions ?? new AttackRestrictionRegistry()).Install();
}
