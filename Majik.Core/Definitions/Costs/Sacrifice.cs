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
        public Sacrifice(ObjectFilter filter, int count, string noun, ObjectCostGroup? group = null)
        {
            ArgumentNullException.ThrowIfNull(filter);
            ArgumentException.ThrowIfNullOrWhiteSpace(noun);
            ArgumentOutOfRangeException.ThrowIfLessThan(count, group?.Range is null ? 1 : 0);
            Filter = filter;
            Count = count;
            Noun = noun;
            Group = group;
        }

        public ObjectFilter Filter { get; }

        public int Count { get; }

        public string Noun { get; }

        public ObjectCostGroup? Group { get; }

        internal override ICost Bind(CostContext context) =>
            new SacrificeFilteredCost(Filter, Count, $"sacrifice {Noun}", context.Card, Group);
    }
}
