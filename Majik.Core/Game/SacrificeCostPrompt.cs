using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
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
/// <para>Called by every place a cost is paid: activation dispatch
/// (<c>GameFacade.DispatchActivate</c>, <c>TurnDriver.DispatchActivate</c>),
/// mana abilities activated while paying, and the additional costs of a spell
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
            if (cost is ISacrificeChoiceCost choice)
                await ChooseAsync(choice, cost.Description, actor, ability.Source, agent, ctx, ct).ConfigureAwait(false);
            // CR 602.2b, 601.2h — a discard of a card the player chooses
            // ("Discard a card": Yawgmoth, Hazoret; "Discard a creature
            // card": Fauna Shaman, Lotleth Troll; "Discard a land card":
            // Seismic Assault), asked among the eligible cards only.
            else if (cost is IChooseCardToDiscardCost discard)
                await PromptDiscardAsync(actor, discard, agent, ctx, ct).ConfigureAwait(false);
        }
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
    /// Ask <paramref name="actor"/> which permanents <paramref name="cost"/>
    /// sacrifices and stamp them on it. No eligible permanent leaves the cost
    /// alone (the affordability check rejects that case).
    /// </summary>
    public static async Task ChooseAsync(
        ISacrificeChoiceCost cost,
        string costText,
        Player actor,
        object? source,
        IPlayerAgent agent,
        GameContext ctx,
        CancellationToken ct = default)
    {
        var eligible = cost.EligiblePermanents(actor);
        if (eligible.Count == 0) return;
        var count = Math.Max(1, cost.SacrificeCount);
        var picks = await SacrificeChoice.ChooseForCostAsync(agent, ctx, eligible, count,
                $"Choose {What(costText, count, eligible)} to sacrifice ({costText})", source, ct)
            .ConfigureAwait(false);
        cost.ChoosePermanents(picks ?? throw new CastCancelledException());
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
            .FirstOrDefault(t => eligible.Count > 0 && eligible.All(p => p.HasType(t!.Value)));
        var noun = kind is { } k ? k.ToString().ToLowerInvariant() : "permanent";
        if (count != 1) return $"{count} {noun}s";
        return (noun[0] is 'a' or 'e' ? "an " : "a ") + noun;
    }
}
