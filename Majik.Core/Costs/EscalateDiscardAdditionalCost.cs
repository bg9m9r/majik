using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.121 — the "Escalate—Discard a card" additional cost paid once per
/// mode chosen beyond the first (Collective Brutality). A discard additional
/// cost (CR 601.2f / CR 701.16) with two refinements over the plain
/// <see cref="DiscardACardAdditionalCost"/>:
///
/// <list type="bullet">
/// <item><b>Excludes the spell being cast.</b> CR 702.121 — a spell can't be
/// discarded to pay its own escalate. CR 601.2a moves a hand cast to the stack
/// before cost payment, so the cast card is normally already off-hand; this
/// filter is retained defensively (and for the rarer non-hand escalate path) so
/// Collective Brutality can never discard itself. <see cref="_excluded"/> is
/// filtered out of the discardable pool.</item>
/// <item><b>Agent-driven pick.</b> When an <see cref="IPlayerAgent"/> is
/// supplied, the caster chooses which card to discard via
/// <see cref="IPlayerAgent.ChooseFromHandAsync"/> (intent
/// <see cref="BotIntent.DiscardCost"/>); otherwise it falls back to the first
/// eligible card (deterministic v1 picker, matching
/// <see cref="DiscardACardAdditionalCost"/>).</item>
/// </list>
///
/// One instance is built per extra mode, so choosing N modes creates (N − 1)
/// of these — each picks (and removes) one card, so the next instance sees a
/// smaller hand. CR 601.2g atomicity (the whole escalate bill is affordable
/// before any single discard) is enforced by the caller
/// (<c>SpellCastFlow.BuildAndPrecheckEscalateCosts</c> via <c>EscalateSpec.CanPayExtraModes</c>).
/// </summary>
public sealed class EscalateDiscardAdditionalCost : CostWithSource, IAdditionalCost, IChooseCardToDiscardCost
{
    private readonly ICard _excluded;

    public EscalateDiscardAdditionalCost(ICard excluded)
    {
        _excluded = excluded ?? throw new ArgumentNullException(nameof(excluded));
    }

    /// <summary>The card the player chose (CR 601.2h); the cast's card
    /// choice never offers one an earlier escalate discard already named.</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public string Description => "discard a card (Escalate)";

    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null
            ? Array.Empty<ICard>()
            : player.Zones.Hand.GetCards().Where(c => !ReferenceEquals(c, _excluded)).ToList();

    public bool CanPay(Player caster)
    {
        if (caster == null) return false;
        return EligibleDiscards(caster).Count > 0;
    }

    public bool Pay(Player caster)
    {
        var pick = ChosenDiscard.DiscardChosen(this, caster);
        if (pick == null) return false;
        Discarded = pick;
        return true;
    }

    void ICost.Pay(Player player)
    {
        if (!Pay(player))
            throw new Majik.Core.Domain.Exceptions.InvalidPlayerActionException($"Cannot pay {Description}.");
    }
}
