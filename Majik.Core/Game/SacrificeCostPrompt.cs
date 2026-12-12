using Majik.Core.Decisions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;

namespace Majik.Core.Game;

/// <summary>
/// CR 601.2h / 602.2b / 701.21a — a cost that sacrifices permanents the player
/// chooses (<see cref="ISacrificeChoiceCost"/>: "Sacrifice a creature",
/// "Sacrifice another creature", "Sacrifice a Food", "Sacrifice two
/// artifacts", a spell's "As an additional cost … sacrifice a creature") is
/// chosen before it is paid. Paying is synchronous and has no agent, so the
/// flow asks first, through the shared choice
/// (<see cref="SacrificeChoice.ChooseForCostAsync"/>, a PickOne or PickN
/// <c>ChoiceCommand</c> with Cancel — no new wire contract), and stamps the
/// pick on the cost.
///
/// <para>Called by every place a cost is paid: an activation's mana step
/// (<c>ActivationManaAbilities</c>), mana abilities activated while paying, and the additional costs of a spell
/// (<see cref="AdditionalCostChooserPrompt"/>). A cancel throws
/// <see cref="CastCancelledException"/> before anything is paid, which backs
/// out of the cast or activation (CR 732.1).</para>
///
/// <para>The same holds for a cost that discards a card the player chooses
/// (<see cref="IChooseCardToDiscardCost"/>: "Discard a card", "Discard a
/// creature card", "Discard a land card"; CR 602.2b, 601.2h): the player
/// chooses among the eligible cards in hand, with Cancel offered, and the
/// pick is stamped on <see cref="IChooseCardToDiscardCost.Target"/>.</para>
/// </summary>
public static class SacrificeCostPrompt
{
    /// <summary>Ask for every sacrifice choice among <paramref name="ability"/>'s costs.</summary>
    public static Task ChooseSacrificesAsync(
        Player actor,
        IActivatedAbility ability,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default) =>
        actor == null || ability == null || agent == null
            ? Task.CompletedTask
            : ChooseForCostsAsync(ability.Costs, actor, ability.Source, AgentDecisions.Of(agent), ctx, ct);

