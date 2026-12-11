using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Costs;

/// <summary>CR 702.169a — a caster who announced bargain sacrifices an artifact,
/// enchantment, or token as part of the spell's total cost.</summary>
public sealed class BargainAdditionalCost : IAdditionalCost, IRemovesPermanentCost, IObjectSelectionCost
{
    private readonly ICard _card;
    private readonly ObjectCostSelection _selection;
    private ImmutableArray<PaidObject> _paid;

    public BargainAdditionalCost(ICard card)
    {
        _card = card ?? throw new ArgumentNullException(nameof(card));
        _selection = new(ObjectCostAction.Sacrifice,
            ObjectFilter.Is(CardType.Artifact) | ObjectFilter.Is(CardType.Enchantment) | ObjectFilter.Token,
            1, card);
    }

    public string Description => "sacrifice an artifact, enchantment, or token (Bargain)";
    public Permanent? Sacrificed { get; private set; }
    ObjectCostSelection IObjectSelectionCost.Selection => _selection;
    ImmutableArray<PaidObject> IObjectSelectionCost.PaidObjects => _paid;

    public bool CanPay(Player caster) => _selection.CanPay(caster);

    public bool Pay(Player caster)
    {
        if (!CanPay(caster)) return false;
        var (picks, paid) = SacrificeCostHelper.PaySelection(_selection, caster, Description, allowDefault: true);
        Sacrificed = (Permanent)picks[0];
        _paid = paid;
        if (_card is Card concrete) concrete.SetWasBargained(true);
        return true;
    }
}
