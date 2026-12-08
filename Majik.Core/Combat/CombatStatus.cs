using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Combat;

/// <summary>
/// "Is it attacking?", asked of a permanent or of a player's game: the
/// questions card behaviour puts to the game's combat
/// (<see cref="CombatState"/>, <see cref="Majik.Core.Game.Game.Combat"/>),
/// answered "no" and "none" when no creature is attacking and for an object in
/// no game. The game is found through the object asked about, so an effect
/// resolving in a simulated copy reads the copy's combat.
/// </summary>
public static class CombatStatus
{
    /// <summary>The combat of <paramref name="player"/>'s game; null when no
    /// creature is attacking there.</summary>
    public static CombatState? Of(Player? player) => player?.Game?.Combat;

    /// <summary>The combat of the game <paramref name="card"/> is in; null
    /// when no creature is attacking there.</summary>
    public static CombatState? Of(ICard? card) => Of(card?.Controller ?? card?.Owner);

    /// <summary>CR 508.1k, 508.4 — this permanent is an attacking creature.</summary>
    public static bool IsAttacking(this Permanent? permanent) => Of(permanent)?.IsAttacking(permanent) == true;

    /// <summary>CR 509.1g, 509.4 — this permanent is a blocking creature.</summary>
    public static bool IsBlocking(this Permanent? permanent) => Of(permanent)?.IsBlocking(permanent) == true;

    /// <summary>This permanent is attacking or blocking.</summary>
    public static bool IsAttackingOrBlocking(this Permanent? permanent) =>
        Of(permanent)?.IsAttackingOrBlocking(permanent) == true;

    /// <summary>CR 509.1h — this permanent is a blocked creature.</summary>
    public static bool IsBlocked(this Permanent? permanent) => Of(permanent)?.IsBlocked(permanent) == true;

    /// <summary>CR 509.1h — this permanent is an unblocked creature.</summary>
    public static bool IsUnblocked(this Permanent? permanent) => Of(permanent)?.IsUnblocked(permanent) == true;

    /// <summary>CR 506.4 — remove this permanent from combat, for an effect
    /// that says so or a creature that regenerates (CR 701.19c). Nothing
    /// happens when it is not in one.</summary>
    public static void RemoveFromCombat(this Permanent permanent)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        Of(permanent)?.RemoveFromCombat(permanent);
    }

    /// <summary>The attacking creatures in <paramref name="player"/>'s game,
    /// in the order they were declared or arrived; none outside combat.</summary>
    public static IReadOnlyList<Permanent> AttackingCreatures(Player? player) =>
        Of(player)?.AttackingCreatures() ?? Array.Empty<Permanent>();

    /// <summary>The attacking and blocking creatures in
    /// <paramref name="player"/>'s game; none outside combat.</summary>
    public static IReadOnlyList<Permanent> AttackingOrBlocking(Player? player) =>
        Of(player)?.AttackingOrBlocking() ?? Array.Empty<Permanent>();

    /// <summary>
    /// <see cref="AttackingCreatures(Player?)"/> as a source a card's ability
    /// keeps and asks as it resolves (exalted, battle cry, "for each other
    /// attacking Goblin"): the attackers are those of the game the player is
    /// in then, never a list taken when the card was built.
    /// </summary>
    public static Func<IReadOnlyList<Permanent>> AttackingCreaturesOf(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return () => AttackingCreatures(player);
    }
}
