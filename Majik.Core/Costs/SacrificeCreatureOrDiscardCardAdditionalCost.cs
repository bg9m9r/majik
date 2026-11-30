using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "As an additional cost to cast this spell, sacrifice a creature or
/// discard a card." — Bone Shards (MH2, {B}). Disjunctive additional
/// cost (CR 601.2f) where the caster picks ONE of the two payment
/// modes at announcement time.
///
/// ## v1 picker policy
/// Sibling shape to <see cref="SacrificeACreatureAdditionalCost"/> +
/// <see cref="DiscardACreatureCardAdditionalCost"/>. v1 deterministic
/// preference: <b>sacrifice a creature first</b> when one is available
/// (matches the printed wording's first-mode preference and the
/// canonical Bone Shards play — sacrificing a sticky token or a
/// previously-Snow-Day'd creature is strictly cheaper than discarding
/// a real card; both burn shells and reanimator shells use the sac
/// mode by default). When the caster controls no creature but has a
/// card in hand, the discard mode is used. <see cref="CanPay"/> is
/// the OR of the two modes — payable so long as EITHER mode is.
///
/// After payment <see cref="Sacrificed"/> or <see cref="Discarded"/>
/// (exactly one, never both) holds the chosen card so downstream
/// effects can reference it. Bone Shards' resolve doesn't actually
/// read the sacrificed/discarded card, but exposing the references
/// matches the sibling-cost pattern in case future cards
/// (e.g. functional reprints with "X equals sacrificed creature's
/// power") need them.
///
/// ## Deferred (v1 gaps)
/// - <b>Agent-driven mode choice</b>: v1 picks sac-first when both are
///   payable. Full agent prompt ("would you rather sacrifice a
///   creature or discard a card?") shares a queue with
///   <see cref="DiscardACardCost"/>'s deferred discard-target prompt.
/// - <b>Self-sacrifice loophole</b>: same posture as
///   <see cref="SacrificeACreatureAdditionalCost"/> — the picker does
///   NOT exclude any specific creature; first eligible wins.
/// </summary>
public sealed class SacrificeCreatureOrDiscardCardAdditionalCost : IAdditionalCost, ISacrificeChoiceCost, IChooseCardToDiscardCost
{
    private Permanent? _chosenSacrifice;

    public Creature? Sacrificed { get; private set; }

    /// <summary>The card the player chose to discard (CR 601.2h).</summary>
    public ICard? Target { get; set; }

    public ICard? Discarded { get; private set; }

    public string Description => "sacrifice a creature or discard a card";

    // Which half is paid is not yet the player's choice (#4015): the
    // sacrifice while there is a creature to sacrifice, else the discard. Each
    // half asks which object it uses (CR 601.2h).

    public int SacrificeCount => 1;

    public IReadOnlyList<Permanent> EligiblePermanents(Player player) =>
        player == null ? Array.Empty<Permanent>() : SacrificeChoice.Eligible(player, p => p is Creature);

    public void ChoosePermanents(IReadOnlyList<Permanent> chosen) =>
        _chosenSacrifice = chosen.Count > 0 ? chosen[0] : null;

    public IReadOnlyList<ICard> EligibleDiscards(Player player) =>
        player == null || EligiblePermanents(player).Count > 0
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
            SacrificeCostHelper.Sacrifice(caster, sacPick, null);
            Sacrificed = (Creature)sacPick;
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
}
