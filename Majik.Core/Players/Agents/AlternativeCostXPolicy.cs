using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Game;
using Majik.Core.Spells;

namespace Majik.Core.Players.Agents;

/// <summary>
/// The one bot policy for the card that defines X in a printed alternative
/// cost ("exile a blue card with mana value X from your hand", CR 107.3b),
/// shared by both bot agents. The spell's own definition says which X does
/// something (<see cref="SpellDefinition.WouldChangeSomething"/>): Disrupting
/// Shoal ("Counter target spell if its mana value is X") only at the mana
/// value of the spell a bot aims at (<see cref="AimedManaValue"/>), Nourishing
/// Shoal ("You gain X life") at any X above 0. The card given up is the one
/// with the greatest such mana value; with none the cast would do nothing
/// (read with <see cref="XFor"/>), and a bot does not make it.
/// </summary>
public static class AlternativeCostXPolicy
{
    /// <summary>The mana value of the opposing spell a bot would aim at, or
    /// null when no opponent's counterable spell is on the stack.</summary>
    public static int? AimedManaValue(GameContext ctx, Player self)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Stack.GetAll().OfType<ISpell>()
            .LastOrDefault(s => !ReferenceEquals(s.Controller, self) && TargetPoolDefaults.IsCounterable(s)) is { } aimed
            ? Majik.Core.Rules.SpellManaValue.Of(aimed.Card)
            : null;
    }

    /// <summary>
    /// The candidates for the card that defines X, the one a bot gives up
    /// first: the cards whose mana value is an X the spell does something
    /// with (<see cref="SpellDefinition.WouldChangeSomething"/>), then the
    /// rest, each group in the order given (greatest mana value first,
    /// <see cref="PrintedAlternativeCost.Eligible"/>).
    /// </summary>
    public static IReadOnlyList<ICard> Order(
        IReadOnlyList<ICard> eligible, SpellDefinition? definition, GameContext ctx, Player self)
    {
        ArgumentNullException.ThrowIfNull(eligible);
        if (definition?.WouldChangeSomething is null) return eligible;
        return eligible
            .OrderBy(c => definition.WouldChange(new SpellEmptinessProbe(ctx, self, Majik.Core.Rules.SpellManaValue.Of(c))) ? 0 : 1)
            .ToList();
    }

    /// <summary>
    /// The X a bot's cast of <paramref name="spell"/> for
    /// <paramref name="cost"/> would have: the mana value of the card it would
    /// give up (the first of <see cref="Order"/>). Null when no part of the
    /// cost defines X, or no card can pay it.
    /// </summary>
    public static int? XFor(
        PrintedAlternativeCost cost, ICard spell, SpellDefinition? definition, GameContext ctx, Player self)
    {
        ArgumentNullException.ThrowIfNull(cost);
        var part = cost.Spec.Parts.ToList().FindIndex(p => p.ManaValueIsX);
        if (part < 0) return null;
        var first = Order(cost.ForNewCast().Eligible(part, spell, self), definition, ctx, self).FirstOrDefault();
        return first is null ? null : Majik.Core.Rules.SpellManaValue.Of(first);
    }
}
