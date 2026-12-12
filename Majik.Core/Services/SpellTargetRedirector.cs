using Majik.Core.Spells;
using Majik.Core.Stack;

namespace Majik.Core.Services;

/// <summary>
/// Changes the single target of a spell still on the stack (CR 115.7a),
/// for effects that specify the replacement object.
/// </summary>
public static class SpellTargetRedirector
{
    /// <summary>
    /// CR 114.6 — change <paramref name="spell"/>'s single chosen target to
    /// <paramref name="newTarget"/>, in place, while it is still on
    /// <paramref name="stack"/>. No-op (returns <c>false</c>) when the spell has
    /// left the stack (CR 608.2b — the redirecting effect's target is no longer
    /// legal) or does not have exactly one chosen target (the redirection shape
    /// only applies to spells that "target only a single" object).
    /// </summary>
    /// <returns><c>true</c> if the target was rewritten; otherwise <c>false</c>.</returns>
    public static bool RedirectSingleTarget(
        Majik.Core.Stack.Stack stack,
        Spell spell,
        object newTarget,
        Game.GameContext? game = null)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(spell);
        ArgumentNullException.ThrowIfNull(newTarget);

        // CR 608.2b — the chosen spell must still be on the stack.
        if (!stack.GetAll().Contains(spell)) return false;

        // The redirection shape ("target spell that targets only a single …")
        // requires exactly one chosen target to rewrite.
        if (spell.ChosenTargets.Count != 1) return false;

        // CR 115.7 — only to a legal target; otherwise the target stays.
        return spell.TryRedirectTarget(0, newTarget, game);
    }
}
