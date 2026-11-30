using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Game;

/// <summary>
/// CR 700.6 / 701.16-17 — when an activated ability carries a
/// <see cref="IChooseCreatureToSacrificeCost"/> ("Sacrifice another creature" /
/// "Sacrifice a creature" as a COST, e.g. Yawgmoth, Thran Physician / Goblin
/// Bombardment) OR a typed <see cref="IChoosePermanentToSacrificeCost"/>
/// ("Sacrifice a Desert" — Ramunap Ruins / Scavenger Grounds, "Sacrifice a
/// token"), the CONTROLLER chooses which permanent to sacrifice. Because
/// <see cref="ICost.Pay"/> is synchronous and has no agent, the choice can't be
/// made during payment — the activation dispatch must prompt for it FIRST and
/// stamp the chosen permanent onto the cost so <see cref="ICost.Pay"/>
/// sacrifices the right one.
///
/// <para>The same holds for a cost that discards a card the player chooses
/// (<see cref="IChooseCardToDiscardCost"/>: "Discard a card", "Discard a
/// creature card", "Discard a land card"; CR 602.2b, 601.2h): the player
/// chooses among the eligible cards in hand, with Cancel offered, and the
/// pick is stamped on <see cref="IChooseCardToDiscardCost.Target"/>.</para>
///
/// <para>This shared helper is called by every activation-dispatch path
/// (<c>GameFacade.DispatchActivate</c> and <c>TurnDriver.DispatchActivate</c>)
/// before <c>AbilityActivator.ActivateAbility</c> pays the costs. It reuses the
/// existing <see cref="IPlayerAgent.ChooseAsync"/> PickOne prompt (rendered by
/// the portal as a <c>ChoiceCommand</c>) — no new wire contract. Without it the
/// cost auto-picked the first eligible permanent with no prompt: the live-play
/// bug.</para>
/// </summary>
public static class SacrificeCostPrompt
{
    /// <summary>
    /// For each <see cref="IChooseCreatureToSacrificeCost"/> on
    /// <paramref name="ability"/>, prompt <paramref name="agent"/> to choose
    /// which of <paramref name="actor"/>'s creatures to sacrifice and stamp the
    /// pick onto the cost. A "Sacrifice a creature" cost is mandatory once the
    /// ability is being activated (CR 602.2 — the player chose to activate), so
    /// the prompt is non-optional: the first candidate is used if the agent
    /// declines. No eligible creature leaves the choice null (the affordability
    /// gate already rejected that case upstream).
    /// </summary>
    public static async Task ChooseSacrificesAsync(
        Player actor,
        IActivatedAbility ability,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default)
    {
        if (actor == null || ability == null || agent == null) return;

        foreach (var cost in ability.Costs)
        {
            switch (cost)
            {
                case IChooseCreatureToSacrificeCost creatureSac:
                    await PromptCreatureSacAsync(actor, creatureSac, ability.Source, agent, ctx, ct)
                        .ConfigureAwait(false);
                    break;
                // Typed NON-creature sacrifice ("Sacrifice a Desert" / "Sacrifice
                // a token"). A cost implementing BOTH (none today) is handled by
                // the creature branch above and skipped here.
                case IChoosePermanentToSacrificeCost permanentSac:
                    await PromptPermanentSacAsync(actor, permanentSac, ability.Source, agent, ctx, ct)
                        .ConfigureAwait(false);
                    break;
                // CR 602.2b, 601.2h — a discard of a card the player chooses
                // ("Discard a card": Yawgmoth, Hazoret; "Discard a creature
                // card": Fauna Shaman, Lotleth Troll; "Discard a land card":
                // Seismic Assault), asked among the eligible cards only.
                case IChooseCardToDiscardCost discard:
                    await PromptDiscardAsync(actor, discard, agent, ctx, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    private static async Task PromptCreatureSacAsync(
        Player actor,
        IChooseCreatureToSacrificeCost sacCost,
        object source,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct)
    {
        var eligible = LeastValuableFirst(sacCost.EligibleSacrifices(actor), source);
        if (eligible.Count == 0) return; // unaffordable — handled upstream.

        if (eligible.Count == 1)
        {
            // Only one legal choice — no need to prompt.
            sacCost.ChooseSacrifice(eligible[0]);
            return;
        }

        var req = new ChoiceRequest(
            Kind: ChoiceKind.PickOne,
            Description: $"Choose a creature to sacrifice ({sacCost.Description})",
            Min: 1,
            Max: 1,
            Candidates: eligible.Cast<object>().ToList(),
            Intent: BotIntent.None,
            Optional: false);

        var chosen = await agent.ChooseAsync(ctx, req, ct).ConfigureAwait(false);
        var pick = chosen.OfType<Permanent>().FirstOrDefault() ?? eligible[0];
        sacCost.ChooseSacrifice(pick);
    }

    private static async Task PromptPermanentSacAsync(
        Player actor,
        IChoosePermanentToSacrificeCost sacCost,
        object source,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct)
    {
        var eligible = LeastValuableFirst(sacCost.EligiblePermanents(actor), source);
        if (eligible.Count == 0) return; // unaffordable — handled upstream.

        if (eligible.Count == 1)
        {
            // Only one legal choice — no need to prompt.
            sacCost.ChoosePermanent(eligible[0]);
            return;
        }

        var req = new ChoiceRequest(
            Kind: ChoiceKind.PickOne,
            Description: $"Choose a permanent to sacrifice ({sacCost.Description})",
            Min: 1,
            Max: 1,
            Candidates: eligible.Cast<object>().ToList(),
            Intent: BotIntent.None,
            Optional: false);

        var chosen = await agent.ChooseAsync(ctx, req, ct).ConfigureAwait(false);
        var pick = chosen.OfType<Permanent>().FirstOrDefault() ?? eligible[0];
        sacCost.ChoosePermanent(pick);
    }

    private static async Task PromptDiscardAsync(
        Player actor,
        IChooseCardToDiscardCost discard,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct)
    {
        var hand = discard.EligibleDiscards(actor).ToList();
        discard.Target = null; // a choice from an earlier activation is not this one's
        if (hand.Count == 0) return; // unaffordable — handled upstream.
        if (hand.Count == 1)
        {
            discard.Target = hand[0];
            return;
        }

        // A cost discard of exactly one card; bots answer with
        // DiscardCostPolicy (BotIntent.DiscardCost and the chooser).
        var req = new ChoiceRequest(
            Kind: ChoiceKind.PickN,
            Description: $"Choose a card to discard ({discard.Description})",
            Min: 1,
            Max: 1,
            Candidates: hand.Cast<object>().ToList(),
            Intent: BotIntent.DiscardCost,
            Optional: false)
        {
            Chooser = actor,
            // CR 732.1 — nothing is paid yet, so the player may back out
            // (Insolent Neonate, Psychic Frog: no mana step to cancel at).
            Cancellable = true,
        };

        // A cancel (CastCancelledException) propagates: the dispatcher treats
        // the activation as never made.
        var chosen = await agent.ChooseAsync(ctx, req, ct).ConfigureAwait(false);
        var picks = chosen.OfType<ICard>().ToList();
        // An empty or invalid answer is not a choice: no card is substituted;
        // the activation is reversed before anything is paid (CR 732.1).
        // (A person's prompt already refuses such an answer at Submit.)
        if (picks.Count != 1 || !hand.Contains(picks[0]))
            throw new CastCancelledException();
        discard.Target = picks[0];
    }

    /// <summary>
    /// Candidate order for the prompt: noncreatures before creatures, then
    /// tokens, then cheapest mana value first, and the ability's own source
    /// last. Display order only for a person; a
    /// bot (HeuristicBotAgent picks the first candidate) therefore sacrifices
    /// the least valuable permanent, and its source only when nothing else
    /// is eligible.
    /// </summary>
    private static List<T> LeastValuableFirst<T>(IReadOnlyList<T> eligible, object source) where T : Permanent =>
        SacrificeTradePolicy.LeastValuableFirst(eligible, source);
}