    /// <summary>
    /// CR 601.2h / 602.2b / 118.3 — ask <paramref name="actor"/> for every
    /// choice <paramref name="costs"/> leave open: which permanents a sacrifice
    /// uses (<see cref="ISacrificeChoiceCost"/>), which card a discard uses
    /// (<see cref="IChooseCardToDiscardCost"/>: Yawgmoth, Fauna Shaman,
    /// Seismic Assault, Reality Smasher's "unless its controller discards a
    /// card"), and which other cards a cost uses (<see cref="IChooseCardsCost"/>:
    /// Hostile Desert). The one path for an activation's costs and for a cost
    /// paid while a spell or ability resolves (<c>ResolutionPayment</c>). Two
    /// costs never name the same card. Cancel throws
    /// <see cref="CastCancelledException"/> with nothing paid.
    /// </summary>
    public static async Task ChooseForCostsAsync(
        IEnumerable<ICost> costs,
        Player actor,
        object? source,
        IDecisions decisions,
        GameContext ctx,
        CancellationToken ct = default)
    {
        if (costs == null || actor == null || decisions == null) return;
        var parts = costs.ToArray();
        if (parts.Any(ObjectPayment.ConsumesObjects))
        {
            var total = TotalCost.Of(parts, actor, ManaSpendContext.ForAbilityCost(source as ICard)).WithoutMana();
            await Payment.ChooseObjectPartsAsync(total, PaymentContext.For(actor), source, decisions, ctx, ct).ConfigureAwait(false);
        }
        var taken = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        foreach (var cost in parts.Where(part => !ObjectPayment.ConsumesObjects(part)))
        {
            if (cost is ISacrificeChoiceCost choice)
            {
                var picks = await ChooseAsync(choice, cost.Description, actor, source, decisions, ctx, ct).ConfigureAwait(false);
                foreach (var pick in picks) taken.Add(pick);
            }
            else if (cost is IChooseCardToDiscardCost discard)
                await ChooseDiscardAsync(discard, actor, decisions, ctx, taken, ct).ConfigureAwait(false);
            if (cost is IChooseCardsCost cards)
                await ChooseCardsAsync(cards, actor, decisions, ctx, taken, ct).ConfigureAwait(false);
            // CR 702.122a — which creatures crew; "tap two untapped artifacts".
            if (cost is ITapChoiceCost tap)
                await TapChoice.ChooseForCostAsync(tap, actor, decisions, ctx, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// CR 601.2b / 601.2h — for each "or" cost of a spell being cast
    /// (<see cref="IChooseCostOption"/>), ask which option to pay, before the
    /// total cost is determined (CR 601.2f) and before any permanent or card
    /// is asked for. Only options that can be paid are offered; a single
    /// payable option is taken without asking. Cancel throws
    /// <see cref="CastCancelledException"/> with nothing paid (CR 732.1).
    /// A cost whose option is already chosen is skipped unless
    /// <paramref name="reask"/>. An option is payable only when the whole
    /// total cost with it chosen can be paid now (<paramref name="canAffordTotal"/>,
    /// the same check that decides whether a spell can be cast).
    /// </summary>
    public static async Task ChooseCostOptionsAsync(
        IEnumerable<object>? costs,
        Player actor,
        ICard? spell,
        IPlayerAgent agent,
        GameContext ctx,
        bool reask,
        Func<bool> canAffordTotal,
        CancellationToken ct = default)
    {
        if (costs == null || actor == null || agent == null) return;
        ArgumentNullException.ThrowIfNull(canAffordTotal);
        var choices = costs.OfType<IChooseCostOption>().Distinct(ReferenceEqualityComparer.Instance)
            .Cast<IChooseCostOption>().Where(c => reask || c.ChosenOption is null).ToArray();
        foreach (var option in choices)
        {
            CostWithSource.Bind(option, spell);
            option.ChooseOption(null);
        }
        for (int i = 0; i < choices.Length; i++)
        {
            var option = choices[i];
            var payable = PayableOptions(choices, i, actor, spell, canAffordTotal).ToList();
            if (payable.Count == 0)
                throw new InvalidOperationException($"Cannot cast {spell?.Name}: no payable cost option (CR 601.2b).");
            if (payable.Count == 1)
            {
                option.ChooseOption(payable[0].Index);
                continue;
            }
            var chosen = await AgentDecisions.Of(agent).Ask(DeclarativeChoice.Of(actor, ctx, new ChoiceRequest(
                Kind: ChoiceKind.PickN,
                Description: $"Choose how to pay: {string.Join(" or ", payable.Select(o => o.Label))}",
                Min: 1,
                Max: 1,
                Candidates: payable.Cast<object>().ToList(),
                Intent: BotIntent.CostOption,
                Optional: false)
            {
                Chooser = actor,
                Cancellable = true,
            }), ct).ConfigureAwait(false);
            option.ChooseOption(((CostOption)chosen[0]).Index);
        }
    }

    // CR 601.2b, 601.2f — only price a complete set of choices. Leaving a choice
    // unset could let it default to mana that never joined the locked total.
    internal static IEnumerable<CostOption> PayableOptions(IReadOnlyList<IChooseCostOption> choices,
        int index, Player actor, ICard? spell, Func<bool> canAffordTotal)
    {
        var option = choices[index];
        foreach (var candidate in option.CostOptions)
        {
            if (!option.CanPayOption(actor, spell, candidate.Index)) continue;
            option.ChooseOption(candidate.Index);
            bool payable;
            try
            {
                payable = index + 1 == choices.Count ? canAffordTotal()
                    : PayableOptions(choices, index + 1, actor, spell, canAffordTotal).Any();
            }
            finally { option.ChooseOption(null); }
            if (payable) yield return candidate;
        }
    }


    /// <summary>
    /// Ask <paramref name="actor"/> which card <paramref name="discard"/>
    /// discards and stamp it on <see cref="IChooseCardToDiscardCost.Target"/>,
    /// through the one card-choice path (<see cref="CardChoice"/>). Cards in
    /// <paramref name="taken"/> (already chosen by an earlier cost of the same
    /// spell) are not offered. A cancel throws
    /// <see cref="CastCancelledException"/>: nothing is paid (CR 732.1).
    /// </summary>
    public static async Task ChooseDiscardAsync(
        IChooseCardToDiscardCost discard,
        Player actor,
        IDecisions decisions,
        GameContext ctx,
        ISet<ICard>? taken,
        CancellationToken ct = default)
    {
        discard.Target = null; // a choice from an earlier cast or activation is not this one's
        var eligible = discard.EligibleDiscards(actor).Where(c => taken == null || !taken.Contains(c)).ToList();
        if (eligible.Count == 0) return; // unaffordable, or this cost does not discard: handled upstream.
        // A cost discard of exactly one card; bots answer with
        // DiscardCostPolicy (BotIntent.DiscardCost and the chooser).
        var picks = await CardChoice.ChooseForCostAsync(decisions, ctx, actor, eligible, 1,
                $"Choose a card to discard ({discard.Description})", BotIntent.DiscardCost, ct)
            .ConfigureAwait(false);
        discard.Target = picks[0];
        taken?.Add(discard.Target);
    }

    /// <summary>
    /// Ask <paramref name="actor"/> which cards <paramref name="cost"/> uses
    /// and stamp them with <see cref="IChooseCardsCost.ChooseCards"/>, through
    /// the same card-choice path as a discard. A cancel throws
    /// <see cref="CastCancelledException"/>.
    /// </summary>
    public static async Task ChooseCardsAsync(
        IChooseCardsCost cost,
        Player actor,
        IDecisions decisions,
        GameContext ctx,
        ISet<ICard>? taken,
        CancellationToken ct = default)
    {
        cost.ChooseCards(null);
        var eligible = cost.EligibleCards(actor).Where(c => taken == null || !taken.Contains(c)).ToList();
        if (eligible.Count == 0) return;
        var count = Math.Max(1, cost.CardCount);
        var picks = await CardChoice.ChooseForCostAsync(decisions, ctx, actor, eligible, count,
                $"Choose {count} card{(count == 1 ? "" : "s")} ({cost.Description})", cost.ChoiceIntent, ct)
            .ConfigureAwait(false);
        cost.ChooseCards(picks);
        if (taken != null) foreach (var c in picks) taken.Add(c);
    }

    /// <summary>
    /// Ask <paramref name="actor"/> which permanents <paramref name="cost"/>
    /// sacrifices and stamp them on it. No eligible permanent leaves the cost
    /// alone (the affordability check rejects that case). Permanents in
    /// <paramref name="excluded"/> (a mana ability of the same payment
    /// sacrifices them first, CR 601.2g) are not offered. Returns the chosen.
    /// </summary>
    public static async Task<IReadOnlyList<Permanent>> ChooseAsync(
        ISacrificeChoiceCost cost,
        string costText,
        Player actor,
        object? source,
        IDecisions decisions,
        GameContext ctx,
        CancellationToken ct = default,
        IReadOnlySet<ICard>? excluded = null)
    {
        if (cost.SacrificeCount <= 0) return Array.Empty<Permanent>(); // "sacrifice 0 permanents": nothing to choose
        var all = cost.EligiblePermanents(actor);
        var eligible = all.Where(p => excluded?.Contains(p) != true).ToList();
        var count = cost.SacrificeCount;
        // Refused here, before any mana ability is activated: nothing to undo.
        if (eligible.Count < count && eligible.Count < all.Count)
            throw new InvalidOperationException(
                $"Cannot pay {costText}: the mana abilities chosen sacrifice what it needs (CR 601.2g-h).");
        if (eligible.Count == 0) return Array.Empty<Permanent>();
        var picks = await SacrificeChoice.ChooseForCostAsync(decisions, ctx, actor, eligible, count,
                $"Choose {What(costText, count, eligible)} to sacrifice ({costText})", source, ct)
            .ConfigureAwait(false);
        cost.ChoosePermanents(picks);
        return picks;
    }

    private static readonly System.Text.RegularExpressions.Regex SacrificeWording = new(
        @"^\s*sacrifice\s+((?:an?|another|one|two|three|four|five|six|\d+)\s+[^,:.;]+?)\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>What the prompt asks for, in the cost's own words ("a
    /// creature", "another Goblin", "an artifact"); when the cost text does not
    /// say, the kind every candidate shares (creature, artifact, land), else
    /// "permanent".</summary>
    internal static string What(string costText, int count, IReadOnlyList<Permanent> eligible)
    {
        var m = SacrificeWording.Match(costText ?? "");
        if (m.Success) return m.Groups[1].Value;
        var kind = new CardType?[] { CardType.Creature, CardType.Artifact, CardType.Land, CardType.Enchantment }
            .FirstOrDefault(t => eligible.Count > 0 && eligible.All(p => CurrentTypes.HasType(p, t!.Value)));
        var noun = kind is { } k ? k.ToString().ToLowerInvariant() : "permanent";
        if (count != 1) return $"{count} {noun}s";
        return (noun[0] is 'a' or 'e' ? "an " : "a ") + noun;
    }
}
