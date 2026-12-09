using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;

namespace Majik.Core.Game;

/// <summary>
/// CR 601.2b / 601.2h — the one place a cast asks which objects a printed
/// alternative cost (<see cref="PrintedAlternativeCost"/>) takes: the cards
/// exiled or discarded from the hand, the permanents returned or sacrificed.
/// Asked before X is read (CR 107.3b: a Shoal's exiled card defines X) and
/// before anything is paid, through the shared cost prompts
/// (<see cref="CardChoice.ChooseForCostAsync"/>,
/// <see cref="SacrificeChoice.ChooseForCostAsync"/>), so a person may Cancel
/// (CR 732.1) and a bot answers the same prompts.
/// </summary>
public static class AlternativeCostChoice
{
    /// <summary>
    /// Ask <paramref name="caster"/> for the objects of every part of
    /// <paramref name="alternative"/> and stamp them on it. Any other cost is
    /// left alone. <paramref name="reask"/> false keeps choices already made
    /// (the dispatcher asked); true asks afresh.
    /// </summary>
    /// <exception cref="CastCancelledException">The player cancelled: the cast
    /// is backed out.</exception>
    public static async Task ChooseAsync(
        IAlternativeCost? alternative, Player caster, ICard spell, IPlayerAgent agent, GameContext ctx,
        bool reask, CancellationToken ct = default)
    {
        if (alternative is not PrintedAlternativeCost cost) return;
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(spell);
        ArgumentNullException.ThrowIfNull(agent);
        if (reask) cost.ClearChoices();
        foreach (var index in cost.ChoiceOrder(spell, caster))
        {
            if (cost.ChosenFor(index) is not null) continue;
            var part = cost.Spec.Parts[index];
            var eligible = cost.Eligible(index, spell, caster);
            if (eligible.Count < part.Count)
            {
                throw new InvalidOperationException(
                    $"Cannot cast {spell.Name}: {cost.Description} can't be paid (CR 601.2h).");
            }
            var prompt = $"Choose what to {Verb(part.Action)} ({part.Words}) to cast {spell.Name}";
            // The candidates are in the order a bot gives them up, and a bot
            // takes the first of them: no discard intent, whose policy would
            // reorder them. The card that defines X is ordered by what X is
            // for (AlternativeCostXPolicy).
            if (part.ManaValueIsX)
            {
                eligible = AlternativeCostXPolicy.Order(eligible, ctx.SpellDefinitions?.Invoke(spell, caster), ctx, caster);
            }
            IReadOnlyList<ICard> picks = part.FromHand
                ? await CardChoice.ChooseForCostAsync(Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, caster, eligible, part.Count, prompt,
                    BotIntent.None, ct).ConfigureAwait(false)
                : await SacrificeChoice.ChooseForCostAsync(Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, caster, eligible.Cast<Permanent>().ToList(), part.Count,
                    prompt, spell, ct).ConfigureAwait(false);
            cost.Choose(index, picks);
        }
    }

    private static string Verb(AlternativeCostAction action) => action switch
    {
        AlternativeCostAction.ExileFromHand => "exile",
        AlternativeCostAction.Discard => "discard",
        AlternativeCostAction.ReturnToHand => "return",
        _ => "sacrifice",
    };
}
