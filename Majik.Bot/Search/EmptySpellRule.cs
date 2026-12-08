using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Bot.Search;

/// <summary>
/// #4318 / #3899 — the bot's one rule for a spell whose effect would be empty
/// now: Living End with no creature anywhere, a sweeper with nothing to sweep,
/// X damage at X = 0. The spell's own definition says what it acts on
/// (<see cref="SpellDefinition.WouldChangeSomething"/>), the analogue of an
/// activated ability's; this asks it for the X the bot would announce. Read by
/// <see cref="LegalActionEnumerator"/> (every priority cast the heuristic and
/// search agents consider) and by the bot's cascade answer, never by the
/// engine's own legal-action list: a person may cast a spell that does nothing
/// (CR 601.2, 608.2b), only the bot does not propose it.
/// <para>
/// Casting for the cast trigger is legitimate, so a spell is still proposed
/// while its caster controls a creature with prowess (CR 702.108a): the trigger
/// is the point of the cast.
/// </para>
/// </summary>
internal static class EmptySpellRule
{
    /// <summary>
    /// Whether casting <paramref name="card"/> now would do nothing and gain
    /// nothing. <paramref name="free"/>: the cast pays no mana cost (an
    /// alternative or free cast), so X is 0 (CR 107.3b), or
    /// <paramref name="freeX"/> when the alternative cost defines it.
    /// </summary>
    public static bool DoesNothing(GameContext ctx, Player self, ICard card, bool free, int? freeX = null)
    {
        if (ctx.SpellDefinitions?.Invoke(card, self) is not { WouldChangeSomething: not null } definition) return false;
        int? x = definition.HasVariableX
            ? (free || !XCastRule.HasX(card) ? freeX ?? 0 : XCastRule.ChooseX(ctx, self, card))
            : null;
        if (definition.WouldChange(new SpellEmptinessProbe(ctx, self, x))) return false;
        return !HasCastTrigger(self);
    }

    private static bool HasCastTrigger(Player self) =>
        self.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Any(p => CombatAbilities.HasKeyword(p, "Prowess"));
}
