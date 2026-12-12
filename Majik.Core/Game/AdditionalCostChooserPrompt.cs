using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game;

/// <summary>CR 601.2h — choose additional cost payments against the objects still available.</summary>
public static class AdditionalCostChooserPrompt
{
    public static async Task PromptForChoicesAsync(
        IReadOnlyList<IAdditionalCost> mergedAdditional, Player caster, IPlayerAgent agent, GameContext ctx,
        CancellationToken ct = default, IReadOnlySet<ICard>? usedUp = null, IReadOnlySet<ICard>? tapped = null)
    {
        if (mergedAdditional == null || caster == null || agent == null) return;
        var decisions = AgentDecisions.Of(agent);
        var spend = ManaSpendContext.None.Taking(usedUp).Withholding(tapped).Reserving(mergedAdditional, caster);
        await Payment.ChooseObjectPartsAsync(TotalCost.OfMana(ManaCost.Zero, spend), PaymentContext.For(caster),
            null, decisions, ctx, ct).ConfigureAwait(false);
        await ChooseNonconsumingAsync(mergedAdditional, caster, decisions, ctx, ct).ConfigureAwait(false);
    }

    internal static async Task ChooseNonconsumingAsync(IReadOnlyList<IAdditionalCost> costs, Player caster,
        IDecisions decisions, GameContext game, CancellationToken ct)
    {
        foreach (var component in costs)
        {
            var cost = component is OneOfAdditionalCost { ChosenCost: { } chosen } ? chosen : component;
            if (cost is IChooseCardsCost cards && !ObjectPayment.ConsumesObjects(cost))
                await SacrificeCostPrompt.ChooseCardsAsync(cards, caster, decisions, game, null, ct).ConfigureAwait(false);
        }
    }
}
