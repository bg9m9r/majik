using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>"Creatures you control": the permanents the filter picks as the effect
    /// resolves, and no others; one that enters later is not affected (CR 611.2c).
    /// The filter is read from the characteristics view, so it holds no runtime-bound
    /// selector: a definition is data shared by every game.
    /// <para><paramref name="distributive"/> is how it is said, not what it picks: "each creature you control" for "creatures
    /// you control". <paramref name="sourceReference"/> is the spelling a group that names its own card uses for it
    /// ("this creature and each other creature with the same name as it").</para></summary>
    public sealed record Each : Affected
    {
        public Each(Selector filter, bool distributive = false, string? sourceReference = null)
        {
            ArgumentNullException.ThrowIfNull(filter);
            if (!filter.ReadsCharacteristicsView)
                throw new ArgumentException(
                    "A definition holds a selector read from the characteristics view (Selector.Permanents, Source, AttachedTo): "
                    + "a runtime-bound selector is not data.", nameof(filter));
            Filter = filter;
            Distributive = distributive;
            SourceReference = sourceReference;
        }

        public Selector Filter { get; }

        /// <summary>"Each ...": the subject is singular, and its verb is "gets", not "get".</summary>
        public bool Distributive { get; }

        /// <summary>The printed reference to the source, in a group that names it.</summary>
        public string? SourceReference { get; }

        // The selector already specifies whether a creature is required. A bare creature subtype
        // also describes kindred permanents (CR 109.2, 205.3m); a P/T change waits if necessary (CR 208.3a).
        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context)
        {
            // What the source was attached to when it has left is what "enchanted creature" names (CR 608.2h).
            // Which objects are affected is fixed now, once (CR 611.2c), from the characteristics they have now.
            var sourceView = context.Source is null ? null : context.SourceView;
            var scope = context.Scope with
            {
                AttachmentState = sourceView?.Status,
                LastNames = (sourceView as ObjectSnapshot)?.Names,
                SourceHasLeft = context.SourceHasLeft,
            };
            return [.. scope.Players
                .SelectMany(player => player.Zones.Battlefield.GetCards().OfType<Permanent>())
                .Where(permanent => LiveDefinition.Picks(Filter, scope, permanent))];
        }
    }
}
