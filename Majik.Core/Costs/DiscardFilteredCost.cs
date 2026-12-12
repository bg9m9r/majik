using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Cards.Types;
using Majik.Core.Targeting;

namespace Majik.Core.Costs;

/// <summary>Discard from the payer's hand (CR 701.9).</summary>
public sealed class DiscardFilteredCost : IChooseCardToDiscardCost, IAdditionalCost, IObjectSelectionCost, IRebindableCost
{
    private readonly ObjectFilter _filter;
    private readonly ICard? _source;
    private readonly ObjectCostGroup? _group;
    private ICard? _target;

    public DiscardFilteredCost(ObjectFilter filter, int count = 1, string? description = null,
        ICard? source = null, ObjectCostGroup? group = null)
    {
        _filter = filter;
        _source = source;
        _group = group;
        Description = description ?? (count == 1 ? "discard a card" : $"discard {count} cards");
        Selection = new(ObjectCostAction.Discard, filter, count, source, group);
    }

    internal ObjectCostSelection Selection { get; }
    ObjectCostSelection IObjectSelectionCost.Selection => Selection;
    ImmutableArray<PaidObject> IObjectSelectionCost.PaidObjects => _paid;
    private ImmutableArray<PaidObject> _paid;

    public string Description { get; }
    public ICard? Target
    {
        get => _target;
        set
        {
            _target = value;
            Selection.Choose(value is null ? null : [value], fallbackIfInvalid: true);
        }
    }

    public IReadOnlyList<ICard> EligibleDiscards(Player player) => Selection.Candidates(player);
    public bool CanPay(Player player) => Selection.CanPay(player);
    public bool CanPayToCast(Player caster, ICard? spell) => Selection.CanPay(caster, c => ReferenceEquals(c, spell));

    public void Pay(Player player) => PayCore(player);

    private void PayCore(Player player)
    {
        try
        {
            var (cards, paid) = Selection.Take(player, Description, allowDefault: false);
            using (ZoneService.SimultaneouslyIn(player))
                foreach (var card in cards) Fx.DiscardCard(player, card, wasCost: true, source: Selection.PaymentBy(player).Cause.Source);
            _paid = paid;
        }
        finally { Target = null; }
    }

    bool IAdditionalCost.Pay(Player caster)
    {
        try
        {
            PayCore(caster);
            return true;
        }
        catch (Majik.Core.Domain.Exceptions.InvalidPlayerActionException)
        {
            return false;
        }
    }

    public static DiscardFilteredCost CreatureCard() =>
        new(ObjectFilter.Is(CardType.Creature), description: "discard a creature card");

    public static DiscardFilteredCost LandCard() =>
        new(ObjectFilter.Is(CardType.Land), description: "discard a land card");

    public ICost RebindTo(object oldSource, object newSource) =>
        ReferenceEquals(_source, oldSource) && newSource is ICard source
            ? new DiscardFilteredCost(_filter, Selection.Count, Description, source, _group)
            : this;
}
