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

        // The selector already specifies whether a creature is required. A bare creature subtype
        // also describes kindred permanents (CR 109.2, 205.3m); a P/T change waits if necessary (CR 208.3a).
        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context)
        {
            // What the source was attached to when it has left is what "enchanted creature" names (CR 608.2h).
            var scope = context.Scope with { AttachmentState = context.Source is null ? null : context.SourceView.Status };
            return [.. scope.Players
                .SelectMany(player => player.Zones.Battlefield.GetCards().OfType<Permanent>())
                .Where(permanent => LiveDefinition.Picks(Filter, scope, permanent))];
        }
    }
}
