using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, sacrifice an artifact or
/// discard a card." — Demand Answers (Murders at Karlov Manor, {1}{R}).
/// Disjunctive additional cost (CR 601.2f) where the caster picks ONE of
/// the two payment modes at announcement time.
///
/// CR 601.2b / 601.2h — the player chooses which option to pay
/// (<see cref="IChooseCostOption"/>, asked as the spell is cast), then which
/// permanent to sacrifice (<see cref="ISacrificeChoiceCost"/>) or which card
/// to discard (<see cref="IChooseCardToDiscardCost"/>). Only payable options
/// are offered. With no option asked (a test or an engine-made cast) the
/// sacrifice is paid while there is an artifact to sacrifice, else the discard.
/// After payment <c>Sacrificed</c> or <c>Discarded</c> (exactly one) holds
/// the object used.
/// </summary>
public sealed class SacrificeAnArtifactOrDiscardCardAdditionalCost : IAdditionalCost, ISacrificeChoiceCost, IChooseCardToDiscardCost, IChooseCostOption
{
    private Permanent? _chosenSacrifice;

    public Permanent? Sacrificed { get; private set; }

    /// <summary>The card the player chose to discard (CR 601.2h).</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public string Description => "sacrifice an artifact or discard a card";


    public int SacrificeCount => ChosenOption == 1 ? 0 : 1;

    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null || ChosenOption == 1 ? Array.Empty<Permanent>() : SacrificeChoice.Eligible(player, p => CurrentTypes.HasType(p, CardType.Artifact), new(null, IsCost: true));

    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        _chosenSacrifice = chosen.Count > 0 ? chosen[0] : null;

    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null || ChosenOption == 0 || (ChosenOption is null && EligiblePermanents(player).Count > 0)
            ? Array.Empty<ICard>()
            : player.Zones.Hand.GetCards().ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell)
    {
        if (caster == null) return false;
        return EligiblePermanents(caster).Count > 0 || AdditionalCostHand.Without(caster, spell).Any();
    }

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        var eligible = EligiblePermanents(caster);
        if (eligible.Count > 0)
        {
            // CR 400.7 — the choice counts only while it is still eligible.
            var sacPick = _chosenSacrifice is { } c && eligible.Contains(c) ? c : eligible[0];
            SacrificeCostHelper.Sacrifice(caster, sacPick);
            Sacrificed = (Permanent)sacPick;
            return true;
        }

        var discarded = ChosenDiscard.DiscardChosen(this, caster);
        if (discarded == null) return false;
        Discarded = discarded;
        return true;
    }

    void ICost.Pay(Player player)
    {
        if (!Pay(player))
            throw new Majik.Core.Domain.Exceptions.InvalidPlayerActionException($"Cannot pay {Description}.");
    }

    /// <summary>CR 601.2b — the two options, in printed order: the player
    /// chooses which is paid (asked before the permanent or card).</summary>
    public IReadOnlyList<CostOption> CostOptions { get; } =
        new[] { new CostOption(0, "sacrifice an artifact"), new CostOption(1, "discard a card") };

    /// <inheritdoc/>
    public int? ChosenOption { get; private set; }

    /// <inheritdoc/>
    public void ChooseOption(int? index) => ChosenOption = index;

    /// <inheritdoc/>
    public bool CanPayOption(Player caster, ICard? spell, int index) =>
        caster != null && (index == 0
            ? SacrificeChoice.Eligible(caster, p => CurrentTypes.HasType(p, CardType.Artifact), new(null, IsCost: true)).Count > 0
            : AdditionalCostHand.Without(caster, spell).Any());
}
