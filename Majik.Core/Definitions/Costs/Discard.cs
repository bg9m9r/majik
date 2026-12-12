using Majik.Core.Costs;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

public abstract partial record CostDef
{
    /// <summary>"Discard a card": discard cards from your hand (CR 701.9). A filter
    /// ("a creature card") is the object filter of the cards that may be discarded.</summary>
    public sealed record Discard : CostDef
    {
        public Discard(int count, ObjectFilter? filter = null, ObjectCostGroup? group = null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(count, group?.Range is null ? 1 : 0);
            Count = count;
            Filter = filter;
            Group = group;
        }

        public int Count { get; }

        public ObjectFilter? Filter { get; }

        public ObjectCostGroup? Group { get; }

        internal override ICost Bind(CostContext context) =>
            Filter is null && Group is null
                ? Count == 1 ? new DiscardACardCost() : new DiscardCardsCost(Count)
                : new DiscardFilteredCost(Filter ?? ObjectFilter.Any, Count, source: context.Card, group: Group);
    }
}
