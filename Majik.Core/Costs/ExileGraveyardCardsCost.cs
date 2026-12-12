using Majik.Core.Zones;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Costs;

/// <summary>
/// CR 602.2b / 118.3 — an activated ability's cost "Exile N [kind] cards from
/// your graveyard" (Psychic Frog's three cards, Grim Lavamancer's two cards,
/// Scrapheap Scrounger's "another creature card"). It is a cost: it is paid
/// while the ability is activated, never as part of the effect, and the
/// ability cannot be activated without enough eligible cards (CR 602.2b,
/// 601.2h). The player chooses which cards (<see cref="IChooseCardsCost"/>,
/// asked by the activation through the one card choice); payment exiles
/// exactly those (<see cref="ChosenCards.Resolve"/>).
/// </summary>
public sealed class ExileGraveyardCardsCost : ICost, IChooseCardsCost
{
    private readonly Func<ICard, bool> _eligible;
    private readonly ICard? _another;
    private readonly List<ICard> _exiled = new();

    /// <param name="count">How many cards the cost exiles.</param>
    /// <param name="noun">The printed words for the cards ("three cards",
    /// "another creature card"), used in the prompt.</param>
    /// <param name="eligible">Which graveyard cards qualify; null for any card.</param>
    /// <param name="another">"another": the ability's own card, which never pays
    /// for itself.</param>
    public ExileGraveyardCardsCost(int count, string noun, Func<ICard, bool>? eligible = null, ICard? another = null)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        CardCount = count;
        _eligible = eligible ?? (_ => true);
        _another = another;
        Description = $"exile {noun} from your graveyard";
    }

    public string Description { get; }

    public int CardCount { get; }

    public BotIntent ChoiceIntent => BotIntent.GraveyardExileCost;

    /// <summary>The cards exiled by the last payment.</summary>
    public IReadOnlyList<ICard> Exiled => _exiled;

    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player == null
            ? Array.Empty<ICard>()
            : GraveyardExileCostPolicy.LeastValuableFirst(
                player.Zones.Graveyard.GetCards().Where(c => !ReferenceEquals(c, _another) && _eligible(c)));

    public bool CanPay(Player player) => player != null && EligibleCards(player).Count >= CardCount;

    public void Pay(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        // CR 602.2b — exactly the cards the player chose; refused when none
        // were chosen among more than the cost needs.
        var picks = Majik.Core.Costs.ChosenCards.Resolve(this, player).ToList();
        ChosenCards = null;
        _exiled.Clear();
        var selected = picks.ToArray();
        Majik.Core.Services.ZoneService.MoveNonbattlefieldCards(selected, ZoneType.Exile);
        _exiled.AddRange(selected.Where(paymentCard => paymentCard.Zone == ZoneType.Exile));
    }
}
