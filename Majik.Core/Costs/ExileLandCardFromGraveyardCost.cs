using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// "Exile a land card from your graveyard." — the non-mana component of an
/// activated ability's cost (CR 602.1 / 118.4 — a cost may include non-mana
/// actions; CR 406.3 — exiling a card from the graveyard).
///
/// First consumer: Hostile Desert (Hour of Devastation) —
///   "{2}, Exile a land card from your graveyard: This land becomes a 3/4
///    Elemental creature until end of turn. It's still a land."
///
/// Implements <see cref="ICost"/> so it slots directly into an
/// <see cref="Majik.Core.Abilities.ActivatedAbility"/> cost list alongside a
/// <see cref="ManaCost"/>/<c>ManaCostCost</c> (mirrors the
/// <see cref="SacrificeSelfCost"/> / <see cref="DiscardSelfCost"/> shape, but
/// the pick comes from the activating player's graveyard rather than a fixed
/// self-permanent).
///
/// v1 picks the first land card in the activating player's graveyard
/// deterministically (no agent prompt yet — same posture as
/// <see cref="ExileCardsFromGraveyardAdditionalCost"/>). <see cref="Exiled"/>
/// captures the card moved so downstream effects can read it; Hostile Desert
/// doesn't reference the exiled card, but the hook parallels the additional-cost
/// sibling.
/// </summary>
public sealed class ExileLandCardFromGraveyardCost : ICost, IChooseCardsCost
{
    private ICard? _exiled;

    public ICard? Exiled => _exiled;

    public string Description => "exile a land card from your graveyard";

    public int CardCount => 1;

    public BotIntent ChoiceIntent => BotIntent.GraveyardExileCost;

    /// <summary>The land card the player chose (CR 602.2b).</summary>
    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player == null
            ? Array.Empty<ICard>()
            : GraveyardExileCostPolicy.LeastValuableFirst(
                player.Zones.Graveyard.GetCards().Where(c => CurrentTypes.HasType(c, CardType.Land)));

    public bool CanPay(Player player)
    {
        if (player == null) return false;
        return EligibleCards(player).Count > 0;
    }

    public void Pay(Player player)
    {
        if (player == null) throw new ArgumentNullException(nameof(player));

        // CR 602.2b — the land card the player chose (ChosenCards.Resolve
        // refuses when none was chosen among two or more).
        var pick = Majik.Core.Costs.ChosenCards.Resolve(this, player)[0];

        player.Zones.Graveyard.RemoveCard(pick);
        player.Zones.Exile.AddCard(pick); // Zone.AddCard calls card.SetZone
        _exiled = pick;
    }
}
