using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Game;

/// <summary>
/// CR 601.2f / CR 601.2h — when a SPELL carries a chooser-bearing non-mana
/// additional cost (<see cref="IChooseAdditionalCostPayment"/> — a typed
/// sacrifice such as Deadly Dispute's "sacrifice an artifact or creature", or a
/// variable discard such as Nahiri's Wrath's "discard X cards"), the CONTROLLER
/// chooses which object(s) the cost consumes. Because
/// <see cref="IAdditionalCost.Pay"/> is synchronous and carries no agent, the
/// choice can't be made during payment — the cast pipeline prompts for it FIRST
/// and stamps the pick onto the cost so <see cref="IAdditionalCost.Pay"/>
/// consumes exactly the chosen object(s).
///
/// <para>This is the SPELL-cast analogue of <see cref="SacrificeCostPrompt"/>
/// (which handles the activated-ability <see cref="IChoosePermanentToSacrificeCost"/>
/// / <see cref="ISacrificeChoiceCost"/> pair). It is invoked by
/// <see cref="SpellCastFlow"/> at the CR 601.2h payment point — AFTER target
/// choice (CR 601.2c) and immediately before <c>PayAdditionalCosts</c> — so a
/// targeting failure rewinds the cast (CR 731.1) without ever prompting the
/// chooser, and the same declarative <see cref="IPlayerAgent.ChooseAsync"/> sink
/// the portal already renders as a <c>ChoiceCommand</c> is reused (no new wire
/// contract). Without it these costs silently auto-picked (first-eligible
/// permanent / the whole hand) — the live-play bug this prompt fixes.</para>
/// </summary>
public static class AdditionalCostChooserPrompt
{
    /// <summary>
    /// For each <see cref="IChooseAdditionalCostPayment"/> in
    /// <paramref name="mergedAdditional"/>, ask <paramref name="agent"/> which
    /// object(s) the cost consumes (when the cost warrants a prompt — see
    /// <see cref="IChooseAdditionalCostPayment.BuildChoiceRequest"/>) and stamp
    /// the pick via <see cref="IChooseAdditionalCostPayment.ApplyChoice"/>.
    /// A non-chooser additional cost is left untouched.
    /// </summary>
    public static async Task PromptForChoicesAsync(
        IReadOnlyList<IAdditionalCost> mergedAdditional,
        Player caster,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default,
        IReadOnlySet<Majik.Core.Cards.ICard>? usedUp = null,
        IReadOnlySet<Majik.Core.Cards.ICard>? tapped = null)
    {
        if (mergedAdditional == null || caster == null || agent == null) return;

        // Cards already chosen by an earlier cost of this spell (two escalate
        // discards never name the same card).
        var taken = new HashSet<Majik.Core.Cards.ICard>(ReferenceEqualityComparer.Instance);
        // CR 601.2g — what a mana ability of the same payment sacrifices is
        // gone before these costs are paid.
        if (usedUp is not null) taken.UnionWith(usedUp);
        // CR 601.2h — the option chosen of a "pay A or B" cost is asked like any
        // other cost (which permanent, which cards).
        var asked = mergedAdditional.SelectMany(c => c is OneOfAdditionalCost { ChosenCost: { } inner }
            ? new[] { c, inner } : new[] { c });
        foreach (var cost in asked)
        {
            // CR 601.2h — "As an additional cost to cast this spell, sacrifice
            // a [kind]": the shared sacrifice choice, with Cancel.
            if (cost is IObjectSelectionCost selected)
            {
                var picks = await selected.Selection.ChooseAsync(caster, Majik.Core.Decisions.AgentDecisions.Of(agent),
                    ctx, cost.Description, taken.Contains, ct).ConfigureAwait(false);
                foreach (var pick in picks) taken.Add(pick);
                continue;
            }
            if (cost is ISacrificeChoiceCost sacrifice and not IChooseAdditionalCostPayment)
                await SacrificeCostPrompt.ChooseAsync(sacrifice, cost.Description, caster, null, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, ct, usedUp)
                    .ConfigureAwait(false);
            // CR 601.2h — "discard a card" (and the discard half of an "or"
            // cost): the same card choice an activation's discard uses.
            if (cost is IChooseCardToDiscardCost discard)
                await SacrificeCostPrompt.ChooseDiscardAsync(discard, caster, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, taken, ct)
                    .ConfigureAwait(false);
            // CR 601.2h — "exile six cards from your graveyard" and the like.
            if (cost is IChooseCardsCost cards)
                await SacrificeCostPrompt.ChooseCardsAsync(cards, caster, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, taken, ct)
                    .ConfigureAwait(false);
            // CR 601.2h — "tap three untapped white creatures you control".
            if (cost is ITapChoiceCost tap)
                await Majik.Core.Primitives.TapChoice.ChooseForCostAsync(tap, caster, Majik.Core.Decisions.AgentDecisions.Of(agent), ctx, ct, tapped)
                    .ConfigureAwait(false);
            if (cost is not IChooseAdditionalCostPayment chooser) continue;

            var request = chooser.BuildChoiceRequest(caster);
            if (request == null) continue; // no prompt (forced / pre-supplied).

            var chosen = await Majik.Core.Decisions.AgentDecisions.Of(agent)
                .Ask(Majik.Core.Decisions.DeclarativeChoice.Of(caster, ctx, request), ct).ConfigureAwait(false);
            chooser.ApplyChoice(chosen);
        }
    }
}
