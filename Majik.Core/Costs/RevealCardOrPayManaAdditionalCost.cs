using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2f, 701.16: "As an additional cost to cast this spell, reveal a
/// [subtype] card from your hand or pay [mana]" (Silvergill Adept: a Merfolk
/// card or {3}; Wren's Run Vanquisher: an Elf card or {3}). Revealing is free,
/// so it is used whenever the hand holds such a card (the spell itself is on
/// the stack by then, CR 601.2a); otherwise the mana is paid from the pool.
/// </summary>
public sealed class RevealCardOrPayManaAdditionalCost : IAddsManaToTotalCost, IChooseCardsCost, IChooseCostOption
{
    public RevealCardOrPayManaAdditionalCost(CardSubtype subtype, ManaCost mana)
    {
        Subtype = subtype;
        ManaAmount = mana ?? throw new ArgumentNullException(nameof(mana));
        CostOptions = new[] { new CostOption(0, $"reveal a {Subtype} card"), new CostOption(1, $"pay {ManaAmount.ToBraceString()}", IsMana: true) };
    }

    public CardSubtype Subtype { get; }

    public ManaCost ManaAmount { get; }

    /// <summary>The card revealed, or null when the mana was paid.</summary>
    public ICard? Revealed { get; private set; }

    public bool PaidMana { get; private set; }

    public string Description => $"reveal a {Subtype} card from your hand or pay {ManaAmount}";

    public int CardCount => 1;

    /// <summary>Revealing costs a bot nothing: any eligible card will do.</summary>
    public BotIntent ChoiceIntent => BotIntent.None;

    /// <summary>The card the player chose to reveal (CR 601.2h).</summary>
    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    /// <summary>The cards the reveal may use. (Whether to reveal or pay is not
    /// yet the player's choice: #4015.)</summary>
    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player == null || ChosenOption == 1 ? Array.Empty<ICard>() : player.Zones.Hand.GetCards().Where(c => CurrentTypes.HasSubtype(c, Subtype)).ToList();

    public bool CanPay(Player caster) => CanPayToCast(caster, null);

    public bool CanPayToCast(Player caster, ICard? spell) =>
        // CR 601.2f — without a card to reveal, the mana joins the total cost.
        caster != null;

    public bool Pay(Player caster)
    {
        if (caster == null) return false;
        if (ChosenOption != 1 && RevealCandidate(caster, null) is not null)
        {
            // CR 601.2h — the card the player chose (ChosenCards.Resolve).
            Revealed = Majik.Core.Costs.ChosenCards.Resolve(this, caster)[0];
            return true;
        }
        if (ChosenOption == 0) return false; // the reveal was chosen and cannot be paid
        // CR 601.2f — the mana joined the total cost (ManaAddedToTotal) and
        // is paid with it, from lands as well as the pool.
        PaidMana = true;
        return true;
    }

    private ICard? RevealCandidate(Player caster, ICard? spell) =>
        AdditionalCostHand.Without(caster, spell).FirstOrDefault(c => CurrentTypes.HasSubtype(c, Subtype));

    /// <summary>CR 601.2f — the mana, added to the total cost, when the
    /// other option cannot be paid.</summary>
    public ManaCost? ManaAddedToTotal(Player caster, ICard? spell) =>
        caster == null ? null
        : ChosenOption switch
        {
            1 => ManaAmount,
            0 => null,
            _ => RevealCandidate(caster, spell) is null ? ManaAmount : null,
        };

    /// <summary>CR 601.2b — the two options, in printed order; the player
    /// chooses which is paid, then (for the reveal) which card. A chosen mana
    /// option joins the total cost (CR 601.2f).</summary>
    public IReadOnlyList<CostOption> CostOptions { get; }

    /// <inheritdoc/>
    public int? ChosenOption { get; private set; }

    /// <inheritdoc/>
    public void ChooseOption(int? index) => ChosenOption = index;

    /// <inheritdoc/>
    public bool CanPayOption(Player caster, ICard? spell, int index) =>
        caster != null && (index != 0 || RevealCandidate(caster, spell) is not null);
}
