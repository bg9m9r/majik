using Majik.Core.Costs;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

public abstract partial record CostDef
{
    /// <summary>"Sacrifice an artifact", "Sacrifice another creature you control": sacrifice
    /// permanents you control that the filter matches (CR 701.21a). "Another" is the
    /// filter's other-than-source term. <see cref="Noun"/> is the printed phrase after
    /// "sacrifice" ("an artifact").</summary>
    public sealed record Sacrifice : CostDef
    {
        public Sacrifice(ObjectFilter filter, int count, string noun)
        {
            ArgumentNullException.ThrowIfNull(filter);
            ArgumentException.ThrowIfNullOrWhiteSpace(noun);
            ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
            Filter = filter;
            Count = count;
            Noun = noun;
        }

        public ObjectFilter Filter { get; }

        public int Count { get; }

        public string Noun { get; }

        internal override ICost Bind(CostContext context)
        {
            // Fail closed: the rail sacrifices one permanent per cost part.
            if (Count != 1)
                throw new NotSupportedException(
                    $"Sacrifice {Count} permanents is not bound yet ({Noun}): the filtered sacrifice cost takes one.");
            return SacrificeFilteredCost.ForFilter(Filter, context.Permanent, $"sacrifice {Noun}");
        }
    }
}
