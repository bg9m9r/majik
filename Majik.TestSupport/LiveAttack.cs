using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using AttackerDeclaration = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockerDeclaration = Majik.Core.Players.Agents.BlockerDeclaration;

namespace Majik.TestSupport;

/// <summary>
/// A starting position in combat: the game's combat
/// (<see cref="CombatState"/>, <see cref="Majik.Core.Game.Game.Combat"/>) as
/// <c>CombatFlow</c> leaves it after a declaration, for a test that begins in
/// the middle of one. Nothing is tapped and no event is published.
/// </summary>
public static class LiveAttack
{
    /// <summary>CR 508.1k — <paramref name="attackers"/> are declared
    /// attacking <paramref name="defending"/>, a player or a planeswalker.
    /// Begins the combat; called again in the same combat by the same player,
    /// adds to it.</summary>
    public static CombatState Declare(Player attacking, object defending, params Permanent[] attackers)
    {
        ArgumentNullException.ThrowIfNull(attacking);
        var game = attacking.Game
            ?? throw new InvalidOperationException($"{attacking.Name} is in no game: build one with TestGame.");
        var combat = game.Combat is { } running && running.AttackingPlayerId == attacking.Id
            ? running
            : game.BeginCombat(attacking);
        combat.DeclareAttackers(attackers.Select(a => new AttackerDeclaration(a, defending)));
        return combat;
    }

    /// <summary>CR 509.1g, 509.1h — <paramref name="blocker"/> is declared
    /// blocking <paramref name="attackers"/>, and blockers have been declared:
    /// every other attacking creature is unblocked.</summary>
    public static void Block(Permanent blocker, params Permanent[] attackers) =>
        CombatOf(blocker).DeclareBlockers(attackers.Select(a => new BlockerDeclaration(blocker, a)));

    /// <summary>CR 509.1h — blockers have been declared and none blocks:
    /// every attacking creature of <paramref name="player"/>'s game is
    /// unblocked.</summary>
    public static void NoBlocks(Player player) =>
        (CombatStatus.Of(player) ?? throw new InvalidOperationException("No creature is attacking."))
            .DeclareBlockers(Array.Empty<BlockerDeclaration>());

    /// <summary>CR 511.3 — the combat of <paramref name="player"/>'s game is
    /// over.</summary>
    public static void End(Player player) => player.Game?.EndCombat();

    /// <summary>What <paramref name="creature"/>, put onto the battlefield
    /// attacking (CR 508.4), attacks; null if it is not such an attacker.</summary>
    public static object? DefenderOf(Permanent creature) =>
        CombatStatus.Of(creature) is { } combat && combat.AttackOf(creature) is { Declared: false }
            ? combat.DefenderOf(creature)
            : null;

    private static CombatState CombatOf(Permanent permanent) =>
        CombatStatus.Of(permanent) ?? throw new InvalidOperationException(
            $"No creature is attacking in {permanent.Name}'s game: declare the attack first.");
}
