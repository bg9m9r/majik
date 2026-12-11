using Majik.Core.Effects;
using Majik.Core.Layers;

namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>"Gains flying and first strike until end of turn": a layer 6 effect for each
    /// keyword, in printed order (CR 613.1f), that ends in cleanup (CR 514.2).</summary>
    public sealed record GrantKeywords : EffectDef, IChangesAGroup
    {
        public GrantKeywords(Affected who, Seq<AbilityDef.Keyword> keywords, DurationDef duration)
        {
            ArgumentNullException.ThrowIfNull(who);
            if (keywords.Count == 0) throw new ArgumentException("At least one keyword.", nameof(keywords));
            if (keywords.Any(k => k.Value is not null))
                throw new ArgumentException("A keyword with a number is not granted by this node yet.", nameof(keywords));
            if (duration != DurationDef.UntilEndOfTurn && duration is not DurationDef.Conditional)
                throw new ArgumentException("Only a timed or conditional grant is built.", nameof(duration));
            Who = who;
            Keywords = keywords;
            Duration = duration;
        }

        public Affected Who { get; }

        public Seq<AbilityDef.Keyword> Keywords { get; }

        public DurationDef Duration { get; }

        internal override IEnumerable<LinkDef> Links => Who.Links;

        internal override Cards.BotIntent Intent => Cards.BotIntent.Buff | Cards.BotIntent.CombatTrick;

        internal override ValueTask Resolve(EffectContext context) => Change(context, Who.Resolve(context));

        ValueTask IChangesAGroup.Change(EffectContext context, IReadOnlyList<object> group) => Change(context, group);

        private ValueTask Change(EffectContext context, IReadOnlyList<object> group)
        {
            if (Duration != DurationDef.UntilEndOfTurn && Duration is not DurationDef.Conditional)
                throw new NotSupportedException($"A {Duration.GetType().Name} duration is not supported.");
            using var change = (context.Source?.ActiveEffects ?? context.Controller.Game?.Services.Effects)?.ChangeTogether();
            foreach (var affected in group)
            {
                if (Affecting.Permanent(affected, Who) is not { } creature) continue;
                foreach (var keyword in Keywords)
                {
                    if (Duration is DurationDef.Conditional condition)
                        creature.ActiveEffects!.Register(AbilityEffects.GrantWhile(
                            creature, keyword.Name, context.CurrentSource, context.Controller, condition), context.Resolution);
                    else
                        GrantTo(creature, keyword.Name);
                }
            }
            return ValueTask.CompletedTask;
        }

        /// <summary>One keyword given to one permanent until end of turn (CR 613.1f). Protection is an ability object
        /// that the protection rules read (CR 702.16), so it is given as one; the other keywords are read by name.</summary>
        internal static void GrantTo(Cards.Permanent creature, string keyword)
        {
            const string protection = "protection from ";
            creature.ActiveEffects!.Register(keyword.StartsWith(protection, StringComparison.OrdinalIgnoreCase)
                ? AbilityEffects.Gains(creature, GrantedAbility.Protection(keyword[protection.Length..]))
                : AbilityEffects.GrantUntilEndOfTurn(creature, keyword));
        }
    }
}
