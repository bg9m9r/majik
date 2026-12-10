using Majik.Core.Costs;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

public abstract partial record CostDef
{
    /// <summary>"Discard a card": discard cards from your hand (CR 701.9). A filter
    /// ("a creature card") is the object filter of the cards that may be discarded.</summary>
    public sealed record Discard : CostDef
    {
        public Discard(int count, ObjectFilter? filter = null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
            Count = count;
            Filter = filter;
        }

        public int Count { get; }

        public ObjectFilter? Filter { get; }

        internal override ICost Bind(CostContext context)
        {
            // Fail closed: no discard rail filters the cards yet.
            if (Filter is not null)
                throw new NotSupportedException("Discard a filtered card is not bound yet: no discard cost filters the card.");
            return Count == 1 ? new DiscardACardCost() : new DiscardCardsCost(Count);
        }
    }
}
