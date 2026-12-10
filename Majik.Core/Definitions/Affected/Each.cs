using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>"Creatures you control": the permanents the filter picks as the effect
    /// resolves, and no others; one that enters later is not affected (CR 611.2c).
    /// The filter is read from the characteristics view, so it holds no runtime-bound
    /// selector: a definition is data shared by every game.</summary>
    public sealed record Each : Affected
    {
        public Each(Selector filter)
        {
            ArgumentNullException.ThrowIfNull(filter);
            if (!filter.ReadsCharacteristicsView)
                throw new ArgumentException(
                    "A definition holds a selector read from the characteristics view (Selector.Permanents, Source, AttachedTo): "
                    + "a runtime-bound selector is not data.", nameof(filter));
            Filter = filter;
        }

        public Selector Filter { get; }

        // The selector already tests the printed types (CR 109.2, 611.2c).
        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context)
        {
            var scope = context.Scope;
            return [.. scope.Players
                .SelectMany(player => player.Zones.Battlefield.GetCards().OfType<Permanent>())
                .Where(permanent => LiveDefinition.Picks(Filter, scope, permanent))];
        }
    }
}
