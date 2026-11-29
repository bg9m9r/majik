using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>"You choose a [filter] card from it": the resolving controller's
/// agent picks from the revealed hand. No agent, or a pick outside the
/// eligible cards, falls back to the first eligible card.</summary>
internal static class HandChoice
{
    public static async Task<ICard?> ChooseAsync(ResolutionContext ctx, Player handOwner, Func<ICard, bool> eligible)
    {
        var cards = handOwner.Zones.Hand.GetCards().Where(eligible).ToList();
        if (cards.Count == 0) return null;
        if (ctx.Agent is not { } agent) return cards[0];
        var choice = await agent.ChooseFromHandAsync(handOwner, cards, BotIntent.HandHate, ctx.Ct).ConfigureAwait(false);
        return choice != null && cards.Contains(choice) ? choice : cards[0];
    }
}